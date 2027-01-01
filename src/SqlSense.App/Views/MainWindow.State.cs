using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SqlSense.Diagnostics;
using SqlSense.Schema;
using SqlSense.Settings;

namespace SqlSense.App.Views
{
    // What the window remembers (UiState), the recent files, the settings dialog, and the two files of the app that
    // are edited as text in a query tab (settings.json, connection-colors.txt).
    internal sealed partial class MainWindow
    {
        private const double DefaultWidth = 1180, DefaultHeight = 760, DefaultObjectsWidth = 260;

        private double _objectsWidth = DefaultObjectsWidth;
        private string _closedConnection;
        private ColorMenu _colorMenu;

        /// <summary>The last few places and sizes the window had while it was an ordinary window, the latest last.</summary>
        private readonly List<(PixelPoint Position, Size Size)> _normal = new List<(PixelPoint, Size)>();

        internal int TabCount => _tabs.Items.Count;
        internal double ObjectsWidth => _body.ColumnDefinitions[0].Width.Value;

        // ------------------------------------------------------------------ window state

        /// <summary>Opens where and as large as last time, as far as today's screens allow.</summary>
        private void RestoreWindow()
        {
            Width = DefaultWidth;
            Height = DefaultHeight;
            PositionChanged += (s, e) => TrackNormal();
            Resized += (s, e) =>
            {
                TrackNormal();
                // The list never takes more than its share of a window made narrower.
                var column = _body.ColumnDefinitions[0];
                if (ObjectsVisible && column.ActualWidth > MaxObjectsWidth(e.ClientSize.Width)) column.Width = new GridLength(MaxObjectsWidth(e.ClientSize.Width));
            };

            var ui = _state.Ui;
            if (ui.ObjectsWidth is double objects) _objectsWidth = objects;
            if (ui.Width is double width && ui.Height is double height)
            {
                var place = UiState.Place(ui.X, ui.Y, width, height, ScreenAreas());
                Width = place.Width;
                Height = place.Height;
                if (place.X is int x && place.Y is int y)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual;
                    Position = new PixelPoint(x, y);
                }
            }
            if (ui.Maximized) WindowState = WindowState.Maximized;
        }

        /// <summary>At most half the window, and never narrower than it can be read.</summary>
        private static double MaxObjectsWidth(double window) =>
            double.IsNaN(window) || window <= 0 ? DefaultObjectsWidth : Math.Max(120, window / 2);

        private void TrackNormal()
        {
            if (WindowState != WindowState.Normal) return;
            var now = (Position, ClientSize);
            if (_normal.Count > 0 && _normal[_normal.Count - 1].Equals(now)) return;
            _normal.Add(now);
            if (_normal.Count > 8) _normal.RemoveAt(0);
        }

        /// <summary>
        /// Where the window was as an ordinary window. While it is maximized, a size equal to the one it has now is
        /// not that: some platforms report the new size before they report the new state.
        /// </summary>
        internal static (PixelPoint Position, Size Size)? NormalBounds(IReadOnlyList<(PixelPoint Position, Size Size)> seen, bool normal, Size now)
        {
            for (var i = seen.Count - 1; i >= 0; i--)
                if (normal || seen[i].Size != now) return seen[i];
            return null;
        }

        /// <summary>The working areas of the screens, the primary one first; empty when the platform doesn't say.</summary>
        private List<ScreenArea> ScreenAreas()
        {
            var areas = new List<ScreenArea>();
            try
            {
                var screens = Screens?.All;
                if (screens == null) return areas;
                foreach (var screen in screens.OrderByDescending(s => s.IsPrimary))
                {
                    var area = screen.WorkingArea;
                    if (area.Width > 0 && area.Height > 0) areas.Add(new ScreenArea(area.X, area.Y, area.Width, area.Height, screen.Scaling));
                }
            }
            catch (Exception ex)
            {
                Log.Info("Screens not read: " + ex.Message);
            }
            return areas;
        }

