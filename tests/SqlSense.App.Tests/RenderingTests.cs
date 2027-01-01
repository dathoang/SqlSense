using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using SqlSense.App.Views;
using Xunit;

namespace SqlSense.App.Tests
{
    public class RenderingTests
    {
        [Fact]
        public void The_rendering_switch_names_a_mode_and_falls_back_to_software()
        {
            Assert.Equal(new[] { X11RenderingMode.Software }, Program.X11Rendering("software"));
            Assert.Equal(new[] { X11RenderingMode.Egl, X11RenderingMode.Software }, Program.X11Rendering(" EGL "));
            Assert.Equal(new[] { X11RenderingMode.Glx, X11RenderingMode.Software }, Program.X11Rendering("glx"));
            Assert.Equal(new[] { X11RenderingMode.Vulkan, X11RenderingMode.Software }, Program.X11Rendering("vulkan"));
        }

        [Fact]
        public void Without_the_switch_the_choice_stays_with_Avalonia()
        {
            Assert.Null(Program.X11Rendering(null));
            Assert.Null(Program.X11Rendering(""));
            Assert.Null(Program.X11Rendering("fast"));
        }

        [Theory]
        [InlineData("4000", 4000)]
        [InlineData("99999999999", 600000)]
        [InlineData("700000", 600000)]
        [InlineData("0", 0)]
        [InlineData("-1", 0)]
        [InlineData("-5", 0)]
        [InlineData(" 5", 0)]
        [InlineData("1e3", 0)]
        [InlineData("", 0)]
        [InlineData(null, 0)]
        public void The_self_check_hold_is_a_positive_capped_number_or_nothing(string text, int expected)
        {
            Assert.Equal(expected, SqlSense.App.Views.SelfCheck.HoldMilliseconds(text));
        }

        [Theory]
        [InlineData("software", "software")]
        [InlineData("GLX", "glx")]
        [InlineData("egl", "egl")]
        [InlineData("vulkan", "vulkan")]
        [InlineData("auto", "auto")]
        [InlineData("opengl", "auto")]
        [InlineData("", "auto")]
        [InlineData(null, "auto")]
        public void The_self_check_reports_the_rendering_asked_for(string text, string expected)
        {
            Assert.Equal(expected, SqlSense.App.Views.SelfCheck.RenderingMode(text));
        }
    }

    public class RenderingSettingTests
    {
        [Theory]
        [InlineData(null, null, "auto")]
        [InlineData("", "", "auto")]
        [InlineData(null, "software", "software")]
        [InlineData("", "egl", "egl")]
        [InlineData("fast", "vulkan", "vulkan")]
        [InlineData("glx", "software", "glx")]
        [InlineData(" Software ", null, "software")]
        [InlineData("software", "fast", "software")]
        // The way out when the file's choice misbehaves.
        [InlineData("auto", "software", "auto")]
        [InlineData("fast", "faster", "auto")]
        public void The_environment_wins_over_the_file_when_it_names_a_value(string environment, string file, string expected)
        {
            Assert.Equal(expected, RenderingSetting.Effective(environment, file));
        }

        [Fact]
        public void Every_value_is_one_the_switch_knows()
        {
            Assert.Equal(RenderingSetting.Auto, RenderingSetting.Values[0]);
            Assert.Null(Program.X11Rendering(RenderingSetting.Auto));
            foreach (var value in RenderingSetting.Values.Skip(1)) Assert.NotNull(Program.X11Rendering(value));
        }

