using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using SqlSense.App.Data;
using SqlSense.App.Views;
using SqlSense.Core.Connections;
using SqlSense.Schema;
using Xunit;

namespace SqlSense.App.Tests
{
    /// <summary>What the app does as a program: its log, its command line, and the process-wide things a window holds.</summary>
    public class HostTests
    {
        [AvaloniaFact]
        public void Under_the_tests_nothing_is_logged_to_a_file_and_a_ui_exception_is_not_swallowed()
        {
            // Only the program's entry point starts the log; the tests host the same App without it.
            Assert.Null(AppLog.FilePath);
            Assert.False(AppLog.Watching);
            AppLog.WatchUiThread();
            Assert.False(AppLog.Watching);
            AppLog.Write("error", "from a test: this line goes nowhere");

            Dispatcher.UIThread.Post(() => throw new InvalidOperationException("thrown on the UI thread by a test"));
            var thrown = Assert.Throws<InvalidOperationException>(() => Dispatcher.UIThread.RunJobs());
            Assert.Equal("thrown on the UI thread by a test", thrown.Message);
        }

        [Fact]
        public void The_state_file_is_still_next_to_where_the_log_would_be()
        {
            Assert.Equal(Path.GetDirectoryName(AppLog.DefaultFilePath), Path.GetDirectoryName(UiState.DefaultPath));
            Assert.EndsWith(Path.Combine("sqlsense", "studio.log"), AppLog.DefaultFilePath);
        }

        [Fact]
        public void A_screenshot_without_a_file_is_a_usage_error()
        {
            Assert.Null(Program.UsageError(Array.Empty<string>()));
            Assert.Null(Program.UsageError(null));
            Assert.Null(Program.UsageError(new[] { "a.sql" }));
            Assert.Null(Program.UsageError(new[] { "--screenshot", "shot.png" }));
            Assert.Equal("shot.png", Program.ScreenshotPath(new[] { "a.sql", "--screenshot", "shot.png" }));
            Assert.Null(Program.ScreenshotPath(new[] { "a.sql" }));

            foreach (var args in new[] { new[] { "--screenshot" }, new[] { "a.sql", "--screenshot" }, new[] { "--screenshot", "--other" }, new[] { "--screenshot", "" } })
            {
                Assert.Null(Program.ScreenshotPath(args));
                var usage = Program.UsageError(args);
                Assert.Contains("--screenshot <file.png>", usage);
                Assert.DoesNotContain("\n", usage);
            }
        }

        [AvaloniaFact]
        public void The_self_check_does_not_move_passwords()
        {
            using var files = new TempFiles();
            Assert.True(new MainWindow(files.Load(), Array.Empty<string>()).MovesPasswords);
            // Not shown, so the check itself does not run here.
            Assert.False(new MainWindow(AppState.Load(files.Connections, files.Settings), new[] { "--screenshot", Path.Combine(files.Root, "shot.png") }).MovesPasswords);
        }

        [AvaloniaFact]
        public void A_closed_window_lets_go_of_what_is_process_wide()
        {
            using var files = new TempFiles();
            var before = SchemaStatus.Sink;
            try
            {
                var first = new MainWindow(files.Load(), Array.Empty<string>());
                first.Show();
                var firstSink = SchemaStatus.Sink;
                Assert.NotNull(firstSink);
                first.CloseWithoutAsking();
                Assert.Null(SchemaStatus.Sink);

                // A window that was replaced as the one told about metadata leaves the newer one's in place.
                var second = new MainWindow(files.Load(), Array.Empty<string>());
                second.Show();
                var third = new MainWindow(files.Load(), Array.Empty<string>());
                third.Show();
                var thirdSink = SchemaStatus.Sink;
                second.CloseWithoutAsking();
                Assert.Same(thirdSink, SchemaStatus.Sink);
                third.CloseWithoutAsking();
                Assert.Null(SchemaStatus.Sink);
            }
            finally
            {
                SchemaStatus.Sink = before;
            }
        }

        [AvaloniaFact]
        public void The_results_follow_the_platforms_keys()
        {
            var keys = Application.Current.PlatformSettings.HotkeyConfiguration;
            Assert.Equal(keys.Copy.Select(g => g.ToString()), Ui.CopyGestures().Select(g => g.ToString()));
            Assert.Equal(keys.SelectAll.Select(g => g.ToString()), Ui.SelectAllGestures().Select(g => g.ToString()));
            Assert.Equal(keys.CommandModifiers, Ui.CommandModifier);

            var set = new ResultSet { Columns = new[] { "Id" }, RightAlign = new[] { true }, Types = new[] { "int" }, Total = 2 };
            set.Rows.Add(new object[] { 1 });
            set.Rows.Add(new object[] { 2 });
            var results = new ResultsView();
            var window = new Window { Content = results, Width = 600, Height = 300 };
            window.Show();
            results.AddResult(set);
            Dispatcher.UIThread.RunJobs();
            var view = results.ViewAt(0);
            var filter = view.Grid.ContextMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "Filter rows…");
            Assert.Equal(new KeyGesture(Key.F, keys.CommandModifiers), filter.InputGesture);