        /// <summary>Writes what the window remembers; called once it is certain to close.</summary>
        private void SaveState()
        {
            if (_state.StatePath == null) return;
            try
            {
                var ui = _state.Ui;
                var normal = WindowState == WindowState.Normal;
                if (normal) TrackNormal();
                ui.Maximized = WindowState == WindowState.Maximized;
                // Maximized for the whole session: the size remembered at start is still the one to come back to.
                if (NormalBounds(_normal, normal, ClientSize) is (PixelPoint position, Size size))
                {
                    ui.X = position.X;
                    ui.Y = position.Y;
                    ui.Width = size.Width;
                    ui.Height = size.Height;
                }
                ui.ObjectsShown = ObjectsVisible;
                ui.ObjectsWidth = ObjectsVisible && _body.ColumnDefinitions[0].ActualWidth > 0 ? _body.ColumnDefinitions[0].ActualWidth : _objectsWidth;
                var active = Active;
                active?.RememberSplit();
                if (active?.ConnectionName != null) ui.LastConnection = active.ConnectionName;
                _state.SaveUi();
            }
            catch (Exception ex)
            {
                Log.Error("Saving the window state", ex);
            }
        }

        // ------------------------------------------------------------------ recent files

        /// <summary>The arrow next to Open: the files opened lately that still exist.</summary>
        private Button RecentButton()
        {
            var button = Button("", "Recent files", () => { });
            button.Content = new TextBlock { Text = "▾", FontSize = Ui.Caption, Opacity = Ui.Muted, VerticalAlignment = VerticalAlignment.Center };
            button.Padding = new Thickness(Ui.Space1, 0);
            button.Margin = new Thickness(-Ui.Space1, 0, 0, 0);
            var flyout = new MenuFlyout();
            void Fill(List<string> files)
            {
                flyout.Items.Clear();
                foreach (var path in files)
                {
                    // Text blocks, not a string: a menu reads "_" in a string as an access key.
                    var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Space3 };
                    header.Children.Add(new TextBlock { Text = Path.GetFileName(path) });
                    header.Children.Add(new TextBlock { Text = ShortDirectory(path), Opacity = Ui.Faint });
                    var item = new MenuItem { Header = header };
                    item.Click += (a, b) => OpenFile(path);
                    flyout.Items.Add(item);
                }
                if (flyout.Items.Count == 0) flyout.Items.Add(new MenuItem { Header = "No recent files", IsEnabled = false });
            }
            flyout.Opening += async (s, e) =>
            {
                // At once with what was found last time (a file on a mount that doesn't answer must not hold the
                // menu up); again when the files have been looked for.
                Fill(_recentFound ?? _state.Ui.RecentFiles.ToList());
                try
                {
                    var found = await RecentFilesAsync();
                    if (flyout.IsOpen) Fill(found);
                }
                catch (Exception ex)
                {
                    Log.Error("Recent files", ex);
                }
            };
            button.Flyout = flyout;
            // Looked for once now, so the first opening already shows only what exists.
            Opened += async (s, e) =>
            {
                try
                {
                    await RecentFilesAsync();
                }
                catch (Exception ex)
                {
                    Log.Error("Recent files", ex);
                }
            };
            return button;
        }

        private List<string> _recentFound;

        /// <summary>Recently opened or saved files that exist now, the latest first; looked for off the UI thread.</summary>
        internal async Task<List<string>> RecentFilesAsync()
        {
            var all = _state.Ui.RecentFiles.ToList();
            var found = await Task.Run(() => all.Where(File.Exists).ToList());
            _recentFound = found;
            return found;
        }

        private static string ShortDirectory(string path)
        {
            var directory = Path.GetDirectoryName(path) ?? "";
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return home.Length > 1 && directory.StartsWith(home, StringComparison.Ordinal) && (directory.Length == home.Length || directory[home.Length] == Path.DirectorySeparatorChar)
                ? "~" + directory.Substring(home.Length)
                : directory;
        }

        private void RememberFile(string path)
        {
            if (_state.IsAppFile(path)) return;
            _state.Ui.AddRecent(path);
            _recentFound = null;
        }

        // ------------------------------------------------------------------ settings

        private async Task ShowSettingsAsync()
        {
            try
            {
                var systemObjects = SqlSenseSettings.Current.IncludeSystemObjects;
                var dialog = new SettingsDialog(_state);
                await dialog.ShowDialog(this);
                if (dialog.Saved)
                {
                    AppFileWritten(_state.SettingsPath);
                    ApplySettings(systemObjects);
                    _status.Text = "Settings saved.";
                }
                if (dialog.OpenFileRequested) OpenSettingsFile();
            }
            catch (Exception ex)
            {
                Log.Error("Settings", ex);
            }
        }

        /// <summary>
        /// Open editors follow the settings now, not at their next change. <paramref name="systemObjectsBefore"/>:
        /// "include system objects" as it was; it is read when metadata loads, so a change loads it again (in the
        /// background, as every load).
        /// </summary>
        internal void ApplySettings(bool systemObjectsBefore)
        {
            foreach (var tab in Tabs) tab.Editor.SettingsChanged();
            if (systemObjectsBefore == SqlSenseSettings.Current.IncludeSystemObjects) return;
            SchemaService.RefreshAll();
            foreach (var tab in Tabs) SchemaService.Refresh(tab.Connection, tab.Database);
        }

        internal void OpenSettingsFile() => OpenAppFile(_state.EnsureSettingsFile);

        internal void OpenColorRules() => OpenAppFile(_state.EnsureColorsFile);

        private void OpenAppFile(Func<string> ensure)
        {
            try
            {
                OpenFile(ensure());
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _status.Text = "Can't create the file: " + ex.Message;
            }
        }

        /// <summary>
        /// The app itself wrote one of its files (a colour picked, settings saved): a tab that has it open and
        /// unchanged shows the new text. A tab with changes of its own keeps them, and asks before it saves over
        /// the file (<see cref="QueryTab.ChangedOnDisk"/>).
        /// </summary>
        internal void AppFileWritten(string path)
        {
            foreach (var tab in Tabs)
            {
                if (!AppState.SamePath(tab.FilePath, path) || tab.IsModified || !tab.ChangedOnDisk) continue;
                try
                {
                    tab.Load(tab.FilePath);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Log.Info("Not reloaded: " + ex.Message);
                }
            }
        }

        /// <summary>A saved tab that was one of the app's own files takes effect at once.</summary>
        private void AfterSave(string path)
        {
            if (AppState.SamePath(path, _state.ColorsPath))
            {
                _state.ReloadColors();
                foreach (var tab in Tabs) tab.RaiseChanged();
                SyncToolbar();
                var errors = _state.Colors.Errors;
                _status.Text = errors.Count == 0 ? "Saved; colours reloaded." : "Saved, but " + errors[0] + (errors.Count > 1 ? $" (and {errors.Count - 1} more)" : "") + ".";
            }
            else if (AppState.SamePath(path, _state.SettingsPath))
            {
                try
                {
                    // A file that can't be read would put every setting back to its default: the ones in use stay.
                    SettingsFile.Read(path, out _);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
                {
                    _status.Text = "Saved, but not applied: " + ex.Message;
                    return;
                }
                var systemObjects = SqlSenseSettings.Current.IncludeSystemObjects;
                _state.ReloadSettings();
                ApplySettings(systemObjects);
                _status.Text = "Saved; settings applied.";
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
            _colorMenu = new ColorMenu(() => _state.Colors, () => Active, SetColor, database => _ = CustomColorAsync(database), OpenColorRules);
            button.Flyout = _colorMenu.Flyout;
            return button;
        }

        internal ColorMenu ColorMenu => _colorMenu;

        /// <summary>The server, or the server and database, a colour would be set for; null (and a word why) when there is none.</summary>
        private string ColorTarget(bool database)
        {
            var tab = Active;
            var server = tab?.Connection?.Server;
            if (string.IsNullOrEmpty(server))
            {
                _status.Text = "Choose a connection first (Connections…).";
                return null;
            }
            if (database && string.IsNullOrEmpty(tab.Database))
            {
                _status.Text = "This query has no database yet.";
                return null;
            }
            return database ? server + "/" + tab.Database : server;
        }

        private async Task CustomColorAsync(bool database)
        {
            try
            {
                if (ColorTarget(database) == null) return;
                // What the colour is for is settled now, whatever is in front when the dialog closes.
                var server = Active.Connection.Server;
                var name = database ? Active.Database : null;
                var dialog = new ColorDialog(database ? server + "/" + name : server, _state.ColorFor(server, name));
                await dialog.ShowDialog(this);
                if (dialog.Result is uint argb) WriteColor(server, name, argb, false);
            }
            catch (Exception ex)
            {
                Log.Error("Custom colour", ex);
            }
        }

        /// <summary>Writes the rule for a server (<paramref name="database"/> null) or a database, and repaints.</summary>
        private void WriteColor(string server, string database, uint? argb, bool remove)
        {
            try
            {
                if (remove && database == null) _state.ClearServerColor(server);
                else _state.SetColor(server, database, argb, remove);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _status.Text = "Can't save " + _state.ColorsPath + ": " + ex.Message;
                return;
            }
            AppFileWritten(_state.ColorsPath);
            foreach (var tab in Tabs) tab.RaiseChanged();
            SyncToolbar();
        }
    }
}