        [Theory]
        [InlineData("{ \"app\": { \"rendering\": \"software\" } }", "software")]
        [InlineData("{ \"app\": { \"rendering\": \" GLX \", \"maxRows\": 5 }, \"sqlSense\": { } }", "glx")]
        [InlineData("\uFEFF{ // mine\n \"app\": { \"rendering\": \"egl\", }, }", "egl")]
        [InlineData("{ \"app\": { \"rendering\": \"vulkan\" } }", "vulkan")]
        [InlineData("{ \"app\": { \"rendering\": \"auto\" } }", "auto")]
        [InlineData("{ \"app\": { \"rendering\": \"fast\" } }", "auto")]
        [InlineData("{ \"app\": { \"rendering\": 1 } }", "auto")]
        [InlineData("{ \"app\": { \"rendering\": true } }", "auto")]
        [InlineData("{ \"app\": { \"rendering\": null } }", "auto")]
        [InlineData("{ \"app\": { \"rendering\": [ \"software\" ] } }", "auto")]
        [InlineData("{ \"app\": { \"rendering\": { \"mode\": \"software\" } } }", "auto")]
        [InlineData("{ \"app\": \"software\" }", "auto")]
        [InlineData("{ \"app\": [ ] }", "auto")]
        [InlineData("{ \"app\": { } }", "auto")]
        [InlineData("{ \"rendering\": \"software\" }", "auto")]
        [InlineData("{ \"sqlSense\": { \"app\": { \"rendering\": \"software\" } } }", "auto")]
        [InlineData("{ }", "auto")]
        [InlineData("", "auto")]
        [InlineData("\n", "auto")]
        [InlineData("[ ]", "auto")]
        [InlineData("\"software\"", "auto")]
        [InlineData("{ \"app\": { \"rendering\": \"software\" ", "auto")]
        [InlineData("software", "auto")]
        // A name written twice: refused as a whole, as everywhere else.
        [InlineData("{ \"app\": { \"rendering\": \"software\", \"rendering\": \"software\" } }", "auto")]
        [InlineData("{ \"app\": { \"rendering\": \"software\" }, \"app\": { } }", "auto")]
        public void The_early_read_takes_a_known_value_and_nothing_else(string text, string expected)
        {
            using var files = new TempFiles();
            File.WriteAllText(files.Settings, text);
            Assert.Equal(expected, RenderingSetting.InFile(files.Settings));
        }

        [Fact]
        public void The_early_read_never_throws()
        {
            using var files = new TempFiles();
            // No file; a folder where the file should be; no path at all; a path that can't be one.
            Assert.Equal("auto", RenderingSetting.InFile(files.Settings));
            Assert.Equal("auto", RenderingSetting.InFile(Path.GetDirectoryName(files.Settings)));
            Assert.Equal("auto", RenderingSetting.InFile((string)null));
            Assert.Equal("auto", RenderingSetting.InFile(""));
            Assert.Equal("auto", RenderingSetting.InFile("a\0b"));
            File.WriteAllBytes(files.Settings, new byte[] { 0xFF, 0xFE, 0x00, 0x7B });
            Assert.Equal("auto", RenderingSetting.InFile(files.Settings));
        }

        [Fact]
        public void A_settings_path_that_cannot_be_worked_out_is_no_setting()
        {
            // SQLSENSE_CONNECTIONS=/ has no folder to put settings.json in: Path.Combine(null, …) throws.
            Assert.Throws<ArgumentNullException>(() => Path.Combine(Path.GetDirectoryName("/"), "settings.json"));
            Assert.Equal("auto", RenderingSetting.InFile(() => Path.Combine(Path.GetDirectoryName("/"), "settings.json")));
            Assert.Equal("auto", RenderingSetting.InFile(() => throw new InvalidOperationException()));
            Assert.Equal("auto", RenderingSetting.InFile((Func<string>)null));
            Assert.Equal(new[] { X11RenderingMode.Software }, Program.Rendering(true, "software", () => throw new ArgumentNullException()));
            Assert.Null(Program.Rendering(true, null, () => throw new ArgumentNullException()));
        }

        [Fact]
        public void Start_up_takes_the_environment_first_then_the_file_and_only_where_it_applies()
        {
            using var files = new TempFiles();
            Func<string> path = () => files.Settings;
            var egl = new[] { X11RenderingMode.Egl, X11RenderingMode.Software };
            var software = new[] { X11RenderingMode.Software };

            // No file yet.
            Assert.Null(Program.Rendering(true, null, path));
            Assert.Equal(egl, Program.Rendering(true, "egl", path));

            File.WriteAllText(files.Settings, "{ \"app\": { \"rendering\": \"software\" } }");
            Assert.Equal(software, Program.Rendering(true, null, path));
            Assert.Equal(software, Program.Rendering(true, "fast", path));
            // Swapped, this would be software.
            Assert.Equal(egl, Program.Rendering(true, "egl", path));
            Assert.Null(Program.Rendering(true, "auto", path));

            File.WriteAllText(files.Settings, "{ \"app\": { \"rendering\": \"egl\" } }");
            Assert.Equal(software, Program.Rendering(true, "software", path));
            Assert.Equal(egl, Program.Rendering(true, "", path));

            // Off Linux nothing is chosen, and the file isn't even looked for.
            Assert.Null(Program.Rendering(false, "software", path));
            Assert.Null(Program.Rendering(false, null, () => throw new InvalidOperationException("asked")));
        }

