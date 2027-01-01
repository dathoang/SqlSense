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

namespace SqlSense.App.Views
{
    // What the window remembers (UiState), the recent files, the settings dialog, and the two files of the app that
    // are edited as text in a query tab (settings.json, connection-colors.txt).
    internal sealed partial class MainWindow
    {
        private const double DefaultWidth = 1180, DefaultHeight = 760, DefaultObjectsWidth = 260;

        /// <summary>False for the self-check, which must look the same on every run and leave no trace.</summary>
        private bool _keepState = true;
        private double _objectsWidth = DefaultObjectsWidth;
        private PixelPoint? _normalPosition;
        private Size? _normalSize;
        private ColorMenu _colorMenu;

        // ------------------------------------------------------------------ window state

        /// <summary>Opens where and as large as last time, as far as today's screens allow.</summary>
        private void RestoreWindow(string[] args)
        {
            _keepState = Array.IndexOf(args ?? Array.Empty<string>(), "--screenshot") < 0;
            Width = DefaultWidth;
            Height = DefaultHeight;
            // While the window is neither maximized nor minimized: that is the size and place to come back to.
            PositionChanged += (s, e) =>
            {
                if (WindowState == WindowState.Normal) _normalPosition = e.Point;
            };
            Resized += (s, e) =>
            {
                if (WindowState == WindowState.Normal) _normalSize = e.ClientSize;
            };
            if (!_keepState) return;

            var ui = _state.Ui;
            if (ui.ObjectsWidth is double objects) _objectsWidth = objects;
            if (ui.Width == null || ui.Height == null) return;
            var place = UiState.Place(ui.X, ui.Y, ui.Width.Value, ui.Height.Value, ScreenAreas());
            Width = place.Width;
            Height = place.Height;
            if (place.X is int x && place.Y is int y)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = new PixelPoint(x, y);
            }
            if (ui.Maximized) WindowState = WindowState.Maximized;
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
            if (!_keepState) return;
            try
            {
                var ui = _state.Ui;
                ui.Maximized = WindowState == WindowState.Maximized;
                if (WindowState == WindowState.Normal)
                {
                    ui.X = Position.X;
                    ui.Y = Position.Y;
                    ui.Width = ClientSize.Width;
                    ui.Height = ClientSize.Height;
                }
                else if (_normalSize is Size size && size != ClientSize)
                {
                    // Maximized or minimized: the size to restore to is the last one it had as an ordinary window.
                    // (A size equal to the present one was reported while maximizing, before the state changed:
                    // what was remembered at start is better than that.)
                    ui.Width = size.Width;
                    ui.Height = size.Height;
                    if (_normalPosition is PixelPoint point)
                    {
                        ui.X = point.X;
                        ui.Y = point.Y;
                    }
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
            flyout.Opening += (s, e) =>
            {
                flyout.Items.Clear();
                foreach (var path in RecentFiles())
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
            };
            button.Flyout = flyout;
            return button;
        }

        /// <summary>Recently opened or saved files that exist now, the latest first.</summary>
        internal List<string> RecentFiles() => _state.Ui.RecentFiles.Where(File.Exists).ToList();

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
            if (!IsAppFile(path)) _state.Ui.AddRecent(path);
        }

        // ------------------------------------------------------------------ settings

        private async Task ShowSettingsAsync()
        {
            try
            {
                var dialog = new SettingsDialog(_state);
                await dialog.ShowDialog(this);
                if (dialog.Saved)
                {
                    ApplySettings();
                    _status.Text = "Settings saved.";
                }
                if (dialog.OpenFileRequested) OpenSettingsFile();
            }
            catch (Exception ex)
            {
                Log.Error("Settings", ex);
            }
        }

        /// <summary>Open editors follow the settings now, not at their next change.</summary>
        internal void ApplySettings()
        {
            foreach (var tab in Tabs) tab.Editor.SettingsChanged();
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

        private static bool SamePath(string a, string b)
        {
            try
            {
                return a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.Ordinal);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException)
            {
                return false;
            }
        }

        /// <summary>One of the app's own files, open as text in a tab.</summary>
        private bool IsAppFile(string path) => SamePath(path, _state.SettingsPath) || SamePath(path, _state.ColorsPath);

        /// <summary>A saved tab that was one of the app's own files takes effect at once.</summary>
        private void AfterSave(string path)
        {
            if (SamePath(path, _state.ColorsPath))
            {
                _state.ReloadColors();
                foreach (var tab in Tabs) tab.RaiseChanged();
                SyncToolbar();
                var errors = _state.Colors.Errors;
                _status.Text = errors.Count == 0 ? "Saved; colours reloaded." : "Saved, but " + errors[0] + (errors.Count > 1 ? $" (and {errors.Count - 1} more)" : "") + ".";
            }
            else if (SamePath(path, _state.SettingsPath))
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
                _state.ReloadSettings();
                ApplySettings();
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
                var target = ColorTarget(database);
                if (target == null) return;
                var tab = Active;
                var dialog = new ColorDialog(target, _state.ColorFor(tab.Connection.Server, database ? tab.Database : null));
                await dialog.ShowDialog(this);
                if (dialog.Result is uint argb && ReferenceEquals(Active, tab)) SetColor(database, argb, false);
            }
            catch (Exception ex)
            {
                Log.Error("Custom colour", ex);
            }
        }
    }
}
