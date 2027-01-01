using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using SqlSense.App.Views;
using SqlSense.Core.Connections;
using SqlSense.Core.Formatting;
using SqlSense.Settings;
using Xunit;

// The settings in use are one static for the whole process: a test that saves settings must not run beside one that
// formats or folds with them.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SqlSense.App.Tests
{
    /// <summary>A directory of its own for a test's files, removed afterwards; never the user's.</summary>
    internal sealed class TempFiles : IDisposable
    {
        public TempFiles()
        {
            Root = Path.Combine(Path.GetTempPath(), "sqlsense-app-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }
        public string Connections => Path.Combine(Root, "connections.json");
        public string Settings => Path.Combine(Root, "settings.json");
        public string State => Path.Combine(Root, "state", "state.json");

        public AppState Load() => AppState.Load(Connections, Settings, State);

        public void Dispose()
        {
            // Settings are process-wide: the next test starts from the defaults again.
            SqlSenseSettings.Update(new SqlSenseSettings());
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
            }
        }
    }

    public class UiStateTests
    {
        [Fact]
        public void State_round_trips_through_its_file()
        {
            using var files = new TempFiles();
            var state = new UiState { X = -1200, Y = 40, Width = 1000.4, Height = 700, Maximized = true, ObjectsShown = false, ObjectsWidth = 310, ResultsShare = 0.3, LastConnection = "dev" };
            state.AddRecent(Path.Combine(files.Root, "a.sql"));
            state.AddRecent(Path.Combine(files.Root, "b_c.sql"));
            state.Save(files.State);
            Assert.False(File.Exists(files.State + ".tmp"));

            var read = UiState.Load(files.State);
            Assert.Equal(-1200, read.X);
            Assert.Equal(40, read.Y);
            Assert.Equal(1000, read.Width);
            Assert.Equal(700, read.Height);
            Assert.True(read.Maximized);
            Assert.False(read.ObjectsShown);
            Assert.Equal(310, read.ObjectsWidth);
            Assert.Equal(0.3, read.ResultsShare);
            Assert.Equal("dev", read.LastConnection);
            Assert.Equal(new[] { Path.Combine(files.Root, "b_c.sql"), Path.Combine(files.Root, "a.sql") }, read.RecentFiles);

            // Saved again over the existing file.
            read.Maximized = false;
            read.Save(files.State);
            Assert.False(UiState.Load(files.State).Maximized);
        }

        [Fact]
        public void A_missing_or_damaged_file_is_an_empty_state()
        {
            using var files = new TempFiles();
            Assert.Null(UiState.Load(files.State).Width);
            Assert.Null(UiState.Load(null).ObjectsShown);

            Directory.CreateDirectory(Path.GetDirectoryName(files.State));
            foreach (var text in new[] { "{ \"window\": {", "", "[1, 2]", "null", "\"text\"" })
            {
                File.WriteAllText(files.State, text);
                var state = UiState.Load(files.State);
                Assert.Null(state.Width);
                Assert.Null(state.ObjectsShown);
                Assert.Empty(state.RecentFiles);
            }

            // Values of the wrong kind or out of any sensible range are dropped one by one; the rest is kept.
            File.WriteAllText(files.State, @"{
                ""window"": { ""x"": ""left"", ""y"": 10, ""width"": -5, ""height"": 1e99, ""maximized"": ""yes"" },
                ""objects"": { ""shown"": 1, ""width"": 5 },
                ""resultsShare"": 7,
                ""connection"": 12,
                ""recentFiles"": [ 1, null, ""/tmp/x.sql"", ""/tmp/x.sql"", { } ]
            }");
            var partial = UiState.Load(files.State);
            Assert.Null(partial.X);
            Assert.Null(partial.Width);
            Assert.False(partial.Maximized);
            Assert.Null(partial.ObjectsShown);
            Assert.Equal(120, partial.ObjectsWidth);
            Assert.Equal(0.9, partial.ResultsShare);
            Assert.Null(partial.LastConnection);
            Assert.Equal(new[] { "/tmp/x.sql" }, partial.RecentFiles);
        }

        [Fact]
        public void Recent_files_keep_the_last_ten_without_repeats()
        {
            var state = new UiState();
            for (var i = 0; i < 14; i++) state.AddRecent("/scripts/q" + i + ".sql");
            Assert.Equal(UiState.MaxRecentFiles, state.RecentFiles.Count);
            Assert.Equal("/scripts/q13.sql", state.RecentFiles[0]);
            state.AddRecent("/scripts/q10.sql");
            Assert.Equal(UiState.MaxRecentFiles, state.RecentFiles.Count);
            Assert.Equal("/scripts/q10.sql", state.RecentFiles[0]);
            Assert.Single(state.RecentFiles, f => f == "/scripts/q10.sql");
        }

        [Fact]
        public void A_window_never_opens_off_screen()
        {
            var one = new[] { new ScreenArea(0, 0, 1920, 1040, 1) };
            var two = new[] { new ScreenArea(0, 0, 1920, 1040, 1), new ScreenArea(1920, 0, 2560, 1400, 1) };

            // Where it was, when that is still on a screen.
            var same = UiState.Place(100, 80, 1180, 760, one);
            Assert.Equal((100, 80, 1180.0, 760.0), (same.X, same.Y, same.Width, same.Height));
            var second = UiState.Place(2500, 200, 1180, 760, two);
            Assert.Equal((2500, 200), (second.X, second.Y));

            // The second screen is gone: centred on the first.
            var moved = UiState.Place(2500, 200, 1180, 760, one);
            Assert.Equal((370, 140), (moved.X, moved.Y));
            // Left of, or above, everything.
            var negative = UiState.Place(-5000, -3000, 1180, 760, two);
            Assert.Equal((370, 140), (negative.X, negative.Y));

            // Hanging over an edge: pushed back inside, on the screen it is mostly on.
            var edge = UiState.Place(1500, 900, 1180, 760, one);
            Assert.Equal((740, 280), (edge.X, edge.Y));
            var mostlySecond = UiState.Place(1800, -40, 1180, 760, two);
            Assert.Equal((1920, 0), (mostlySecond.X, mostlySecond.Y));

            // Larger than the screen (it was saved on a bigger one): as large as the screen.
            var large = UiState.Place(0, 0, 3000, 2000, one);
            Assert.Equal((0, 0, 1920.0, 1040.0), (large.X, large.Y, large.Width, large.Height));

            // A scaled screen: the size is in units, the position and the screen in pixels.
            var scaled = UiState.Place(3000, 1500, 1180, 760, new[] { new ScreenArea(0, 0, 3840, 2100, 2) });
            Assert.Equal((1480, 580, 1180.0, 760.0), (scaled.X, scaled.Y, scaled.Width, scaled.Height));

            // Nothing known about the screens, or no position remembered: the system places it.
            Assert.Null(UiState.Place(100, 80, 1180, 760, Array.Empty<ScreenArea>()).X);
            var unplaced = UiState.Place(null, null, 5000, 100, one);
            Assert.Null(unplaced.X);
            Assert.Equal((1920.0, UiState.MinHeight), (unplaced.Width, unplaced.Height));
        }
    }

    public class SettingsFileTests
    {
        private const string Existing = @"{
  // the engine's options
  ""sqlSense"": {
    ""general"": { ""folding"": true, ""snippetsFolder"": ""~/snippets"", ""futureOption"": [1, 2] },
    ""formatting"": { ""keywordCase"": ""Upper"", ""collapse"": { ""caseShorterThan"": 40 } },
    ""somethingNew"": { ""a"": 1 }
  },
  ""app"": { ""objects"": false, ""theme"": ""dark"" },
  ""editor.fontSize"": 14,
}";

        [Fact]
        public void Saving_changes_only_what_was_changed()
        {
            using var files = new TempFiles();
            File.WriteAllText(files.Settings, Existing);
            SettingsFile.Read(files.Settings, out var comments);
            Assert.True(comments);

            SettingsFile.Save(files.Settings, new[]
            {
                new SettingChange("general", "folding", false),
                new SettingChange("suggestions", "includeSystemObjects", false),
                new SettingChange("formatting", "keywordCase", "Lower"),
                new SettingChange("formatting", "indentSize", 2),
                new SettingChange(SettingsFile.AppSection, "maxRows", 500),
            });
            Assert.False(File.Exists(files.Settings + ".tmp"));

            var root = SettingsFile.Read(files.Settings, out comments);
            Assert.False(comments);
            var engine = (JsonObject)root["sqlSense"];
            Assert.False(engine["general"]["folding"].GetValue<bool>());
            Assert.False(engine["suggestions"]["includeSystemObjects"].GetValue<bool>());
            Assert.Equal("Lower", engine["formatting"]["keywordCase"].GetValue<string>());
            Assert.Equal(2, engine["formatting"]["indentSize"].GetValue<int>());
            Assert.Equal(500, root["app"]["maxRows"].GetValue<int>());
            // Everything else is as it was, including what the app has never heard of.
            Assert.Equal("~/snippets", engine["general"]["snippetsFolder"].GetValue<string>());
            Assert.Equal(2, ((JsonArray)engine["general"]["futureOption"]).Count);
            Assert.Equal(40, engine["formatting"]["collapse"]["caseShorterThan"].GetValue<int>());
            Assert.Equal(1, engine["somethingNew"]["a"].GetValue<int>());
            Assert.False(root["app"]["objects"].GetValue<bool>());
            Assert.Equal("dark", root["app"]["theme"].GetValue<string>());
            Assert.Equal(14, root["editor.fontSize"].GetValue<int>());
            Assert.Equal(new[] { "sqlSense", "app", "editor.fontSize" }, root.Select(p => p.Key));
        }

        [Fact]
        public void Saved_values_are_what_the_app_loads()
        {
            using var files = new TempFiles();
            File.WriteAllText(files.Settings, Existing);
            SettingsFile.Save(files.Settings, new[]
            {
                new SettingChange("general", "quickInfo", false),
                new SettingChange("general", "schemaCacheMinutes", 5),
                new SettingChange("suggestions", "tabExpandsWildcard", false),
                new SettingChange("formatting", "keywordCase", "Lower"),
                new SettingChange("formatting", "leadingCommas", true),
                new SettingChange(SettingsFile.AppSection, "maxRows", 500),
            });

            var state = files.Load();
            Assert.Null(state.LoadWarning);
            var settings = SqlSenseSettings.Current;
            Assert.False(settings.QuickInfo);
            Assert.Equal(5, settings.SchemaCacheMinutes);
            Assert.False(settings.TabExpandsWildcard);
            Assert.Equal(KeywordCasing.Lower, settings.Format.KeywordCase);
            Assert.True(settings.Format.LeadingCommas);
            Assert.Equal(40, settings.Format.CollapseCaseShorterThan);
            Assert.Equal(500, state.MaxRows);
            Assert.False(state.ShowObjects);

            // And a later change is picked up by the same state.
            SettingsFile.Save(files.Settings, new[] { new SettingChange("formatting", "keywordCase", "AsIs") });
            state.ReloadSettings();
            Assert.Equal(KeywordCasing.AsIs, SqlSenseSettings.Current.Format.KeywordCase);
            Assert.Equal(500, state.MaxRows);
        }

        [Fact]
        public void Options_go_where_the_file_keeps_them()
        {
            using var files = new TempFiles();
            // No file: it is created, with the engine's options under "sqlSense".
            SettingsFile.Save(files.Settings, new[] { new SettingChange("general", "folding", false), new SettingChange(SettingsFile.AppSection, "maxRows", 9) });
            var root = SettingsFile.Read(files.Settings, out _);
            Assert.False(root["sqlSense"]["general"]["folding"].GetValue<bool>());
            Assert.Equal(9, root["app"]["maxRows"].GetValue<int>());

            // A file with the sections at the top (no "sqlSense"): they stay there, which is where they are read from.
            File.WriteAllText(files.Settings, "{ \"formatting\": { \"indentSize\": 8 } }");
            SettingsFile.Save(files.Settings, new[] { new SettingChange("general", "folding", false) });
            root = SettingsFile.Read(files.Settings, out _);
            Assert.Null(root["sqlSense"]);
            Assert.False(root["general"]["folding"].GetValue<bool>());
            files.Load();
            Assert.False(SqlSenseSettings.Current.Folding);
            Assert.Equal(8, SqlSenseSettings.Current.Format.IndentSize);
        }

        [Fact]
        public void A_file_that_cannot_be_read_is_not_written_over()
        {
            using var files = new TempFiles();
            foreach (var text in new[] { "{ \"sqlSense\": { \"general\": ", "[ ]" })
            {
                File.WriteAllText(files.Settings, text);
                Assert.Throws<InvalidDataException>(() => SettingsFile.Save(files.Settings, new[] { new SettingChange("general", "folding", false) }));
                Assert.Equal(text, File.ReadAllText(files.Settings));
            }
            // An empty file is only that.
            File.WriteAllText(files.Settings, "\n");
            SettingsFile.Save(files.Settings, new[] { new SettingChange("general", "folding", false) });
            Assert.False(SettingsFile.Read(files.Settings, out _)["sqlSense"]["general"]["folding"].GetValue<bool>());
        }
    }

    public class SettingsDialogTests
    {
        [AvaloniaFact]
        public void The_dialog_saves_what_was_changed_and_says_when_comments_go()
        {
            using var files = new TempFiles();
            File.WriteAllText(files.Settings, "{ /* mine */ \"sqlSense\": { \"general\": { \"folding\": false, \"other\": 1 } }, \"app\": { \"maxRows\": 250 } }");
            var state = files.Load();
            var dialog = new SettingsDialog(state);
            dialog.Show();
            Assert.Contains("comments", dialog.StatusText);
            Assert.True(dialog.CanSave);
            // It shows the file's values.
            Assert.False(((CheckBox)dialog.ControlOf("general.folding")).IsChecked);
            Assert.Equal("250", ((TextBox)dialog.ControlOf("app.maxRows")).Text);
            Assert.Equal(0, ((ComboBox)dialog.ControlOf("formatting.keywordCase")).SelectedIndex);

            // A number that isn't one: said, and nothing written.
            var before = File.ReadAllText(files.Settings);
            ((TextBox)dialog.ControlOf("formatting.indentSize")).Text = "wide";
            dialog.Save();
            Assert.Contains("Indent", dialog.StatusText);
            Assert.False(dialog.Saved);
            Assert.Equal(before, File.ReadAllText(files.Settings));

            ((TextBox)dialog.ControlOf("formatting.indentSize")).Text = "2";
            ((CheckBox)dialog.ControlOf("general.quickInfo")).IsChecked = false;
            ((ComboBox)dialog.ControlOf("formatting.keywordCase")).SelectedIndex = 1;
            ((TextBox)dialog.ControlOf("app.maxRows")).Text = "1000";
            dialog.Save();
            Assert.True(dialog.Saved);

            var root = SettingsFile.Read(files.Settings, out _);
            Assert.Equal(1, root["sqlSense"]["general"]["other"].GetValue<int>());
            Assert.False(root["sqlSense"]["general"]["quickInfo"].GetValue<bool>());
            Assert.Equal("Lower", root["sqlSense"]["formatting"]["keywordCase"].GetValue<string>());
            // Untouched options are not written out with their defaults.
            Assert.Equal(new[] { "folding", "other", "quickInfo" }, ((JsonObject)root["sqlSense"]["general"]).Select(p => p.Key));
            Assert.Equal(new[] { "keywordCase", "indentSize" }, ((JsonObject)root["sqlSense"]["formatting"]).Select(p => p.Key).OrderByDescending(k => k));
            // And they are in use.
            Assert.False(SqlSenseSettings.Current.QuickInfo);
            Assert.False(SqlSenseSettings.Current.Folding);
            Assert.Equal(2, SqlSenseSettings.Current.Format.IndentSize);
            Assert.Equal(KeywordCasing.Lower, SqlSenseSettings.Current.Format.KeywordCase);
            Assert.Equal(1000, state.MaxRows);
        }

        [AvaloniaFact]
        public void A_damaged_settings_file_cannot_be_saved_over_from_the_dialog()
        {
            using var files = new TempFiles();
            File.WriteAllText(files.Settings, "{ \"sqlSense\": ");
            var dialog = new SettingsDialog(files.Load());
            dialog.Show();
            Assert.False(dialog.CanSave);
            Assert.Contains("can't be read", dialog.StatusText);
            dialog.Close();
        }

        [AvaloniaFact]
        public void Nothing_changed_writes_nothing()
        {
            using var files = new TempFiles();
            var dialog = new SettingsDialog(files.Load());
            dialog.Show();
            dialog.Save();
            Assert.False(dialog.Saved);
            Assert.False(File.Exists(files.Settings));
        }
    }

    public class WindowStateTests
    {
        private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.Control)
        {
            window.KeyPressQwerty(key, modifiers);
            window.KeyReleaseQwerty(key, modifiers);
            Dispatcher.UIThread.RunJobs();
        }

        [AvaloniaFact]
        public void The_window_comes_back_as_it_was_closed()
        {
            using var files = new TempFiles();
            var script = Path.Combine(files.Root, "my_query.sql");
            File.WriteAllText(script, "SELECT 1");

            var window = new MainWindow(files.Load(), new[] { script });
            window.Show();
            Assert.True(window.ObjectsVisible);
            Assert.Equal(new[] { script }, window.RecentFiles());
            window.ShowObjects(false);
            window.Width = 900;
            window.Height = 600;
            Dispatcher.UIThread.RunJobs();
            window.CloseWithoutAsking();

            var saved = UiState.Load(files.State);
            Assert.False(saved.ObjectsShown);
            Assert.Equal(900, saved.Width);
            Assert.Equal(600, saved.Height);
            Assert.Equal(new[] { script }, saved.RecentFiles);

            var again = new MainWindow(files.Load(), Array.Empty<string>());
            again.Show();
            Assert.False(again.ObjectsVisible);
            Assert.Equal(900, again.Width);
            Assert.Equal(600, again.Height);
            Assert.Equal(new[] { script }, again.RecentFiles());
            // A file that is gone is not offered.
            File.Delete(script);
            Assert.Empty(again.RecentFiles());
            again.ShowObjects(true);
            again.CloseWithoutAsking();
            Assert.True(UiState.Load(files.State).ObjectsShown);
        }

        [AvaloniaFact]
        public void Without_state_the_objects_setting_decides_and_the_self_check_keeps_nothing()
        {
            using var files = new TempFiles();
            File.WriteAllText(files.Settings, "{ \"app\": { \"objects\": false } }");
            var window = new MainWindow(files.Load(), Array.Empty<string>());
            window.Show();
            Assert.False(window.ObjectsVisible);
            window.CloseWithoutAsking();
            Assert.True(File.Exists(files.State));

            // Named files without a state file (as the other tests do): nothing is remembered anywhere.
            var state = AppState.Load(files.Connections, files.Settings);
            Assert.Null(state.StatePath);
            File.Delete(files.State);
            var other = new MainWindow(state, Array.Empty<string>());
            other.Show();
            other.CloseWithoutAsking();
            Assert.False(File.Exists(files.State));
        }

        [AvaloniaFact]
        public void The_last_connection_is_the_one_a_session_starts_on()
        {
            using var files = new TempFiles();
            File.WriteAllText(files.Connections, "{ \"default\": \"dev\", \"connections\": { \"dev\": \"Server=devbox;Integrated Security=true\", \"test\": \"Server=testbox;Integrated Security=true\" } }");
            var state = files.Load();
            Assert.Equal("dev", state.StartConnectionName);
            state.Ui.LastConnection = "TEST";
            Assert.Equal("test", state.StartConnectionName);
            state.Ui.LastConnection = "gone";
            Assert.Equal("dev", state.StartConnectionName);
        }

        [AvaloniaFact]
        public void The_colour_rules_are_edited_in_a_tab_and_apply_when_saved()
        {
            using var files = new TempFiles();
            var state = files.Load();
            var window = new MainWindow(state, Array.Empty<string>());
            window.Show();
            window.OpenColorRules();
            Assert.Equal(state.ColorsPath, window.Active.FilePath);
            Assert.StartsWith("# SqlSense Studio connection colours", File.ReadAllText(state.ColorsPath));
            Assert.Empty(state.Colors.Rules);

            window.Active.Editor.Text += "prod-sql = Red\nprod-sql/Staging = #8E44AD\n";
            Press(window, PhysicalKey.S);
            Assert.False(window.Active.IsModified);
            Assert.Equal(0xFFE81123, state.ColorFor("PROD-SQL", "Sales"));
            Assert.Equal(0xFF8E44AD, state.ColorFor("prod-sql", "staging"));
            // The app's own files are not "recent files".
            Assert.Empty(window.RecentFiles());
            window.CloseWithoutAsking();
        }

        [AvaloniaFact]
        public void The_settings_file_is_edited_in_a_tab_and_applies_when_saved()
        {
            using var files = new TempFiles();
            var state = files.Load();
            var window = new MainWindow(state, Array.Empty<string>());
            window.Show();
            window.OpenSettingsFile();
            Assert.Equal(state.SettingsPath, window.Active.FilePath);
            Assert.Equal("{}", window.Active.Editor.Text.Trim());
            Assert.True(SqlSenseSettings.Current.Folding);

            window.Active.Editor.Text = "{ \"sqlSense\": { \"general\": { \"folding\": false } } }";
            Press(window, PhysicalKey.S);
            Assert.False(SqlSenseSettings.Current.Folding);

            // Saved half-written: the settings in use stay.
            window.Active.Editor.Text = "{ \"sqlSense\": { \"general\": { \"folding\": tr";
            Press(window, PhysicalKey.S);
            Assert.False(SqlSenseSettings.Current.Folding);
            window.CloseWithoutAsking();
        }
    }

    public class ColorMenuTests
    {
        [Fact]
        public void The_entry_in_effect_follows_the_rules()
        {
            var rules = ConnectionColorRules.Parse("prod* = Red\nprod-1/Reports = #123456\nprod-1/tempdb = none\ndev = none\n");
            Assert.Equal("Red", ColorMenu.InEffect(rules, "prod-1", null, false));
            Assert.Equal(ColorMenu.None, ColorMenu.InEffect(rules, "dev", null, false));
            Assert.Equal(ColorMenu.None, ColorMenu.InEffect(rules, "other", null, false));
            Assert.Equal(ColorMenu.Server, ColorMenu.InEffect(rules, "prod-1", "Sales", true));
            Assert.Equal(ColorMenu.Custom, ColorMenu.InEffect(rules, "prod-1", "reports", true));
            Assert.Equal(ColorMenu.None, ColorMenu.InEffect(rules, "prod-1", "tempdb", true));
            Assert.Null(ColorMenu.InEffect(rules, "prod-1", "", true));
            Assert.Null(ColorMenu.InEffect(rules, null, "Sales", false));
            Assert.Equal("#123456", ColorMenu.Hex(0xFF123456));
        }

        [AvaloniaFact]
        public void The_menu_ticks_nothing_without_a_connection()
        {
            using var files = new TempFiles();
            var window = new MainWindow(files.Load(), Array.Empty<string>());
            window.Show();
            window.ColorMenu.Refresh();
            Assert.Null(window.ColorMenu.Ticked(false));
            Assert.Null(window.ColorMenu.Ticked(true));
            window.CloseWithoutAsking();
        }

        [AvaloniaFact]
        public void A_custom_colour_is_checked_while_it_is_typed()
        {
            var dialog = new ColorDialog("prod-1", 0xFF107C10);
            dialog.Show();
            Assert.Equal("#107C10", dialog.Text);
            Assert.True(dialog.CanAccept);

            dialog.Text = "#12";
            Assert.False(dialog.CanAccept);
            Assert.Null(dialog.Shown);
            dialog.Accept();
            Assert.Null(dialog.Result);

            dialog.Text = "#8e44ad";
            Assert.True(dialog.CanAccept);
            Assert.Equal(Avalonia.Media.Color.FromUInt32(0xFF8E44AD), ((Avalonia.Media.ISolidColorBrush)dialog.Shown).Color);
            dialog.Accept();
            Assert.Equal(0xFF8E44ADu, dialog.Result);
        }
    }
}