        [Fact]
        public void Removing_a_value_keeps_the_rest_and_makes_nothing()
        {
            using var files = new TempFiles();
            File.WriteAllText(files.Settings, "{ \"app\": { \"rendering\": \"software\", \"maxRows\": 5 }, \"mine\": 1 }");
            SettingsFile.Save(files.Settings, new[] { SettingChange.Remove(SettingsFile.AppSection, "rendering"), SettingChange.Remove("general", "folding") });
            var root = SettingsFile.Read(files.Settings, out _);
            Assert.Equal(new[] { "app", "mine" }, root.Select(p => p.Key));
            Assert.Equal(new[] { "maxRows" }, ((JsonObject)root["app"]).Select(p => p.Key));

            File.WriteAllText(files.Settings, "{ }");
            SettingsFile.Save(files.Settings, new[] { SettingChange.Remove(SettingsFile.AppSection, "rendering") });
            Assert.Empty(SettingsFile.Read(files.Settings, out _));
        }
    }

    public class RenderingDialogTests
    {
        private static ComboBox Box(SettingsDialog dialog) => (ComboBox)dialog.ControlOf(SettingsDialog.RenderingKey);

        [AvaloniaFact]
        public void The_dialog_writes_the_rendering_choice_and_takes_it_out_for_automatic()
        {
            using var files = new TempFiles();
            File.WriteAllText(files.Settings, "{ \"sqlSense\": { \"general\": { \"folding\": false } }, \"app\": { \"maxRows\": 250, \"objects\": false }, \"mine\": [ 1 ] }");
            var state = files.Load();

            var dialog = new SettingsDialog(state, rendering: true, renderingEnvironment: null);
            dialog.Show();
            Assert.Equal(RenderingSetting.Values.Length, Box(dialog).ItemCount);
            Assert.Equal(0, Box(dialog).SelectedIndex);
            Assert.Contains("next time the app starts", dialog.RenderingNoteText);
            // The way back, for a choice that keeps the app from starting; two lines, no more.
            Assert.Contains("SQLSENSE_RENDERING=auto", dialog.RenderingNoteText);
            Assert.Contains("\"rendering\" out of settings.json", dialog.RenderingNoteText);
            Assert.Equal(2, dialog.RenderingNoteText.Split('\n').Length);
            Assert.DoesNotContain("wins", dialog.RenderingNoteText);
            Assert.DoesNotContain("MB", dialog.RenderingNoteText);
            Box(dialog).SelectedIndex = 1;
            dialog.Save();
            Assert.True(dialog.Saved);
            Assert.Contains("Restart", dialog.SavedMessage);

            var root = SettingsFile.Read(files.Settings, out _);
            Assert.Equal("software", root["app"]["rendering"].GetValue<string>());
            Assert.Equal(250, root["app"]["maxRows"].GetValue<int>());
            Assert.False(root["app"]["objects"].GetValue<bool>());
            Assert.False(root["sqlSense"]["general"]["folding"].GetValue<bool>());
            Assert.Equal(1, root["mine"][0].GetValue<int>());
            Assert.Equal("software", RenderingSetting.InFile(files.Settings));
            Assert.Equal(250, state.MaxRows);

            // It shows the file's value; leaving it alone writes nothing and asks for no restart.
            dialog = new SettingsDialog(state, rendering: true, renderingEnvironment: null);
            dialog.Show();
            Assert.Equal(1, Box(dialog).SelectedIndex);
            ((TextBox)dialog.ControlOf("app.maxRows")).Text = "300";
            dialog.Save();
            Assert.Equal("Settings saved.", dialog.SavedMessage);
            Assert.Equal("software", RenderingSetting.InFile(files.Settings));

            // Automatic is the file without the value.
            dialog = new SettingsDialog(state, rendering: true, renderingEnvironment: null);
            dialog.Show();
            Box(dialog).SelectedIndex = 0;
            dialog.Save();
            Assert.Contains("Restart", dialog.SavedMessage);
            root = SettingsFile.Read(files.Settings, out _);
            Assert.Equal(new[] { "maxRows", "objects" }, ((JsonObject)root["app"]).Select(p => p.Key));
            Assert.Equal(300, root["app"]["maxRows"].GetValue<int>());
            Assert.Equal(1, root["mine"][0].GetValue<int>());
        }

