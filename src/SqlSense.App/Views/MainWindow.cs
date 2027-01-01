using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SqlSense.Diagnostics;
using SqlSense.Schema;

namespace SqlSense.App.Views
{
    internal sealed class MainWindow : Window
    {
        private readonly AppState _state;
        private readonly TabControl _tabs = new TabControl();
        private readonly ComboBox _connections = new ComboBox { MinWidth = 150, PlaceholderText = "connection" };
        private readonly ComboBox _databases = new ComboBox { MinWidth = 150, PlaceholderText = "database" };
        private readonly Button _run = new Button { Content = "▶ Run" };
        private readonly Button _cancel = new Button { Content = "■ Cancel", IsEnabled = false };
        private readonly TextBlock _status = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _schema = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
        private readonly TextBlock _position = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7, Margin = new Thickness(16, 0, 0, 0) };
        private bool _syncing;
        private bool _closeConfirmed;
        private int _untitled;

        public MainWindow(AppState state, string[] args)
        {
            _state = state;
            Title = "SqlSense Studio";
            Width = 1180;
            Height = 760;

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

            var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 6) };
            bar.Children.Add(_connections);
            bar.Children.Add(_databases);
            bar.Children.Add(_run);
            bar.Children.Add(_cancel);
            bar.Children.Add(Button("Format", "Format the selection or the script (Ctrl+Shift+F)", () => Active?.Editor.Format()));
            bar.Children.Add(new Border { Width = 12 });
            bar.Children.Add(Button("New", "New query (Ctrl+N)", () => NewTab()));
            bar.Children.Add(Button("Open", "Open a script (Ctrl+O)", () => _ = OpenAsync()));
            bar.Children.Add(Button("Save", "Save (Ctrl+S)", () => _ = SaveAsync(false)));
            bar.Children.Add(new Border { Width = 12 });
            bar.Children.Add(Button("Connections…", "Add, change or remove saved connections", () => _ = ManageConnectionsAsync()));

            var statusBar = new DockPanel { Margin = new Thickness(10, 4), LastChildFill = true };
            DockPanel.SetDock(_position, Dock.Right);
            DockPanel.SetDock(_schema, Dock.Right);
            statusBar.Children.Add(_position);
            statusBar.Children.Add(_schema);
            statusBar.Children.Add(_status);

            var root = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            DockPanel.SetDock(statusBar, Dock.Bottom);
            root.Children.Add(bar);
            root.Children.Add(statusBar);
            root.Children.Add(_tabs);
            Content = root;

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

        private static Button Button(string text, string tip, Action action)
        {
            var button = new Button { Content = text };
            ToolTip.SetTip(button, tip);
            button.Click += (s, e) => action();
            return button;
        }

        // ------------------------------------------------------------------ tabs

        internal QueryTab NewTab()
        {
            var tab = new QueryTab(_state, "Query " + ++_untitled);
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontSize = 13 };
            var close = new Button { Content = "×", Padding = new Thickness(5, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 13 };
            header.Children.Add(title);
            header.Children.Add(close);
            var item = new TabItem { Header = header, Content = tab, MinHeight = 30 };
            close.Click += async (s, e) => await CloseTabAsync(item);
            void Refresh()
            {
                title.Text = (tab.IsRunning ? "▶ " : "") + tab.Title + (tab.IsModified ? " •" : "");
                if (ReferenceEquals(Active, tab)) SyncToolbar();
            }
            tab.Changed += Refresh;
            tab.Status += text => _status.Text = text;
            tab.Editor.TextArea.Caret.PositionChanged += (s, e) =>
            {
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
            else if (ctrlShift && e.Key == Key.R)
            {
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
            var ok = new Button { Content = yes };
            var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = true };
            ok.Click += (s, e) => dialog.Close(true);
            cancel.Click += (s, e) => dialog.Close(false);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(18), Spacing = 16, MinWidth = 300 };
            panel.Children.Add(new TextBlock { Text = question });
            panel.Children.Add(buttons);
            dialog.Content = panel;
            return await dialog.ShowDialog<bool>(owner);
        }
    }
}
