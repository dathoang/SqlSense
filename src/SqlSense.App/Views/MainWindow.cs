using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SqlSense.Core.Completion;
using SqlSense.Core.Connections;
using SqlSense.Core.Schema;
using SqlSense.Diagnostics;
using SqlSense.Schema;

namespace SqlSense.App.Views
{
    internal sealed class MainWindow : Window
    {
        private readonly AppState _state;
        private readonly TabControl _tabs = new TabControl();
        private readonly ComboBox _connections = Ui.Field(new ComboBox { MinWidth = 160, MaxWidth = 280, PlaceholderText = "connection" });
        private readonly ComboBox _databases = Ui.Field(new ComboBox { MinWidth = 160, MaxWidth = 280, PlaceholderText = "database" });
        private readonly Button _run = Ui.Button("Run", glyph: "▶");
        private readonly Button _cancel = Ui.Button("Cancel", glyph: "■");
        private readonly ToggleButton _objectsToggle = Ui.Toggle("Objects", "Show or hide the list of tables, views, procedures and functions (F8)");
        private readonly Border _colorSwatch = Ui.Swatch(10);
        private readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = Ui.Small, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _schema = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = Ui.Small, Opacity = Ui.Muted, Margin = new Thickness(Ui.Space4, 0, 0, 0) };
        private readonly TextBlock _position = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = Ui.Small, Opacity = Ui.Muted, Margin = new Thickness(Ui.Space4, 0, 0, 0) };
        private readonly Border _statusBorder = new Border();
        private readonly ObjectBrowser _objects;
        private readonly Grid _body = new Grid { ColumnDefinitions = new ColumnDefinitions("260,Auto,*") };
        private bool _syncing;
        private bool _closeConfirmed;
        private int _untitled;

        public MainWindow(AppState state, string[] args)
        {
            _state = state;
            Title = "SqlSense Studio";
            Width = 1180;
            Height = 760;
            FontSize = Ui.Text;
            Ui.Paint(this, BackgroundProperty, Ui.Chrome);

            // Run is the one filled button of the window; Cancel sits next to it as an ordinary one.
            _run.Classes.Add("accent");
            _cancel.IsEnabled = false;
            ToolTip.SetTip(_connections, "The connection this query runs on");
            ToolTip.SetTip(_databases, "The database this query runs in");
            ToolTip.SetTip(_run, "Run the selection, or the whole script (F5)");
            ToolTip.SetTip(_cancel, "Cancel the running query (Alt+Break)");
            _run.Click += async (s, e) => await RunAsync();
            _cancel.Click += (s, e) => Active?.Cancel();
            _connections.SelectionChanged += (s, e) =>
            {
                if (_syncing || !(_connections.SelectedItem is string name) || Active == null) return;
                Active.UseConnection(name);
                _ = FillDatabasesAsync(Active);
            };
            _databases.SelectionChanged += (s, e) =>
            {
                if (_syncing || !(_databases.SelectedItem is string name)) return;
                Active?.UseDatabase(name);
            };
            _tabs.SelectionChanged += (s, e) =>
            {
                if (ReferenceEquals(e.Source, _tabs)) SyncToolbar();
            };

            // Groups, left to right: the panel toggle (above the panel it shows), running, where it runs, files, the
            // script. Only Run and Cancel have a plate: the rest are quiet until the pointer is on them.
            _objectsToggle.Click += (s, e) => ShowObjects(!ObjectsVisible);
            var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Space1, Margin = new Thickness(Ui.Space2, 6) };
            tools.Children.Add(_objectsToggle);
            tools.Children.Add(Ui.Separator());
            tools.Children.Add(_run);
            tools.Children.Add(_cancel);
            tools.Children.Add(Ui.Separator());
            tools.Children.Add(_connections);
            tools.Children.Add(_databases);
            tools.Children.Add(ColorButton());
            tools.Children.Add(Button("Connections…", "Add, change or remove saved connections", () => _ = ManageConnectionsAsync()));
            tools.Children.Add(Ui.Separator());
            tools.Children.Add(Button("New", "New query (Ctrl+N)", () => NewTab()));
            tools.Children.Add(Button("Open", "Open a script (Ctrl+O)", () => _ = OpenAsync()));
            tools.Children.Add(Button("Save", "Save (Ctrl+S)", () => _ = SaveAsync(false)));
            tools.Children.Add(Ui.Separator());
            tools.Children.Add(Button("Format", "Format the selection or the script (Ctrl+Shift+F)", () => Active?.Editor.Format()));
            var bar = Ui.Paint(new Border { Child = tools, BorderThickness = new Thickness(0, 0, 0, 1) }, Border.BorderBrushProperty, Ui.Line);

            var statusBar = new DockPanel { Margin = new Thickness(Ui.Space2, Ui.Space1), LastChildFill = true };
            DockPanel.SetDock(_position, Dock.Right);
            DockPanel.SetDock(_schema, Dock.Right);
            statusBar.Children.Add(_position);
            statusBar.Children.Add(_schema);
            statusBar.Children.Add(_status);

            // The connection's colour fills the inner border; the outer one draws the line above the bar.
            _statusBorder.Child = statusBar;
            var statusFrame = Ui.Paint(new Border { Child = _statusBorder, BorderThickness = new Thickness(0, 1, 0, 0) }, Border.BorderBrushProperty, Ui.Line);

            _tabs.Padding = new Thickness(0);

            _objects = new ObjectBrowser(() => Active?.CurrentSchema);
            _objects.InsertName += name =>
            {
                var editor = Active?.Editor;
                if (editor == null) return;
                editor.Document.Replace(editor.SelectionStart, editor.SelectionLength, name);
                editor.Focus();
            };
            _objects.OpenScript += text => OpenScript(InDatabase(text, _objects.Database, Active));
            _objects.ScriptObject += obj => _ = ScriptObjectAsync(obj);
            _objects.ScriptObjectAsCreate += obj => _ = ScriptObjectAsync(obj, alter: false);
            var splitter = Ui.Splitter(true);
            Grid.SetColumn(splitter, 1);
            Grid.SetColumn(_tabs, 2);
            _body.Children.Add(_objects);
            _body.Children.Add(splitter);
            _body.Children.Add(_tabs);

            var root = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            DockPanel.SetDock(statusFrame, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(statusFrame);
            root.Children.Add(_body);
            Content = root;
            ShowObjects(state.ShowObjects);
            // Raised on the loading thread, for any database: the list looks again at what the tab in front uses.
            SchemaService.SchemaLoaded += OnSchemaLoaded;
            Closed += (s, e) => SchemaService.SchemaLoaded -= OnSchemaLoaded;

            AddHandler(KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            AppLog.Problem += text => Dispatcher.UIThread.Post(() => _status.Text = text);
            SchemaStatus.Sink = (kind, label, message) => Dispatcher.UIThread.Post(() => _schema.Text = message);
            Closing += OnClosing;
            Opened += (s, e) => _ = MovePasswordsAsync();

            FillConnections();
            var files = (args ?? Array.Empty<string>()).Where(a => !a.StartsWith("--", StringComparison.Ordinal) && File.Exists(a)).ToList();
            if (files.Count == 0) NewTab();
            foreach (var file in files) OpenFile(file);
            if (state.LoadWarning != null) _status.Text = state.LoadWarning;

            var shot = Array.IndexOf(args ?? Array.Empty<string>(), "--screenshot");
            if (shot >= 0 && shot + 1 < args.Length) Opened += async (s, e) => await SelfCheck.RunAsync(this, args[shot + 1]);
        }

        internal QueryTab Active => (_tabs.SelectedItem as TabItem)?.Content as QueryTab;
        private IEnumerable<QueryTab> Tabs => _tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<QueryTab>();

        /// <summary>Asks before unsaved queries are lost; closing a single tab asks the same.</summary>
        private async void OnClosing(object sender, WindowClosingEventArgs e)
        {
            try
            {
                var unsaved = _closeConfirmed ? 0 : Tabs.Count(t => t.IsModified && t.Editor.Text.Trim().Length > 0);
                if (unsaved == 0)
                {
                    foreach (var tab in Tabs) tab.Dispose();
                    return;
                }
                e.Cancel = true;
                if (!await Dialogs.ConfirmAsync(this, unsaved == 1 ? "Close without saving 1 query?" : $"Close without saving {unsaved} queries?", "Close")) return;
                _closeConfirmed = true;
                Close();
            }
            catch (Exception ex)
            {
                Log.Error("Closing", ex);
            }
        }

        /// <summary>Closes without the unsaved-changes question (the self-check).</summary>
        internal void CloseWithoutAsking()
        {
            _closeConfirmed = true;
            Close();
        }

        /// <summary>Passwords an earlier version left in the connections file move to the keyring, in the background.</summary>
        private async Task MovePasswordsAsync()
        {
            try
            {
                if (!_state.HasPasswordsInFile) return;
                var path = _state.ConnectionsPath;
                var message = await Task.Run(() => AppState.MovePasswordsToKeyring(path));
                if (message == null) return;
                _state.ReloadConnections();
                _status.Text = message;
            }
            catch (Exception ex)
            {
                Log.Error("Moving passwords to the keyring", ex);
            }
        }

        // ------------------------------------------------------------------ objects

        internal ObjectBrowser Objects => _objects;
        internal bool ObjectsVisible => _objects.IsVisible;

        internal void ShowObjects(bool show)
        {
            _objects.IsVisible = show;
            _objectsToggle.IsChecked = show;
            _body.Children[1].IsVisible = show;
            _body.ColumnDefinitions[0].Width = show ? new GridLength(260) : new GridLength(0);
            if (show) _objects.Refresh();
        }

        private void OnSchemaLoaded(object sender, EventArgs e) => Dispatcher.UIThread.Post(RefreshObjects, DispatcherPriority.Background);

        /// <summary>
        /// Shortly after the last change (typing, a caret move across a USE, a tab switch), not on each one: finding
        /// the database at the caret reads the script.
        /// </summary>
        private void RefreshObjects()
        {
            if (!_objects.IsVisible) return;
            if (_objectTimer == null)
            {
                _objectTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
                _objectTimer.Tick += (s, e) =>
                {
                    _objectTimer.Stop();
                    if (_objects.IsVisible) _objects.Refresh();
                };
            }
            _objectTimer.Stop();
            _objectTimer.Start();
        }

        private DispatcherTimer _objectTimer;

        /// <summary>
        /// A new query starts in the tab's database; an object listed from the one a USE switched to needs that USE.
        /// </summary>
        internal static string InDatabase(string script, string database, QueryTab tab) =>
            string.IsNullOrEmpty(database) || string.Equals(database, tab?.Database, StringComparison.OrdinalIgnoreCase)
                ? script
                : "USE " + CompletionEngine.Quote(database) + "\nGO\n" + script;

        /// <summary>Opens a script as a new query on the connection and database of the one in front.</summary>
        private QueryTab OpenScript(string text)
        {
            var current = Active;
            var tab = current != null && current.FilePath == null && current.Editor.Text.Length == 0 ? current : NewTab();
            tab.Editor.Text = text;
            tab.Editor.CaretOffset = 0;
            return tab;
        }

        /// <summary>
        /// A module's definition as the script to open: as it is stored (CREATE), or turned into ALTER. Null when
        /// there is none, or when it doesn't start with CREATE and so can't be turned.
        /// </summary>
        internal static string ModuleText(string definition, bool alter)
        {
            var script = alter ? ModuleScript.Build(definition, "ALTER") : string.IsNullOrWhiteSpace(definition) ? null : definition.TrimEnd();
            return script?.Replace("\r\n", "\n");
        }

        /// <summary>The definition of a procedure, function, view or trigger as an ALTER or CREATE script in a new query.</summary>
        private async Task ScriptObjectAsync(DbObject obj, bool alter = true)
        {
            var tab = Active;
            if (tab == null) return;
            var name = obj.QualifiedName;
            // The database the list shows, which is where the object was picked: the caret may have moved since.
            var database = _objects.Database;
            _status.Text = $"Scripting {name}…";
            try
            {
                var script = ModuleText(await tab.LoadDefinitionAsync(obj, database), alter);
                if (script == null)
                {
                    _status.Text = $"{name} has no readable definition (CLR, encrypted, or no VIEW DEFINITION permission).";
                    return;
                }
                OpenScript(InDatabase(script, database, tab));
                _status.Text = $"Scripted {name} as {(alter ? "ALTER" : "CREATE")}.";
            }
            catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException || ex is InvalidOperationException)
            {
                _status.Text = $"Couldn't read the definition of {name}: {FirstLine(ex.Message)}";
            }
        }

        // ------------------------------------------------------------------ connection colours

        private Button ColorButton()
        {
            // The swatch shows the colour the query in front has now; the arrow says a menu opens.
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(_colorSwatch);
            content.Children.Add(new TextBlock { Text = "Colour", VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock { Text = "▾", FontSize = Ui.Caption, Opacity = Ui.Muted, VerticalAlignment = VerticalAlignment.Center });
            var button = Button("", "Paint the queries of this server or database, so production is never mistaken for test", () => { });
            button.Content = content;
            var flyout = new MenuFlyout();
            flyout.Items.Add(ColorMenu("This server", false));
            flyout.Items.Add(ColorMenu("This database", true));
            button.Flyout = flyout;
            return button;
        }

        private MenuItem ColorMenu(string header, bool database)
        {
            var menu = new MenuItem { Header = header };
            foreach (var pair in ColorText.Palette)
            {
                var argb = pair.Value;
                var item = new MenuItem
                {
                    Header = pair.Key,
                    Icon = Swatch(argb),
                };
                item.Click += (s, e) => SetColor(database, argb, false);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var none = new MenuItem { Header = database ? "No colour (not even the server's)" : "No colour" };
            none.Click += (s, e) => SetColor(database, null, !database);
            menu.Items.Add(none);
            if (database)
            {
                var same = new MenuItem { Header = "Same as the server" };
                same.Click += (s, e) => SetColor(true, null, true);
                menu.Items.Add(same);
            }
            return menu;
        }

        internal void SetColor(bool database, uint? argb, bool remove)
        {
            var tab = Active;
            var server = tab?.Connection?.Server;
            if (string.IsNullOrEmpty(server))
            {
                _status.Text = "Choose a connection first (Connections…).";
                return;
            }
            if (database && string.IsNullOrEmpty(tab.Database))
            {
                _status.Text = "This query has no database yet.";
                return;
            }
            try
            {
                _state.SetColor(server, database ? tab.Database : null, argb, remove);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _status.Text = "Can't save " + _state.ColorsPath + ": " + ex.Message;
                return;
            }
            foreach (var other in Tabs) other.RaiseChanged();
            SyncToolbar();
        }

        /// <summary>The colour of a query's connection, or null.</summary>
        internal Color? ColorOf(QueryTab tab)
        {
            var argb = tab?.Connection == null ? null : _state.ColorFor(tab.Connection.Server, tab.Database);
            return argb is uint value ? Color.FromUInt32(value) : (Color?)null;
        }

        internal IBrush StatusBackground => _statusBorder.Background;

        private void PaintStatus(QueryTab tab)
        {
            var color = ColorOf(tab);
            _statusBorder.Background = color is Color c ? new SolidColorBrush(c) : null;
            _colorSwatch.Background = _statusBorder.Background;
            // Readable on any colour: dark text on light ones, light on dark.
            IBrush text = null;
            if (color is Color k) text = (0.299 * k.R + 0.587 * k.G + 0.114 * k.B) > 150 ? Brushes.Black : Brushes.White;
            foreach (var block in new[] { _status, _schema, _position })
            {
                if (text == null) block.ClearValue(TextBlock.ForegroundProperty);
                else block.Foreground = text;
            }
        }

        private static Border Swatch(uint argb)
        {
            var swatch = Ui.Swatch(12);
            swatch.Background = new SolidColorBrush(Color.FromUInt32(argb));
            return swatch;
        }

        /// <summary>A toolbar button: no plate until the pointer is on it.</summary>
        private static Button Button(string text, string tip, Action action) => Ui.Button(text, tip, action, quiet: true);

        // ------------------------------------------------------------------ tabs

        internal QueryTab NewTab()
        {
            var tab = new QueryTab(_state, "Query " + ++_untitled);
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = Ui.Text };
            var close = new Button
            {
                Content = new TextBlock { Text = "×", FontSize = 15, LineHeight = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                CornerRadius = Ui.Radius,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, -6, 0),
            };
            Ui.Quiet(close);
            ToolTip.SetTip(close, "Close (Ctrl+W)");
            var dot = Ui.Swatch(10);
            dot.IsVisible = false;
            header.Children.Add(dot);
            header.Children.Add(title);
            header.Children.Add(close);
            var item = Ui.Tab(header, tab);
            close.Click += async (s, e) => await CloseTabAsync(item);
            void Refresh()
            {
                title.Text = (tab.IsRunning ? "▶ " : "") + tab.Title + (tab.IsModified ? " •" : "");
                var color = ColorOf(tab);
                dot.IsVisible = color != null;
                dot.Background = color is Color c ? new SolidColorBrush(c) : null;
                if (ReferenceEquals(Active, tab)) SyncToolbar();
            }
            tab.Changed += Refresh;
            tab.Status += text => _status.Text = text;
            tab.OpenScript += text => OpenScript(text);
            tab.Editor.TextArea.Caret.PositionChanged += (s, e) =>
            {
                if (ReferenceEquals(Active, tab)) RefreshObjects();
                if (ReferenceEquals(Active, tab)) _position.Text = $"Ln {tab.Editor.TextArea.Caret.Line}, Col {tab.Editor.TextArea.Caret.Column}";
            };
            Refresh();

            // A new query starts on the connection and database of the one in front.
            var current = Active;
            _tabs.Items.Add(item);
            _tabs.SelectedItem = item;
            var name = current?.ConnectionName ?? _state.DefaultConnectionName;
            if (name != null)
            {
                tab.UseConnection(name);
                if (current?.ConnectionName == name) tab.UseDatabase(current.Database);
            }
            SyncToolbar();
            _ = FillDatabasesAsync(tab);
            Dispatcher.UIThread.Post(() => tab.Editor.Focus(), DispatcherPriority.Background);
            return tab;
        }

        private async Task CloseTabAsync(TabItem item)
        {
            var tab = (QueryTab)item.Content;
            if (tab.IsModified && tab.Editor.Text.Trim().Length > 0 && !await Dialogs.ConfirmAsync(this, $"Close {tab.Title} without saving?", "Close")) return;
            tab.Dispose();
            _tabs.Items.Remove(item);
            if (_tabs.Items.Count == 0) NewTab();
        }

        private void OpenFile(string path)
        {
            try
            {
                var existing = _tabs.Items.OfType<TabItem>().FirstOrDefault(t => (t.Content as QueryTab)?.FilePath == path);
                if (existing != null)
                {
                    _tabs.SelectedItem = existing;
                    return;
                }
                var tab = Active != null && Active.FilePath == null && Active.Editor.Text.Length == 0 ? Active : NewTab();
                tab.Load(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _status.Text = "Can't open " + path + ": " + ex.Message;
            }
        }

        private static readonly FilePickerFileType SqlFiles = new FilePickerFileType("SQL scripts") { Patterns = new[] { "*.sql" } };

        private async Task OpenAsync()
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open script",
                AllowMultiple = true,
                FileTypeFilter = new[] { SqlFiles, FilePickerFileTypes.All },
            });
            foreach (var file in files)
            {
                var path = file.TryGetLocalPath();
                if (path != null) OpenFile(path);
            }
        }

        private async Task SaveAsync(bool saveAs)
        {
            var tab = Active;
            if (tab == null) return;
            var path = tab.FilePath;
            if (path == null || saveAs)
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save script",
                    SuggestedFileName = tab.FilePath != null ? Path.GetFileName(tab.FilePath) : tab.Title + ".sql",
                    DefaultExtension = "sql",
                    FileTypeChoices = new[] { SqlFiles },
                });
                path = file?.TryGetLocalPath();
                if (path == null) return;
            }
            try
            {
                tab.Save(path);
                _status.Text = "Saved " + path;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _status.Text = "Can't save: " + ex.Message;
            }
        }

        // ------------------------------------------------------------------ connections

        private void FillConnections()
        {
            _syncing = true;
            _connections.Items.Clear();
            foreach (var name in _state.ConnectionNames) _connections.Items.Add(name);
            _syncing = false;
            SyncToolbar();
        }

        /// <summary>The toolbar shows the tab in front: its connection, and the databases of its server.</summary>
        private void SyncToolbar()
        {
            var tab = Active;
            _syncing = true;
            _connections.SelectedItem = _connections.Items.OfType<string>().FirstOrDefault(n => string.Equals(n, tab?.ConnectionName, StringComparison.OrdinalIgnoreCase));
            var database = tab?.Database;
            _databases.Items.Clear();
            if (tab != null)
                foreach (var name in tab.Databases) _databases.Items.Add(name);
            if (!string.IsNullOrEmpty(database) && !_databases.Items.OfType<string>().Contains(database, StringComparer.OrdinalIgnoreCase))
                _databases.Items.Add(database);
            _databases.SelectedItem = _databases.Items.OfType<string>().FirstOrDefault(n => string.Equals(n, database, StringComparison.OrdinalIgnoreCase));
            _syncing = false;
            var running = tab?.IsRunning == true;
            _run.IsEnabled = tab != null && !running;
            _cancel.IsEnabled = running;
            _connections.IsEnabled = _databases.IsEnabled = !running;
            if (_connections.Items.Count == 0) _schema.Text = "No connections yet: Connections… adds one";
            PaintStatus(tab);
            RefreshObjects();
        }

        /// <summary>Lists the databases of the tab's server into the tab; the toolbar follows when the tab is in front.</summary>
        private async Task FillDatabasesAsync(QueryTab tab)
        {
            var info = tab.Connection;
            if (info == null || info.Unsupported != null) return;
            List<string> names;
            try
            {
                names = await tab.ListDatabasesAsync();
            }
            catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException || ex is InvalidOperationException)
            {
                if (ReferenceEquals(Active, tab)) _status.Text = $"Can't reach {info.Server}: {FirstLine(ex.Message)}";
                return;
            }
            // The tab moved to another connection while this was listing.
            if (!ReferenceEquals(tab.Connection, info)) return;
            tab.Databases = names;
            if (ReferenceEquals(Active, tab)) SyncToolbar();
        }

        private static string FirstLine(string text)
        {
            var i = text.IndexOfAny(new[] { '\r', '\n' });
            return i < 0 ? text : text.Substring(0, i);
        }

        private async Task ManageConnectionsAsync()
        {
            var dialog = new ConnectionDialog(_state);
            await dialog.ShowDialog(this);
            FillConnections();
            foreach (var tab in Tabs)
            {
                // A changed or removed connection takes effect in the tabs that use it.
                if (tab.ConnectionName == null || tab.IsRunning) continue;
                var saved = _state.Resolve(tab.ConnectionName);
                if (saved == null)
                {
                    tab.UseConnection(null);
                }
                else if (tab.Connection == null || !tab.Connection.SameAs(saved))
                {
                    // Only when the connection itself changed: an untouched one keeps its session (temp tables, SET
                    // options) and the database the tab is in.
                    var database = tab.Database;
                    tab.UseConnection(tab.ConnectionName);
                    tab.UseDatabase(database);
                    _ = FillDatabasesAsync(tab);
                }
            }
            var active = Active;
            if (active != null && active.ConnectionName == null && (dialog.SavedName ?? _state.DefaultConnectionName) != null)
                active.UseConnection(dialog.SavedName ?? _state.DefaultConnectionName);
            SyncToolbar();
            if (active != null) await FillDatabasesAsync(active);
        }

        // ------------------------------------------------------------------ keys

        private async Task RunAsync()
        {
            var tab = Active;
            if (tab == null) return;
            await tab.RunAsync();
            if (ReferenceEquals(Active, tab)) SyncToolbar();
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            var ctrl = e.KeyModifiers == KeyModifiers.Control;
            var ctrlShift = e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift);
            if (e.Key == Key.F5 || (ctrl && e.Key == Key.E)) _ = RunAsync();
            else if ((e.Key == Key.Pause || e.Key == Key.Cancel) && e.KeyModifiers == KeyModifiers.Alt) Active?.Cancel();
            else if (ctrlShift && e.Key == Key.F) Active?.Editor.Format();
            else if (ctrl && e.Key == Key.N) NewTab();
            else if (ctrl && e.Key == Key.O) _ = OpenAsync();
            else if (ctrl && e.Key == Key.S) _ = SaveAsync(false);
            else if (ctrlShift && e.Key == Key.S) _ = SaveAsync(true);
            else if (ctrl && e.Key == Key.W && _tabs.SelectedItem is TabItem item) _ = CloseTabAsync(item);
            else if (ctrl && e.Key == Key.R && Active != null) Active.ShowResults(!Active.ResultsVisible);
            else if (e.Key == Key.F8 && e.KeyModifiers == KeyModifiers.None) ShowObjects(!ObjectsVisible);
            else if (ctrlShift && e.Key == Key.R)
            {
                _state.ReloadColors();
                foreach (var tab in Tabs) tab.RaiseChanged();
                Active?.RefreshSuggestions();
                _status.Text = "Reloading suggestions…";
            }
            else return;
            e.Handled = true;
        }
    }

    internal static class Dialogs
    {
        public static async Task<bool> ConfirmAsync(Window owner, string question, string yes)
        {
            var dialog = new Window
            {
                Title = "SqlSense Studio",
                SizeToContent = SizeToContent.WidthAndHeight,
                CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
            };
            Ui.Dialog(dialog);
            var ok = Ui.DialogButton(yes);
            var cancel = Ui.DialogButton("Cancel");
            cancel.IsCancel = cancel.IsDefault = true;
            ok.Click += (s, e) => dialog.Close(true);
            cancel.Click += (s, e) => dialog.Close(false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Space2, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(Ui.Space4), Spacing = Ui.Space4, MinWidth = 320 };
            panel.Children.Add(new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 });
            panel.Children.Add(buttons);
            dialog.Content = panel;
            return await dialog.ShowDialog<bool>(owner);
        }
    }
}
