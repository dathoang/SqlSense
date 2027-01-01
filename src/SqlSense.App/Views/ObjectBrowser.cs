using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using SqlSense.Core.Completion;
using SqlSense.Core.Schema;
using SqlSense.Core.Scripting;

namespace SqlSense.App.Views
{
    /// <summary>
    /// The objects of the database the query in front is in, from the metadata the suggestions already hold (nothing
    /// is loaded for it): a filter, the list, and the columns, parameters and indexes of the object picked. A flat,
    /// virtualized list and not a tree: databases here have ten thousand objects, and finding one is typing its name.
    /// </summary>
    internal sealed class ObjectBrowser : DockPanel
    {
        private static readonly string[] Kinds = { "All", "Tables", "Views", "Procedures", "Functions", "Other", "System" };

        private readonly Func<DatabaseSchema> _schema;
        private readonly TextBox _filter = Ui.Field(new TextBox { PlaceholderText = "Find an object" });
        private readonly ComboBox _kind = Ui.Field(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch });
        private readonly TextBlock _title = new TextBlock { Margin = new Thickness(Ui.Space1, Ui.Space1, 0, 0), Opacity = Ui.Muted, FontSize = Ui.Small, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly ListBox _objects = Ui.List(new ListBox { FontSize = Ui.Text });
        private readonly ListBox _details = Ui.List(new ListBox { FontSize = Ui.Small });
        private readonly List<KeyValuePair<MenuItem, Func<DbObject, bool>>> _actions = new List<KeyValuePair<MenuItem, Func<DbObject, bool>>>();
        private DatabaseSchema _shown;
        private string _shownFilter;
        private int _shownKind = -1;

        public ObjectBrowser(Func<DatabaseSchema> schema)
        {
            _schema = schema;
            Ui.Paint(this, BackgroundProperty, Ui.Chrome);
            foreach (var kind in Kinds) _kind.Items.Add(kind);
            _kind.SelectedIndex = 0;

            _objects.ItemTemplate = new FuncDataTemplate<DbObject>((obj, _) =>
            {
                var row = new DockPanel { LastChildFill = true };
                var kind = new TextBlock { Text = KindLabel(obj), Opacity = Ui.Faint, FontSize = Ui.Caption, Margin = new Thickness(Ui.Space3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                SetDock(kind, Dock.Right);
                row.Children.Add(kind);
                row.Children.Add(new TextBlock { Text = obj?.QualifiedName, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                return row;
            });
            _objects.SelectionChanged += (s, e) => ShowDetails();
            _objects.DoubleTapped += (s, e) => Insert();
            // On the way down: the list takes Enter for itself (it selects the row) before a KeyDown handler sees it.
            _objects.AddHandler(KeyDownEvent, (s, e) =>
            {
                if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && Selected != null) Insert();
                else if (Selected != null && CopyGestures().Any(g => g.Matches(e))) CopyName();
                else return;
                e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            _filter.TextChanged += (s, e) => Refresh();
            _filter.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Down || _objects.ItemCount == 0) return;
                _objects.SelectedIndex = Math.Max(0, _objects.SelectedIndex);
                FocusList();
                e.Handled = true;
            };
            _kind.SelectionChanged += (s, e) => Refresh();

            // Every script opens as a new query; an item is enabled for the kinds it has a script for.
            var menu = new ContextMenu();
            Add(menu, "Insert name", o => true, o => Insert());
            Add(menu, "Copy name", o => true, o => CopyName()).InputGesture = CopyGestures()[0];
            menu.Items.Add(new Separator());
            Script(menu, "SELECT TOP 100", o => o.Kind == DbObjectKind.Table || o.Kind == DbObjectKind.View,
                o => "SELECT TOP (100) *\nFROM " + NameOf(o) + ";\n");
            Script(menu, "INSERT template", o => o.Kind == DbObjectKind.Table, ObjectScripts.Insert);
            Script(menu, "UPDATE template", o => o.Kind == DbObjectKind.Table, ObjectScripts.Update);
            Script(menu, "DELETE template", o => o.Kind == DbObjectKind.Table, ObjectScripts.Delete);
            menu.Items.Add(new Separator());
            Script(menu, "EXECUTE template", o => o.Kind == DbObjectKind.Procedure, o => ObjectScripts.Execute(o, _shown));
            Script(menu, "SELECT from function", o => o.Kind == DbObjectKind.TableFunction || o.Kind == DbObjectKind.ScalarFunction,
                o => ObjectScripts.SelectFunction(o, _shown));
            menu.Items.Add(new Separator());
            // A table is written from the metadata; a module's own text is read from the server.
            Add(menu, "Script as CREATE", o => o.Kind == DbObjectKind.Table || IsModule(o), o =>
            {
                if (o.Kind != DbObjectKind.Table) ScriptObjectAsCreate?.Invoke(o);
                else if (ObjectScripts.CreateTable(o, _shown) is string text) OpenScript?.Invoke(text);
            });
            Add(menu, "Script as ALTER", IsModule, o => ScriptObject?.Invoke(o));
            Script(menu, "Script as DROP", o => true, ObjectScripts.Drop);
            menu.Opening += (s, e) => UpdateMenu();
            _objects.ContextMenu = menu;

            var top = new StackPanel { Spacing = Ui.Space1, Margin = new Thickness(Ui.Space2) };
            top.Children.Add(_filter);
            top.Children.Add(_kind);
            top.Children.Add(_title);
            SetDock(top, Dock.Top);
            Children.Add(top);

            var lists = new Grid { RowDefinitions = new RowDefinitions("2*,Auto,*") };
            lists.Children.Add(_objects);
            var splitter = Ui.Splitter(false);
            Grid.SetRow(splitter, 1);
            lists.Children.Add(splitter);
            Grid.SetRow(_details, 2);
            lists.Children.Add(_details);
            Children.Add(lists);
        }

        /// <summary>The name to write at the caret.</summary>
        public event Action<string> InsertName;

        /// <summary>A script to open as a new query.</summary>
        public event Action<string> OpenScript;

        /// <summary>A module whose definition is wanted as an ALTER script in a new query.</summary>
        public event Action<DbObject> ScriptObject;

        /// <summary>A module whose definition is wanted as it is, as a CREATE script in a new query.</summary>
        public event Action<DbObject> ScriptObjectAsCreate;

        /// <summary>The database whose objects are listed; null when none.</summary>
        public string Database => _shown != null && !_shown.ServerOnly ? _shown.DatabaseName : null;

        internal DbObject Selected => _objects.SelectedItem as DbObject;
        internal IReadOnlyList<DbObject> Shown => (_objects.ItemsSource as IReadOnlyList<DbObject>) ?? Array.Empty<DbObject>();
        internal IReadOnlyList<string> Details => (_details.ItemsSource as IReadOnlyList<string>) ?? Array.Empty<string>();
        internal string Filter
        {
            get => _filter.Text;
            set
            {
                _filter.Text = value;
                Refresh();
            }
        }
        internal void Select(int index) => _objects.SelectedIndex = index;

        /// <summary>Keys go to the row picked: the list itself doesn't take the focus, its rows do.</summary>
        internal void FocusList()
        {
            if (_objects.SelectedIndex >= 0)
            {
                // The row exists once it is scrolled to and laid out.
                _objects.ScrollIntoView(_objects.SelectedIndex);
                _objects.UpdateLayout();
            }
            var row = _objects.SelectedIndex >= 0 ? _objects.ContainerFromIndex(_objects.SelectedIndex) : null;
            if (row == null || !row.Focus()) _objects.Focus();
        }
        internal void Insert()
        {
            if (Selected != null) InsertName?.Invoke(NameOf(Selected));
        }

        /// <summary>Puts text on the clipboard; replaced in tests, which have none.</summary>
        internal Action<string> CopyText { get; set; }

        /// <summary>The context menu's actions, in order (separators left out).</summary>
        internal IReadOnlyList<MenuItem> MenuItems => _actions.Select(a => a.Key).ToList();

        /// <summary>Enables the menu's items for the object picked, as opening the menu does.</summary>
        internal void UpdateMenu()
        {
            var obj = Selected;
            foreach (var action in _actions) action.Key.IsEnabled = obj != null && action.Value(obj);
        }

        /// <summary>The platform's gestures for Copy (Ctrl+C; Cmd+C on macOS).</summary>
        internal static IReadOnlyList<KeyGesture> CopyGestures()
        {
            var platform = Application.Current?.PlatformSettings?.HotkeyConfiguration.Copy;
            return platform != null && platform.Count > 0 ? (IReadOnlyList<KeyGesture>)platform : new[] { new KeyGesture(Key.C, KeyModifiers.Control) };
        }

        internal void CopyName()
        {
            if (Selected == null) return;
            var name = NameOf(Selected);
            if (CopyText != null) CopyText(name);
            else _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(name);
        }

        private MenuItem Add(ContextMenu menu, string header, Func<DbObject, bool> applies, Action<DbObject> run)
        {
            var item = new MenuItem { Header = header };
            item.Click += (s, e) =>
            {
                var obj = Selected;
                if (obj != null && applies(obj)) run(obj);
            };
            menu.Items.Add(item);
            _actions.Add(new KeyValuePair<MenuItem, Func<DbObject, bool>>(item, applies));
            return item;
        }

        /// <summary>An item that opens what <paramref name="script"/> writes for the object as a new query.</summary>
        private void Script(ContextMenu menu, string header, Func<DbObject, bool> applies, Func<DbObject, string> script) =>
            Add(menu, header, applies, obj =>
            {
                var text = script(obj);
                if (text != null) OpenScript?.Invoke(text);
            });

        public static string NameOf(DbObject obj) => CompletionEngine.Quote(obj.Schema) + "." + CompletionEngine.Quote(obj.Name);

        public static bool IsModule(DbObject obj) =>
            obj.Kind == DbObjectKind.Procedure || obj.Kind == DbObjectKind.View || obj.Kind == DbObjectKind.ScalarFunction
            || obj.Kind == DbObjectKind.TableFunction || obj.Kind == DbObjectKind.Trigger;

        /// <summary>Shows what the metadata holds now. Cheap when nothing changed, so it can be called often.</summary>
        public void Refresh()
        {
            var schema = _schema();
            var filter = (_filter.Text ?? "").Trim();
            var kind = _kind.SelectedIndex;
            if (ReferenceEquals(schema, _shown) && filter == _shownFilter && kind == _shownKind) return;
            _shown = schema;
            _shownFilter = filter;
            _shownKind = kind;

            if (schema == null || schema.ServerOnly)
            {
                _objects.ItemsSource = Array.Empty<DbObject>();
                _details.ItemsSource = Array.Empty<string>();
                _title.Text = schema == null ? "No database loaded" : "Loading " + schema.DatabaseName + "…";
                return;
            }
            var picked = Selected;
            var list = schema.Objects
                .Where(o => Shows(o, kind) && (filter.Length == 0 || o.QualifiedName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
                .OrderBy(o => o.Schema, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _objects.ItemsSource = list;
            _title.Text = $"{schema.DatabaseName} · {list.Count:N0} object{(list.Count == 1 ? "" : "s")}";
            if (picked != null)
                _objects.SelectedItem = list.FirstOrDefault(o => o.Kind == picked.Kind && string.Equals(o.QualifiedName, picked.QualifiedName, StringComparison.OrdinalIgnoreCase));
            ShowDetails();
        }

        private static bool Shows(DbObject obj, int kind)
        {
            if (kind == 6) return obj.IsSystem;
            if (obj.IsSystem) return false;
            switch (kind)
            {
                case 1: return obj.Kind == DbObjectKind.Table;
                case 2: return obj.Kind == DbObjectKind.View;
                case 3: return obj.Kind == DbObjectKind.Procedure;
                case 4: return obj.Kind == DbObjectKind.ScalarFunction || obj.Kind == DbObjectKind.TableFunction;
                case 5: return obj.Kind == DbObjectKind.Synonym || obj.Kind == DbObjectKind.TableType || obj.Kind == DbObjectKind.Trigger;
                default: return true;
            }
        }

        private void ShowDetails()
        {
            var obj = Selected;
            var lines = new List<string>();
            if (obj != null)
            {
                foreach (var column in obj.Columns.OrderBy(c => c.Ordinal)) lines.Add(column.Describe());
                foreach (var parameter in obj.Parameters.OrderBy(p => p.Ordinal))
                    lines.Add($"{parameter.Name} ({parameter.DataType}{(parameter.IsOutput ? ", output" : "")}{(parameter.HasDefault ? ", optional" : "")})");
                foreach (var index in obj.Indexes) lines.Add("index " + index.Name + ": " + index.Describe());
                if (_shown != null)
                    foreach (var key in _shown.ForeignKeys.Where(k => string.Equals(k.FromSchema, obj.Schema, StringComparison.OrdinalIgnoreCase)
                                                                      && string.Equals(k.FromTable, obj.Name, StringComparison.OrdinalIgnoreCase)))
                        lines.Add($"→ {key.ToSchema}.{key.ToTable} ({string.Join(", ", key.FromColumns)})");
                if (!string.IsNullOrEmpty(obj.Parent)) lines.Add("on " + obj.Parent);
                if (lines.Count == 0) lines.Add(KindLabel(obj));
            }
            _details.ItemsSource = lines;
        }

        private static string KindLabel(DbObject obj)
        {
            if (obj == null) return "";
            switch (obj.Kind)
            {
                case DbObjectKind.ScalarFunction: return "function";
                case DbObjectKind.TableFunction: return "table function";
                case DbObjectKind.TableType: return "table type";
                default: return obj.Kind.ToString().ToLowerInvariant();
            }
        }
    }
}
