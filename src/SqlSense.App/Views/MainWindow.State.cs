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
        private ColorMenu _colorMenu;

        /// <summary>
        /// The last few places and sizes the window had while it was an ordinary window, the latest last. Only what
        /// was seen once the window was open: before that the platform reports sizes of its own, and a session that
        /// sees none (maximized throughout) keeps the place and size it started with.
        /// </summary>
        private readonly List<(PixelPoint Position, Size Size)> _normal = new List<(PixelPoint, Size)>();
        private bool _opened;

        /// <summary>The state the window was last shown in: what it goes back to from minimized.</summary>
        private WindowState _shownState;

        /// <summary>What the list's column was last set to here; anything else in it is the user's dragging.</summary>
        private double _objectsSet = double.NaN;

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
                if (!_opened || !ObjectsVisible) return;
                KeepDraggedWidth();
                if (_body.ColumnDefinitions[0].ActualWidth > MaxObjectsWidth(e.ClientSize.Width)) SetObjectsColumn(MaxObjectsWidth(e.ClientSize.Width));
            };
            PropertyChanged += (s, e) =>
            {
                if (e.Property == WindowStateProperty && WindowState != WindowState.Minimized) _shownState = WindowState;
            };
            Opened += (s, e) =>
            {
                _opened = true;
                TrackNormal();
                // Now the window has the width it really opened with (maximized, that is not the remembered one).
                FitObjects();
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
            _shownState = WindowState;
        }

        /// <summary>
        /// The list as wide as it is remembered, within its share of the window: of the window as it is once open,
        /// and before that of the size it will open with, when that is known (an ordinary window).
        /// </summary>
        private void FitObjects()
        {
            // Shown, it can't be dragged shut: a list no one can see, with its button pressed, helps nobody.
            _body.ColumnDefinitions[0].MinWidth = ObjectsVisible ? MinObjectsWidth : 0;
            var width = Math.Max(_objectsWidth, MinObjectsWidth);
            if (!ObjectsVisible) SetObjectsColumn(0);
            else if (_opened) SetObjectsColumn(Math.Min(width, MaxObjectsWidth(ClientSize.Width)));
            else SetObjectsColumn(WindowState == WindowState.Normal ? Math.Min(width, MaxObjectsWidth(Width)) : width);
        }

        /// <summary>The narrowest the list is shown or remembered (as <see cref="UiState.ObjectsWidth"/>).</summary>
        private const double MinObjectsWidth = 120;

        private void SetObjectsColumn(double width)
        {
            _objectsSet = width;
            _body.ColumnDefinitions[0].Width = new GridLength(width);
        }

        /// <summary>
        /// The width to come back to is the one the splitter was last dragged to. A width the window forced on the
        /// list (never more than half of it) is not remembered in its place.
        /// </summary>
        private void KeepDraggedWidth()
        {
            var column = _body.ColumnDefinitions[0];
            if (!ObjectsVisible || double.IsNaN(_objectsSet) || !column.Width.IsAbsolute || Math.Abs(column.Width.Value - _objectsSet) < 0.5) return;
            _objectsWidth = Math.Max(MinObjectsWidth, column.ActualWidth > 0 ? column.ActualWidth : column.Width.Value);
            _objectsSet = column.Width.Value;
        }

        /// <summary>For tests: the column as the splitter leaves it when it is dragged.</summary>
        internal void DragObjectsTo(double width) => _body.ColumnDefinitions[0].Width = new GridLength(width);

        /// <summary>At most half the window, and never narrower than it can be read.</summary>
        private static double MaxObjectsWidth(double window) =>
            double.IsNaN(window) || window <= 0 ? DefaultObjectsWidth : Math.Max(MinObjectsWidth, window / 2);

        /// <summary>
        /// Notes where the window is, to be kept once it proves to be an ordinary window's place: some platforms
        /// report the place or size of the state they are changing to while they still report the old state
        /// (Windows: a minimized window "at" -32000, a maximized one's corner with the ordinary size). So the place
        /// is read when the dispatcher next comes round, and kept only if the window is an ordinary one then.
        /// </summary>
        private void TrackNormal()
        {
            if (!_opened || WindowState != WindowState.Normal || _confirming) return;
            _confirming = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(ConfirmNormal, Avalonia.Threading.DispatcherPriority.Background);
        }

        private bool _confirming;

        private void ConfirmNormal()
        {
            _confirming = false;
            var now = (Position, ClientSize);
            if (!IsOrdinaryPlace(now, WindowState)) return;
            if (_normal.Count > 0 && _normal[_normal.Count - 1].Equals(now)) return;
            _normal.Add(now);
            if (_normal.Count > 8) _normal.RemoveAt(0);
        }

        /// <summary>
        /// Whether where the window is now is an ordinary window's place, to remember: the window is an ordinary
        /// one, and it is somewhere on a screen (not where a platform parks a minimized window) with a size.
        /// </summary>
        internal static bool IsOrdinaryPlace((PixelPoint Position, Size Size) place, WindowState state) =>
            state == WindowState.Normal && place.Position.X > -30000 && place.Position.Y > -30000
            && place.Size.Width > 0 && place.Size.Height > 0;

        /// <summary>The state a window comes back in: for a minimized one, the state it was minimized from.</summary>
        internal static WindowState ComesBackAs(WindowState now, WindowState shown) => now == WindowState.Minimized ? shown : now;

        /// <summary>
        /// Where the window was as an ordinary window; null when it was not seen as one. <paramref name="state"/> is
        /// the state it comes back in (<see cref="ComesBackAs"/>). While that is maximized or full screen, a size
        /// equal to the one it has now is not the ordinary one: some platforms report the new size before they
        /// report the new state. An ordinary window, minimized or not, was last where it was last seen.
        /// </summary>
        internal static (PixelPoint Position, Size Size)? NormalBounds(IReadOnlyList<(PixelPoint Position, Size Size)> seen, WindowState state, Size now)
        {
            var filter = state == WindowState.Maximized || state == WindowState.FullScreen;
            for (var i = seen.Count - 1; i >= 0; i--)
                if (!filter || seen[i].Size != now) return seen[i];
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
                // Where it is as it closes needs no waiting to be believed: the state is settled.
                ConfirmNormal();
                // Closed while minimized: it comes back as it was before that.
                var state = ComesBackAs(WindowState, _shownState);
                ui.Maximized = state == WindowState.Maximized;
                // Maximized for the whole session: the size remembered at start is still the one to come back to.
                if (NormalBounds(_normal, state, ClientSize) is (PixelPoint position, Size size))
                {
                    ui.X = position.X;
                    ui.Y = position.Y;
                    ui.Width = size.Width;
                    ui.Height = size.Height;
                }
                ui.ObjectsShown = ObjectsVisible;
                KeepDraggedWidth();
                ui.ObjectsWidth = _objectsWidth;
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

        private void ForgetFile(string path)
        {
            _state.Ui.RemoveRecent(path);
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
                    _status.Text = dialog.SavedMessage;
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
                else if (remove) _state.UseServerColor(server, database);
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