        [AvaloniaFact]
        public void Each_back_end_is_written_by_its_name()
        {
            using var files = new TempFiles();
            var state = files.Load();
            for (var i = 1; i < RenderingSetting.Values.Length; i++)
            {
                var dialog = new SettingsDialog(state, rendering: true, renderingEnvironment: null);
                dialog.Show();
                Box(dialog).SelectedIndex = i;
                dialog.Save();
                Assert.Equal(RenderingSetting.Values[i], SettingsFile.Read(files.Settings, out _)["app"]["rendering"].GetValue<string>());
                Assert.NotNull(Program.X11Rendering(RenderingSetting.InFile(files.Settings)));
            }
        }

        [AvaloniaFact]
        public void A_value_the_app_does_not_know_shows_as_automatic_and_is_left_alone()
        {
            using var files = new TempFiles();
            const string text = "{ \"app\": { \"rendering\": \"fast\" } }";
            File.WriteAllText(files.Settings, text);
            var dialog = new SettingsDialog(files.Load(), rendering: true, renderingEnvironment: null);
            dialog.Show();
            Assert.Equal(0, Box(dialog).SelectedIndex);
            dialog.Save();
            Assert.False(dialog.Saved);
            Assert.Equal(text, File.ReadAllText(files.Settings));
        }

        [AvaloniaFact]
        public void The_dialog_says_when_the_environment_decides()
        {
            using var files = new TempFiles();
            var dialog = new SettingsDialog(files.Load(), rendering: true, renderingEnvironment: " GLX ");
            dialog.Show();
            Assert.Contains("SQLSENSE_RENDERING=glx is set", dialog.RenderingNoteText);
            Assert.Contains("\"auto\" there", dialog.RenderingNoteText);
            Assert.Equal(2, dialog.RenderingNoteText.Split('\n').Length);
            // The file's value is what is shown and changed, not the environment's.
            Assert.Equal(0, Box(dialog).SelectedIndex);
            Box(dialog).SelectedIndex = 1;
            dialog.Save();
            Assert.Contains("SQLSENSE_RENDERING", dialog.SavedMessage);
            Assert.DoesNotContain("Restart", dialog.SavedMessage);
            Assert.Equal("software", RenderingSetting.InFile(files.Settings));

            // A value it doesn't know decides nothing, so nothing is said about it.
            dialog = new SettingsDialog(files.Load(), rendering: true, renderingEnvironment: "fast");
            Assert.DoesNotContain("is set", dialog.RenderingNoteText);
        }

        [AvaloniaFact]
        public void Where_rendering_is_not_a_choice_the_row_is_not_there()
        {
            using var files = new TempFiles();
            File.WriteAllText(files.Settings, "{ \"app\": { \"rendering\": \"software\" } }");
            var state = files.Load();
            var dialog = new SettingsDialog(state, rendering: false, renderingEnvironment: "software");
            dialog.Show();
            Assert.False(dialog.Has(SettingsDialog.RenderingKey));
            Assert.Null(dialog.RenderingNoteText);
            // And the value in the file stays when something else is saved.
            ((TextBox)dialog.ControlOf("app.maxRows")).Text = "7";
            dialog.Save();
            Assert.Equal("Settings saved.", dialog.SavedMessage);
            Assert.Equal("software", SettingsFile.Read(files.Settings, out _)["app"]["rendering"].GetValue<string>());

            Assert.Equal(OperatingSystem.IsLinux(), new SettingsDialog(state).Has(SettingsDialog.RenderingKey));
        }
    }
}
