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
using SqlSense.App.Data;
using SqlSense.Core.Completion;
using SqlSense.Core.Connections;
using SqlSense.Core.Schema;
using SqlSense.Diagnostics;
using SqlSense.Schema;

namespace SqlSense.App.Views
{
    internal sealed partial class MainWindow : Window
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
        private readonly TextBlock _selection = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = Ui.Small, Opacity = Ui.Muted, Margin = new Thickness(Ui.Space4, 0, 0, 0) };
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
            RestoreWindow();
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
            tools.Children.Add(RecentButton());
            tools.Children.Add(Button("Save", "Save (Ctrl+S)", () => _ = SaveAsync(false)));
            tools.Children.Add(Ui.Separator());
            tools.Children.Add(Button("Format", "Format the selection or the script (Ctrl+Shift+F)", () => Active?.Editor.Format()));
            tools.Children.Add(Ui.Separator());
            tools.Children.Add(Button("Settings…", "Suggestions, formatting and other options (Ctrl+,)", () => _ = ShowSettingsAsync()));
            var bar = Ui.Paint(new Border { Child = tools, BorderThickness = new Thickness(0, 0, 0, 1) }, Border.BorderBrushProperty, Ui.Line);

            var statusBar = new DockPanel { Margin = new Thickness(Ui.Space2, Ui.Space1), LastChildFill = true };
            DockPanel.SetDock(_position, Dock.Right);
            DockPanel.SetDock(_schema, Dock.Right);
            statusBar.Children.Add(_position);
            statusBar.Children.Add(_schema);
            DockPanel.SetDock(_selection, Dock.Right);
            statusBar.Children.Add(_selection);
            statusBar.Children.Add(_status);

            // The connection's colour fills the inner border; the outer one draws the line above the bar.
            _statusBorder.Child = statusBar;
            var statusFrame = Ui.Paint(new Border { Child = _statusBorder, BorderThickness = new Thickness(0, 1, 0, 0) }, Border.BorderBrushProperty, Ui.Line);

            _tabs.Padding = new Thickness(0);

            // The list is filled for the query in front at that moment, and everything done from it is for that
            // query on that connection: it follows a change of query only a little later (RefreshObjects).
            _objects = new ObjectBrowser(() =>
            {
                var tab = Active;
                _listOrigin = tab == null ? null : new ScriptOrigin(tab);
                return tab?.CurrentSchema;
            });
            _objects.InsertName += name =>
            {
                // Only into the query the list is for, and only while that one is in front.
                var origin = _listOrigin;
                if (!IsLive(origin) || !ReferenceEquals(Active, origin.Tab)) return;
                var editor = origin.Tab.Editor;
                editor.Document.Replace(editor.SelectionStart, editor.SelectionLength, name);
                editor.Focus();
            };
            _objects.OpenScript += text => OpenScript(text, _listOrigin, _objects.Database);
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
            // Both are process-wide: they let go of this window when it has closed.
            Action<string> problem = text => Dispatcher.UIThread.Post(() => _status.Text = text);
            Action<string, string, string> sink = (kind, label, message) => Dispatcher.UIThread.Post(() => _schema.Text = message);
            AppLog.Problem += problem;
            SchemaStatus.Sink = sink;
            Closed += (s, e) =>
            {
                AppLog.Problem -= problem;
                if (ReferenceEquals(SchemaStatus.Sink, sink)) SchemaStatus.Sink = null;
            };
            Closing += OnClosing;
            // The self-check changes nothing of the user's: passwords stay where they are.
            var screenshot = Program.ScreenshotPath(args);
            MovesPasswords = screenshot == null;
            if (MovesPasswords) Opened += (s, e) => _ = MovePasswordsAsync();

            FillConnections();
            foreach (var file in FilesToOpen(args)) OpenFile(file);
            // None named, or none that could be read: there is always a query.
            if (_tabs.Items.Count == 0) NewTab();
            if (state.LoadWarning != null) _status.Text = state.LoadWarning;

            if (screenshot != null) Opened += async (s, e) => await SelfCheck.RunAsync(this, screenshot);
        }

        /// <summary>
        /// The files the command line names that exist. Not what "--screenshot" writes: a second self-check with
        /// the same name would open the first one's picture and report as scripts.
        /// </summary>
        internal static List<string> FilesToOpen(string[] args)
        {
            var screenshot = Program.ScreenshotPath(args);
            return (args ?? Array.Empty<string>())
                .Where(a => !a.StartsWith("--", StringComparison.Ordinal) && File.Exists(a))
                .Where(a => screenshot == null || !(AppState.SamePath(a, screenshot) || AppState.SamePath(a, screenshot + ".txt")))
                .ToList();
        }

        /// <summary>False for the self-check ("--screenshot"), which leaves the connections file as it is.</summary>
        internal bool MovesPasswords { get; }

        internal AppState State => _state;
        internal QueryTab Active => (_tabs.SelectedItem as TabItem)?.Content as QueryTab;
        internal IEnumerable<QueryTab> Tabs => _tabs.Items.OfType<TabItem>().Select(t => t.Content).OfType<QueryTab>();

        /// <summary>Asks before unsaved queries are lost; closing a single tab asks the same.</summary>
        private async void OnClosing(object sender, WindowClosingEventArgs e)
        {
            try
            {
                var unsaved = _closeConfirmed ? 0 : Tabs.Count(t => t.IsModified && t.Editor.Text.Trim().Length > 0);
                if (unsaved == 0)
                {
                    SaveState();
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
            // Hidden and shown again, it comes back as wide as it was dragged.
            KeepDraggedWidth();
            _objects.IsVisible = show;
            _objectsToggle.IsChecked = show;
            _body.Children[1].IsVisible = show;
            FitObjects();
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

        /// <summary>What the object list was last filled for.</summary>
        private ScriptOrigin _listOrigin;

        /// <summary>
        /// The origin is still there to open a script on: its query is open and on the very connection it was on
        /// when the script was asked for (the same object, not the same name: a name can be pointed elsewhere).
        /// </summary>
        private bool IsLive(ScriptOrigin origin) =>
            origin != null && ItemOf(origin.Tab) != null && ReferenceEquals(origin.Tab.Connection, origin.Connection);

        /// <summary>A script made for a query as it is now.</summary>
        internal QueryTab OpenScript(string text, QueryTab origin) => OpenScript(text, origin == null ? null : new ScriptOrigin(origin));

        /// <summary>
        /// Opens a script as a new query on the connection of <paramref name="origin"/>, the query it was made for,
        /// whichever query is in front by now; in that query itself when it is still empty. The new query gets the
        /// origin's connection itself, not whatever its name stands for today. <paramref name="database"/> is the
        /// database the script is for (null: the one the origin was in): when the query it lands in is in another,
        /// the script starts with a USE. Without a live origin (closed meanwhile, or moved to another connection)
        /// the script opens with no connection, says so, and names its database: it must never run somewhere it
        /// was not made for.
        /// </summary>
        internal QueryTab OpenScript(string text, ScriptOrigin origin, string database = null)
        {
            database = database ?? origin?.Database;
            QueryTab tab;
            if (!IsLive(origin))
            {
                tab = AddTab(null, null, null);
                text = InDatabase(text, database, null);
                _status.Text = NoConnectionForScript;
            }
            else
            {
                var source = origin.Tab;
                text = InDatabase(text, database, source);
                // Not while it runs: a run may end in another database, and the USE above was decided for this one.
                if (source.FilePath == null && source.Editor.Text.Length == 0 && !source.IsRunning)
                {
                    tab = source;
                    Select(source);
                }
                else tab = AddTab(source.ConnectionName, source.Connection, source.Database);
            }
            tab.Editor.Text = text;
            tab.Editor.CaretOffset = 0;
            return tab;
        }

        internal const string NoConnectionForScript = "Opened without a connection: the query this script was made for is closed or on another connection now.";

        /// <summary>Brings a query to the front.</summary>
        internal void Select(QueryTab tab)
        {
            if (ItemOf(tab) is TabItem item) _tabs.SelectedItem = item;
        }

        /// <summary>What the status bar says.</summary>
        internal string StatusText => _status.Text;

        private TabItem ItemOf(QueryTab tab) => _tabs.Items.OfType<TabItem>().FirstOrDefault(t => ReferenceEquals(t.Content, tab));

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
        internal async Task ScriptObjectAsync(DbObject obj, bool alter = true)
        {
            var name = obj.QualifiedName;
            // The query the list was filled for, which is where the object is: not whichever is in front now.
            var origin = _listOrigin;
            if (!IsLive(origin))
            {
                _status.Text = $"{name} was not scripted: the query this list is for is closed or on another connection now.";
                return;
            }
            var tab = origin.Tab;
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
                // The definition took a while: the query it was asked from may be closed or on another connection by
                // now, and the one in front is not where this script belongs.
                var live = IsLive(origin);
                OpenScript(script, origin, database);
                _status.Text = $"Scripted {name} as {(alter ? "ALTER" : "CREATE")}." + (live ? "" : " " + NoConnectionForScript);
            }
            catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException || ex is InvalidOperationException)
            {
                _status.Text = $"Couldn't read the definition of {name}: {FirstLine(ex.Message)}";
            }
        }

        // ------------------------------------------------------------------ connection colours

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
            WriteColor(server, database ? tab.Database : null, argb, remove);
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
            foreach (var block in new[] { _status, _schema, _selection, _position })
            {
                if (text == null) block.ClearValue(TextBlock.ForegroundProperty);
                else block.Foreground = text;
            }
        }

        /// <summary>A toolbar button: no plate until the pointer is on it.</summary>
        private static Button Button(string text, string tip, Action action) => Ui.Button(text, tip, action, quiet: true);

        // ------------------------------------------------------------------ tabs

        /// <summary>A new query on the connection and database of the one in front (the start connection when that has none).</summary>
        internal QueryTab NewTab()
        {
            var current = Active;
            return AddTab(current?.ConnectionName ?? _state.StartConnectionName, null, current?.ConnectionName != null ? current.Database : null);
        }

        /// <summary>
        /// A new query, in front, on the saved connection of this name (null: none), or on
        /// <paramref name="resolved"/> under that name when given, and in this database (null: the connection's own).
        /// </summary>
        private QueryTab AddTab(string connection, SsmsConnectionInfo resolved, string database)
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
            tab.OpenScript += (set, text) => _ = OpenResultScriptAsync(tab, set, text);
            tab.SelectionSummary += text =>
            {
                if (ReferenceEquals(Active, tab)) _selection.Text = text;
            };
            tab.Editor.TextArea.Caret.PositionChanged += (s, e) =>
            {
                if (ReferenceEquals(Active, tab)) RefreshObjects();
                if (ReferenceEquals(Active, tab)) _position.Text = $"Ln {tab.Editor.TextArea.Caret.Line}, Col {tab.Editor.TextArea.Caret.Column}";
            };
            Refresh();

            _tabs.Items.Add(item);
            _tabs.SelectedItem = item;
            if (resolved != null) tab.UseConnection(connection, resolved);
            else if (connection != null) tab.UseConnection(connection);
            tab.UseDatabase(database);
            SyncToolbar();
            _ = FillDatabasesAsync(tab);
            Dispatcher.UIThread.Post(() => tab.Editor.Focus(), DispatcherPriority.Background);
            return tab;
        }

        /// <summary>
        /// What a script made from a result is for: the connection its rows came from and the database that was in
        /// when they were read. A result no run produced counts as the query's own, as it is now.
        /// </summary>
        internal static ScriptOrigin ResultOrigin(QueryTab tab, ResultSet set) =>
            set?.Connection != null ? new ScriptOrigin(tab, set.Connection, set.Database) : new ScriptOrigin(tab);

        /// <summary>Opens a script being made from a result of <paramref name="tab"/> once it is written.</summary>
        private async Task OpenResultScriptAsync(QueryTab tab, ResultSet set, Task<string> text)
        {
            // Settled before the wait: by the time the text is there, the query may have run something else,
            // somewhere else.
            var origin = ResultOrigin(tab, set);
            try
            {
                OpenScript(await text, origin);
            }
            catch (Exception ex)
            {
                Log.Error("INSERT script", ex);
                _status.Text = "INSERT script failed: " + ex.Message;
            }
        }

        /// <summary>Closes a query, as its × does.</summary>
        internal Task CloseAsync(QueryTab tab) => ItemOf(tab) is TabItem item ? CloseTabAsync(item) : Task.CompletedTask;

        private async Task CloseTabAsync(TabItem item)
        {
            var tab = (QueryTab)item.Content;
            if (tab.IsModified && tab.Editor.Text.Trim().Length > 0 && !await Dialogs.ConfirmAsync(this, $"Close {tab.Title} without saving?", "Close")) return;
            tab.Dispose();
            _tabs.Items.Remove(item);
            if (_tabs.Items.Count > 0) return;
            // It was the last one: the query that takes its place stays on its connection, if that is still a saved one.
            var name = tab.ConnectionName == null ? null : _state.ConnectionNames.FirstOrDefault(n => string.Equals(n, tab.ConnectionName, StringComparison.OrdinalIgnoreCase));
            AddTab(name ?? _state.StartConnectionName, null, null);
        }

        internal void OpenFile(string path)
        {
            try
            {
                // One spelling of a path everywhere: a tab, the recent files and the app's own files are found by it.
                path = Path.GetFullPath(path);
                var existing = _tabs.Items.OfType<TabItem>().FirstOrDefault(t => AppState.SamePath((t.Content as QueryTab)?.FilePath, path));
                if (existing != null)
                {
                    _tabs.SelectedItem = existing;
                    return;
                }
                // Read before a tab is made for it: a file that can't be read leaves no empty tab behind.
                var text = SqlSense.Data.Connections.TextFile.Read(path, out var encoding);
                var tab = Active != null && Active.FilePath == null && Active.Editor.Text.Length == 0 ? Active : NewTab();
                tab.Load(path, text, encoding);
                RememberFile(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _status.Text = "Can't open " + path + ": " + ex.Message;
                // Gone (the recent files still listed it): not offered again. A directory that is not there may be
                // a drive that is not mounted today: that file stays on the list.
                if (ex is FileNotFoundException) ForgetFile(path);
            }
        }

        /// <summary>
        /// Files opened from the file manager or the command line while this window is open become tabs of it
        /// (of the window used last, when there are several).
        /// </summary>
        internal void TakeFilesFromOutside(string directory)
        {
            var closed = false;
            var running = RunningApp.Listen(directory, files => Dispatcher.UIThread.InvokeAsync(() =>
            {
                // Closed in the meantime: the program that asks opens them itself.
                if (closed) return false;
                foreach (var file in files) OpenFile(file);
                BringToFront();
                return true;
            }).GetTask());
            if (running == null) return;
            Activated += (s, e) => running.Touch();
            Closed += (s, e) =>
            {
                closed = true;
                running.Dispose();
            };
        }

        private void BringToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = ComesBackAs(WindowState, _shownState);
            Activate();
            X11Activation.Request(this);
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
                if (path == tab.FilePath && tab.ChangedOnDisk
                    && !await Dialogs.ConfirmAsync(this, $"{tab.Title} was changed on disk after it was opened here. Overwrite it?", "Overwrite")) return;
                tab.Save(path);
                _status.Text = "Saved " + path;
                RememberFile(path);
                AfterSave(path);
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
            _selection.Text = tab?.Results.SelectionSummary ?? "";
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
            await ConnectionsChangedAsync(dialog.SavedName);
        }

        /// <summary>After the Connections dialog: <paramref name="savedName"/> is the connection saved in it, if one was.</summary>
        internal async Task ConnectionsChangedAsync(string savedName)
        {
            FillConnections();
            var moved = new List<string>();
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
                    // A query with something in it that is on another server from now on: worth a word.
                    if (tab.Connection != null && tab.Editor.Text.Trim().Length > 0 && !string.Equals(tab.Connection.Server, saved.Server, StringComparison.OrdinalIgnoreCase))
                        moved.Add($"{tab.Title} is now on {saved.Server}");
                    tab.UseConnection(tab.ConnectionName);
                    tab.UseDatabase(database);
                    _ = FillDatabasesAsync(tab);
                }
            }
            // A query without a connection takes the one just saved in the dialog. Nothing saved, nothing attached:
            // a script opened without a connection on purpose must not land on the default one this way.
            var active = Active;
            if (active != null && active.ConnectionName == null && savedName != null) active.UseConnection(savedName);
            SyncToolbar();
            if (moved.Count > 0) _status.Text = string.Join("; ", moved) + ": its connection was changed.";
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
            // Ctrl, or Cmd on macOS.
            var ctrl = e.KeyModifiers == Ui.CommandModifier;
            var ctrlShift = e.KeyModifiers == (Ui.CommandModifier | KeyModifiers.Shift);
            if (e.Key == Key.F5 || (ctrl && e.Key == Key.E)) _ = RunAsync();
            else if ((e.Key == Key.Pause || e.Key == Key.Cancel) && e.KeyModifiers == KeyModifiers.Alt) Active?.Cancel();
            else if (ctrlShift && e.Key == Key.F) Active?.Editor.Format();
            else if (ctrl && e.Key == Key.N) NewTab();
            else if (ctrl && e.Key == Key.O) _ = OpenAsync();
            else if (ctrl && e.Key == Key.OemComma) _ = ShowSettingsAsync();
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

    /// <summary>
    /// What a script is made for: a query, the connection it was on when the script was asked for and the database
    /// it was in. The connection is compared by identity when the script arrives.
    /// </summary>
    internal sealed class ScriptOrigin
    {
        public ScriptOrigin(QueryTab tab) : this(tab, tab.Connection, tab.Database)
        {
        }

        public ScriptOrigin(QueryTab tab, SsmsConnectionInfo connection, string database)
        {
            Tab = tab;
            Connection = connection;
            Database = database;
        }

        public QueryTab Tab { get; }
        public SsmsConnectionInfo Connection { get; }
        public string Database { get; }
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