            // Select all, by the platform's own gesture.
            var all = keys.SelectAll[0];
            view.Grid.Focus();
            view.Grid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = all.Key, KeyModifiers = all.KeyModifiers });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, view.Grid.SelectedItems.Count);
            window.Close();
        }
    }

    public class AtomicFileTests
    {
        private static string[] Entries(string directory) => Directory.GetFileSystemEntries(directory).OrderBy(p => p, StringComparer.Ordinal).ToArray();

        [Fact]
        public void An_export_over_a_private_file_stays_private()
        {
            if (OperatingSystem.IsWindows()) return;
            using var files = new TempFiles();
            var path = Path.Combine(files.Root, "Results.csv");
            File.WriteAllText(path, "before");
            const UnixFileMode mine = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            File.SetUnixFileMode(path, mine);

            UnixFileMode whileWriting = 0;
            ResultExport.WriteFile(path, file =>
            {
                // Private from the first byte, not only once it is in place.
                if (!OperatingSystem.IsWindows()) whileWriting = File.GetUnixFileMode(Entries(files.Root).Single(p => p.EndsWith(".tmp", StringComparison.Ordinal)));
                file.Write(new byte[] { (byte)'a', (byte)'b' }, 0, 2);
            });
            Assert.Equal(mine, whileWriting);
            Assert.Equal("ab", File.ReadAllText(path));
            Assert.Equal(mine, File.GetUnixFileMode(path));
            Assert.Equal(new[] { path }, Entries(files.Root));
        }

        [Fact]
        public void A_link_stays_a_link_and_its_target_is_what_is_written()
        {
            if (OperatingSystem.IsWindows()) return;
            using var files = new TempFiles();
            var real = Path.Combine(files.Root, "real");
            Directory.CreateDirectory(real);
            var target = Path.Combine(real, "Results.csv");
            File.WriteAllText(target, "before");
            var link = Path.Combine(files.Root, "link.csv");
            File.CreateSymbolicLink(link, target);
            // A link to a link, and one written relative to its own directory.
            var chain = Path.Combine(files.Root, "chain.csv");
            File.CreateSymbolicLink(chain, "link.csv");

            ResultExport.WriteFile(link, file => file.WriteByte((byte)'1'));
            Assert.Equal(target, new FileInfo(link).LinkTarget);
            Assert.Equal("1", File.ReadAllText(target));
            AtomicFile.Write(chain, "2");
            Assert.Equal("link.csv", new FileInfo(chain).LinkTarget);
            Assert.Equal(target, new FileInfo(link).LinkTarget);
            Assert.Equal("2", File.ReadAllText(target));
            Assert.Equal(new[] { target }, Entries(real));

            // A link whose target is not there yet gets it.
            var dangling = Path.Combine(files.Root, "dangling.csv");
            File.CreateSymbolicLink(dangling, Path.Combine(real, "new.csv"));
            AtomicFile.Write(dangling, "3");
            Assert.NotNull(new FileInfo(dangling).LinkTarget);
            Assert.Equal("3", File.ReadAllText(Path.Combine(real, "new.csv")));
        }

        [Fact]
        public void A_failure_leaves_the_old_file_and_nothing_else()
        {
            using var files = new TempFiles();
            var path = Path.Combine(files.Root, "state.json");
            File.WriteAllText(path, "before");
            Assert.Throws<InvalidOperationException>(() => AtomicFile.Write(path, file =>
            {
                file.WriteByte(1);
                throw new InvalidOperationException("disk trouble");
            }));
            Assert.Equal("before", File.ReadAllText(path));
            Assert.Equal(new[] { path }, Entries(files.Root));

            // The text form writes UTF-8 without a byte order mark, and makes the directory.
            var nested = Path.Combine(files.Root, "a", "b", "settings.json");
            AtomicFile.Write(nested, "{ \"é\": 1 }");
            Assert.Equal(new byte[] { (byte)'{', (byte)' ' }, File.ReadAllBytes(nested).Take(2));
            Assert.Equal("{ \"é\": 1 }", File.ReadAllText(nested));
            Assert.Equal(new[] { nested }, Entries(Path.GetDirectoryName(nested)));
        }

        [Fact]
        public void A_file_in_a_directory_that_takes_no_new_files_is_written_in_place()
        {
            // Not for root, which may write anywhere.
            if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
            using var files = new TempFiles();
            var directory = Path.Combine(files.Root, "shared");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "Results.csv");
            var other = Path.Combine(directory, "new.csv");
            File.WriteAllText(path, "before, and longer than what replaces it");
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                AtomicFile.Write(path, "after");
                Assert.Equal("after", File.ReadAllText(path));
                // A file that is not there can't be made: that is still the error it was.
                Assert.Throws<UnauthorizedAccessException>(() => AtomicFile.Write(other, "x"));
            }
            finally
            {
                File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            Assert.Equal(new[] { path }, Entries(directory));
        }
    }

    public class WindowMemoryTests
    {
        [AvaloniaFact]
        public void A_session_that_stays_maximized_keeps_the_ordinary_place_and_size()
        {
            using var files = new TempFiles();
            new UiState { X = 40, Y = 50, Width = 900, Height = 600, Maximized = true, ObjectsShown = true }.Save(files.State);
            var window = new MainWindow(files.Load(), Array.Empty<string>());
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WindowState.Maximized, window.WindowState);
            window.CloseWithoutAsking();

            var saved = UiState.Load(files.State);
            Assert.True(saved.Maximized);
            Assert.Equal(900, saved.Width);
            Assert.Equal(600, saved.Height);
            Assert.Equal(40, saved.X);
            Assert.Equal(50, saved.Y);
        }

        [Fact]
        public void A_window_closed_while_minimized_comes_back_as_it_was_before()
        {
            Assert.Equal(WindowState.Maximized, MainWindow.ComesBackAs(WindowState.Minimized, WindowState.Maximized));
            Assert.Equal(WindowState.Normal, MainWindow.ComesBackAs(WindowState.Minimized, WindowState.Normal));
            Assert.Equal(WindowState.Normal, MainWindow.ComesBackAs(WindowState.Normal, WindowState.Maximized));
            Assert.Equal(WindowState.Maximized, MainWindow.ComesBackAs(WindowState.Maximized, WindowState.Normal));

            var first = (new PixelPoint(10, 20), new Size(800, 500));
            var last = (new PixelPoint(40, 50), new Size(900, 600));
            var full = (new PixelPoint(0, 0), new Size(1920, 1040));
            // An ordinary window that was minimized keeps its size: the last place it was seen is the one, though
            // its size is the size the window still has.
            Assert.Equal(last, MainWindow.NormalBounds(new[] { first, last }, MainWindow.ComesBackAs(WindowState.Minimized, WindowState.Normal), last.Item2));
            // Minimized from maximized: as for a maximized one, the size it has now is not the ordinary one.
            Assert.Equal(last, MainWindow.NormalBounds(new[] { first, last, full }, MainWindow.ComesBackAs(WindowState.Minimized, WindowState.Maximized), full.Item2));
            Assert.Null(MainWindow.NormalBounds(Array.Empty<(PixelPoint, Size)>(), WindowState.Normal, last.Item2));
        }

        [AvaloniaFact]
        public void A_wide_object_list_is_fitted_to_the_window_as_it_opened_and_remembered_as_it_was()
        {
            using var files = new TempFiles();
            new UiState { Width = 900, Height = 600, Maximized = true, ObjectsShown = true, ObjectsWidth = 700 }.Save(files.State);
            var window = new MainWindow(files.Load(), Array.Empty<string>());
            // Not yet open, and maximized: the width it will have is not known, so nothing is cut to the ordinary one.
            Assert.Equal(700, window.ObjectsWidth);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Math.Min(700, Math.Max(120, window.ClientSize.Width / 2)), window.ObjectsWidth);

            // Hidden, shown and closed without the splitter being touched: the width remembered is the one it had.
            window.ShowObjects(false);
            window.ShowObjects(true);
            window.CloseWithoutAsking();
            Assert.Equal(700, UiState.Load(files.State).ObjectsWidth);
        }

        [AvaloniaFact]
        public void A_width_the_window_forced_on_the_list_is_not_remembered_but_a_dragged_one_is()
        {
            using var files = new TempFiles();
            new UiState { Width = 900, Height = 600, ObjectsShown = true, ObjectsWidth = 1200 }.Save(files.State);
            var window = new MainWindow(files.Load(), Array.Empty<string>());
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(450, window.ObjectsWidth);
            window.CloseWithoutAsking();
            Assert.Equal(1200, UiState.Load(files.State).ObjectsWidth);

            window = new MainWindow(files.Load(), Array.Empty<string>());
            window.Show();
            Dispatcher.UIThread.RunJobs();
            // What the splitter does when it is dragged.
            window.DragObjectsTo(300);
            Dispatcher.UIThread.RunJobs();
            window.CloseWithoutAsking();
            Assert.Equal(300, UiState.Load(files.State).ObjectsWidth);
        }
    }

    public class WindowPlaceTests
    {
        [Fact]
        public void A_place_is_remembered_only_once_it_proves_to_be_an_ordinary_windows()
        {
            var here = (new PixelPoint(40, 50), new Size(900, 600));
            Assert.True(MainWindow.IsOrdinaryPlace(here, WindowState.Normal));
            // By the time it is looked at again, the window has turned out to be on its way to another state.
            Assert.False(MainWindow.IsOrdinaryPlace(here, WindowState.Maximized));
            Assert.False(MainWindow.IsOrdinaryPlace(here, WindowState.Minimized));
            Assert.False(MainWindow.IsOrdinaryPlace(here, WindowState.FullScreen));
            // Where Windows parks a minimized window, said while it still calls the window ordinary.
            Assert.False(MainWindow.IsOrdinaryPlace((new PixelPoint(-32000, -32000), new Size(900, 600)), WindowState.Normal));
            Assert.False(MainWindow.IsOrdinaryPlace((new PixelPoint(40, -32000), new Size(900, 600)), WindowState.Normal));
            Assert.False(MainWindow.IsOrdinaryPlace((new PixelPoint(40, 50), new Size(0, 0)), WindowState.Normal));
            // A screen to the left of the primary one is a place like any other.
            Assert.True(MainWindow.IsOrdinaryPlace((new PixelPoint(-1900, -200), new Size(900, 600)), WindowState.Normal));
        }

        [AvaloniaFact]
        public void Moving_and_resizing_an_open_window_is_remembered()
        {
            using var files = new TempFiles();
            new UiState { X = 40, Y = 50, Width = 900, Height = 600 }.Save(files.State);
            var window = new MainWindow(files.Load(), Array.Empty<string>());
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.Width = 1000;
            window.Height = 700;
            Dispatcher.UIThread.RunJobs();
            // Minimized after that, and closed so: the ordinary size is the one it last had, seen while it was open.
            window.WindowState = WindowState.Minimized;
            Dispatcher.UIThread.RunJobs();
            window.CloseWithoutAsking();
            var saved = UiState.Load(files.State);
            Assert.False(saved.Maximized);
            Assert.Equal(1000, saved.Width);
            Assert.Equal(700, saved.Height);
        }

        [AvaloniaFact]
        public void A_list_dragged_shut_comes_back_wide_enough_to_read()
        {
            using var files = new TempFiles();
            new UiState { Width = 900, Height = 600, ObjectsShown = true, ObjectsWidth = 300 }.Save(files.State);
            var window = new MainWindow(files.Load(), Array.Empty<string>());
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.DragObjectsTo(0);
            Dispatcher.UIThread.RunJobs();
            window.ShowObjects(false);
            Assert.Equal(0, window.ObjectsWidth);
            window.ShowObjects(true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.ObjectsVisible);
            Assert.Equal(120, window.ObjectsWidth);
            window.CloseWithoutAsking();
            Assert.Equal(120, UiState.Load(files.State).ObjectsWidth);
        }
    }

    public class ServerColorTests
    {
        [Fact]
        public void Same_as_the_server_holds_against_a_rule_with_wildcards()
        {
            using var files = new TempFiles();
            var state = files.Load();
            File.WriteAllText(state.ColorsPath, "prod-1 = Green\n*/Sales* = Red\nprod-1/Sales = Blue\n");
            state.ReloadColors();

            state.UseServerColor("prod-1", "Sales");
            Assert.Equal("prod-1 = Green\nprod-1/Sales = Green\n*/Sales* = Red\n", File.ReadAllText(state.ColorsPath));
            Assert.Equal(state.ColorFor("prod-1", "Other"), state.ColorFor("prod-1", "Sales"));
            Assert.Equal("Green", ColorMenu.InEffect(state.Colors, "prod-1", "Sales", true));
            // Other databases of the pattern are painted as before.
            Assert.Equal(state.ColorFor("other", "Sales2"), state.ColorFor("prod-1", "SalesArchive"));

            // A server without a colour: none, not the wildcard's.
            state.UseServerColor("prod-2", "Sales");
            Assert.Null(state.ColorFor("prod-2", "Sales"));
            Assert.Equal(ColorMenu.None, ColorMenu.InEffect(state.Colors, "prod-2", "Sales", true));

            // No wildcard in the way: the rule just goes, and the server's applies.
            File.WriteAllText(state.ColorsPath, "prod-1 = Green\nprod-1/Hr = Blue\n");
            state.ReloadColors();
            state.UseServerColor("prod-1", "Hr");
            Assert.Equal("prod-1 = Green\n", File.ReadAllText(state.ColorsPath));
            Assert.Equal(ColorMenu.Server, ColorMenu.InEffect(state.Colors, "prod-1", "Hr", true));
        }
    }
}
