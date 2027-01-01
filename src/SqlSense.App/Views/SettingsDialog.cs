using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SqlSense.Core.Formatting;
using SqlSense.Settings;

namespace SqlSense.App.Views
{
    /// <summary>
    /// The options people change, over settings.json. Save writes only what was changed here and keeps the rest of the
    /// file; everything this dialog doesn't show is edited in the file itself (Open settings.json).
    /// </summary>
    internal sealed class SettingsDialog : Window
    {
        /// <summary>One option: where it lives in the file, and how to tell whether the dialog changed it.</summary>
        private sealed class Option
        {
            public string Label;

            /// <summary>The change to write, null when the value is as it was; throws FormatException with what is wrong.</summary>
            public Func<SettingChange> Changed;
        }

        private static readonly string[] CaseValues = { nameof(KeywordCasing.Upper), nameof(KeywordCasing.Lower), nameof(KeywordCasing.AsIs) };
        private static readonly string[] CaseLabels = { "UPPER", "lower", "As written" };

        /// <summary>One for each of <see cref="RenderingSetting.Values"/>, in that order.</summary>
        private static readonly string[] RenderingLabels =
        {
            "Automatic (graphics card)", "Software (less memory)",
            "OpenGL, GLX (troubleshooting)", "OpenGL, EGL (troubleshooting)", "Vulkan (troubleshooting)",
        };

        internal const string RenderingKey = SettingsFile.AppSection + "." + RenderingSetting.Name;

        private readonly AppState _state;
        private readonly string _renderingEnvironment;
        private readonly List<Option> _options = new List<Option>();
        private readonly Dictionary<string, Control> _controls = new Dictionary<string, Control>(StringComparer.Ordinal);
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Ui.Small, Opacity = Ui.Muted };
        private readonly Button _save = Ui.DialogButton("Save", primary: true);

        /// <summary>Settings were written and read back: open editors should follow.</summary>
        public bool Saved { get; private set; }

        /// <summary>The user asked for the file itself.</summary>
        public bool OpenFileRequested { get; private set; }

        /// <summary>What to say once saved: also that a changed rendering choice waits for the next start.</summary>
        public string SavedMessage { get; private set; } = "Settings saved.";

        public SettingsDialog(AppState state)
            : this(state, RenderingSetting.Applies, Environment.GetEnvironmentVariable(RenderingSetting.EnvironmentVariable))
        {
        }

        /// <param name="rendering">Whether the rendering choice is offered: it only does something on Linux.</param>
        /// <param name="renderingEnvironment">SQLSENSE_RENDERING as the app was started with it.</param>
        internal SettingsDialog(AppState state, bool rendering, string renderingEnvironment)
        {
            _state = state;
            _renderingEnvironment = RenderingSetting.Known(renderingEnvironment);
            Title = "Settings";
            SizeToContent = SizeToContent.WidthAndHeight;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Ui.Dialog(this);

            // The file as it is now, not as it was when the app started, and only to show it: nothing is in effect
            // until Save. A file that can't be read is left alone.
            string problem = null;
            var hasComments = false;
            var settings = SqlSenseSettings.Current;
            var maxRows = state.MaxRows;
            var renderingNow = RenderingSetting.Auto;
            try
            {
                var file = SettingsFile.Read(state.SettingsPath, out hasComments);
                settings = SqlSenseSettings.FromJson(SettingsFile.EngineSection(file, false));
                maxRows = AppState.MaxRowsIn(file[SettingsFile.AppSection] as System.Text.Json.Nodes.JsonObject);
                renderingNow = RenderingSetting.In(file[SettingsFile.AppSection] as System.Text.Json.Nodes.JsonObject);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            {
                problem = ex.Message;
            }
            var format = settings.Format;

            var left = Column();
            left.Children.Add(Caption("Editor"));
            left.Children.Add(Check("general", "enabled", "Suggestions and editor help", settings.Enabled));
            left.Children.Add(Check("general", "folding", "Folding", settings.Folding));
            left.Children.Add(Check("general", "foldStatements", "Fold multi-line statements", settings.FoldStatements));
            left.Children.Add(Check("general", "quickInfo", "Quick info under the pointer", settings.QuickInfo));
            left.Children.Add(Check("general", "highlightInsertPairs", "Highlight the matching INSERT column and value", settings.HighlightInsertPairs));
            left.Children.Add(Caption("Suggestions"));
            left.Children.Add(Check("suggestions", "tabExpandsWildcard", "Tab expands SELECT * into columns", settings.TabExpandsWildcard));
            left.Children.Add(Check("suggestions", "includeSystemObjects", "Include system objects", settings.IncludeSystemObjects));
            left.Children.Add(Check("general", "refreshAfterDdl", "Refresh after a script changes objects", settings.RefreshAfterDdl));
            left.Children.Add(Number("general", "schemaCacheMinutes", "Keep metadata for (minutes)", settings.SchemaCacheMinutes, 1, 100_000));
            left.Children.Add(Caption("Results"));
            left.Children.Add(Number(SettingsFile.AppSection, "maxRows", "Rows kept per result", maxRows, 1, int.MaxValue));
            var right = Column();
            right.Children.Add(Caption("Formatting"));
            right.Children.Add(Choice("formatting", "keywordCase", "Keywords", format.KeywordCase.ToString()));
            right.Children.Add(Choice("formatting", "functionCase", "Functions", format.FunctionCase.ToString()));
            right.Children.Add(Choice("formatting", "dataTypeCase", "Data types", format.DataTypeCase.ToString()));
            right.Children.Add(Number("formatting", "indentSize", "Indent (spaces)", format.IndentSize, 1, 16));
            right.Children.Add(Check("formatting", "leadingCommas", "Commas at the start of the line", format.LeadingCommas));
            right.Children.Add(Check("formatting", "oneItemPerLine", "One list item per line", format.OneItemPerLine));
            right.Children.Add(Check("formatting", "breakOnAndOr", "AND / OR start a new line", format.BreakOnAndOr));
            right.Children.Add(Check("formatting", "indentJoins", "Indent JOIN under FROM", format.IndentJoins));
            right.Children.Add(Check("formatting", "alignAliases", "Line up column aliases", format.AlignAliases));

            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto") };
            right.Margin = new Thickness(Ui.Space4 * 2, 0, 0, 0);
            Grid.SetColumn(right, 1);
            columns.Children.Add(left);
            columns.Children.Add(right);

            var open = Ui.DialogButton("Open settings.json");
            ToolTip.SetTip(open, "Everything else is set in the file: " + state.SettingsPath);
            var cancel = Ui.DialogButton("Cancel");
            cancel.IsCancel = true;
            _save.IsDefault = true;
            _save.Click += (s, e) => Save();
            cancel.Click += (s, e) => Close();
            open.Click += (s, e) =>
            {
                OpenFileRequested = true;
                Close();
            };
            var buttons = new DockPanel { LastChildFill = false };
            DockPanel.SetDock(open, Dock.Left);
            DockPanel.SetDock(cancel, Dock.Right);
            DockPanel.SetDock(_save, Dock.Right);
            cancel.Margin = new Thickness(Ui.Space2, 0, 0, 0);
            buttons.Children.Add(open);
            buttons.Children.Add(cancel);
            buttons.Children.Add(_save);

            if (problem != null)
            {
                // Saving would have to throw the unreadable file away.
                _status.Text = "The settings file can't be read, so it can't be changed here. Open it to fix it: " + problem;
                _save.IsEnabled = false;
            }
            else if (hasComments)
            {
                _status.Text = "settings.json has comments. Saving here keeps every setting but not the comments; to keep them, change the file itself (Open settings.json).";
            }
            _status.IsVisible = !string.IsNullOrEmpty(_status.Text);
            _status.MaxWidth = 620;
            _status.HorizontalAlignment = HorizontalAlignment.Left;

            var root = new StackPanel { Margin = new Thickness(Ui.Space4), Spacing = Ui.Space4 };
            root.Children.Add(columns);
            if (rendering)
            {
                // Under both columns: its note needs the width.
                var display = new StackPanel { Spacing = Ui.Space1 };
                display.Children.Add(Caption("Display"));
                var choice = Rendering(renderingNow);
                choice.HorizontalAlignment = HorizontalAlignment.Left;
                display.Children.Add(choice);
                display.Children.Add(RenderingNote());
                root.Children.Add(display);
            }
            root.Children.Add(_status);
            root.Children.Add(buttons);
            Content = root;
        }

        internal string StatusText => _status.Text;
        internal bool CanSave => _save.IsEnabled;

        // ------------------------------------------------------------------ rows

        private static StackPanel Column() => new StackPanel { Spacing = Ui.Space1, MinWidth = 280 };

        private static TextBlock Caption(string text) =>
            new TextBlock { Text = text, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, Ui.Space2, 0, Ui.Space1) };

        private Control Check(string section, string name, string label, bool current)
        {
            var box = new CheckBox { Content = label, IsChecked = current, FontSize = Ui.Text, MinHeight = Ui.ControlHeight, Padding = new Thickness(Ui.Space2, 0, 0, 0) };
            Add(section, name, label, box, () => (box.IsChecked == true) == current ? null : new SettingChange(section, name, box.IsChecked == true));
            return box;
        }

        private Control Number(string section, string name, string label, int current, int min, int max)
        {
            var box = Ui.Field(new TextBox { Text = current.ToString(CultureInfo.InvariantCulture), Width = 96, HorizontalContentAlignment = HorizontalAlignment.Right });
            Add(section, name, label, box, () =>
            {
                var text = (box.Text ?? "").Trim();
                if (text == current.ToString(CultureInfo.InvariantCulture)) return null;
                if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
                    throw new FormatException(max == int.MaxValue ? $"{label}: a whole number from {min} up." : $"{label}: a whole number from {min} to {max}.");
                return value == current ? null : new SettingChange(section, name, value);
            });
            return Row(label, box);
        }

        private Control Choice(string section, string name, string label, string current)
        {
            var box = Ui.Field(new ComboBox { Width = 136 });
            foreach (var text in CaseLabels) box.Items.Add(text);
            var index = Array.FindIndex(CaseValues, v => string.Equals(v, current, StringComparison.OrdinalIgnoreCase));
            box.SelectedIndex = index;
            Add(section, name, label, box, () => box.SelectedIndex < 0 || box.SelectedIndex == index ? null : new SettingChange(section, name, CaseValues[box.SelectedIndex]));
            return Row(label, box);
        }

        private Control Rendering(string current)
        {
            var box = Ui.Field(new ComboBox { Width = 236 });
            foreach (var text in RenderingLabels) box.Items.Add(text);
            var index = Array.IndexOf(RenderingSetting.Values, current);
            box.SelectedIndex = index;
            Add(SettingsFile.AppSection, RenderingSetting.Name, "Rendering", box, () =>
            {
                if (box.SelectedIndex < 0 || box.SelectedIndex == index) return null;
                var value = RenderingSetting.Values[box.SelectedIndex];
                // The default is not written: a file without the value means the same, and stays as short as it was.
                return value == RenderingSetting.Auto
                    ? SettingChange.Remove(SettingsFile.AppSection, RenderingSetting.Name)
                    : new SettingChange(SettingsFile.AppSection, RenderingSetting.Name, value);
            });
            return Row("Rendering", box);
        }

        private TextBlock RenderingNote()
        {
            // The way back is always said: a back-end that fails at start-up leaves this dialog out of reach.
            var text = "Takes effect the next time the app starts. Software uses less memory and draws on the processor.\n" +
                (_renderingEnvironment != null
                    ? $"{RenderingSetting.EnvironmentVariable}={_renderingEnvironment} is set in the environment and wins over this choice (\"auto\" there undoes any choice)."
                    : $"If the app then fails to start: run it with {RenderingSetting.EnvironmentVariable}=auto, or take \"rendering\" out of settings.json.");
            RenderingNoteText = text;
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = Ui.Small, Opacity = Ui.Muted, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
        }

        /// <summary>The note under the rendering choice; null when the choice isn't offered.</summary>
        internal string RenderingNoteText { get; private set; }

        private static Control Row(string label, Control field)
        {
            var row = new DockPanel { MinHeight = Ui.ControlHeight + Ui.Space1 };
            DockPanel.SetDock(field, Dock.Right);
            field.Margin = new Thickness(Ui.Space4, 0, 0, 0);
            field.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(field);
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        private void Add(string section, string name, string label, Control control, Func<SettingChange> changed)
        {
            _controls[section + "." + name] = control;
            _options.Add(new Option { Label = label, Changed = changed });
        }

        /// <summary>The control of an option by its name in the file ("formatting.keywordCase"), for the tests.</summary>
        internal Control ControlOf(string key) => _controls[key];

        /// <summary>Whether the option is offered here.</summary>
        internal bool Has(string key) => _controls.ContainsKey(key);

        // ------------------------------------------------------------------ save

        internal void Save()
        {
            var changes = new List<SettingChange>();
            try
            {
                changes.AddRange(_options.Select(o => o.Changed()).Where(c => c != null));
            }
            catch (FormatException ex)
            {
                Say(ex.Message);
                return;
            }
            if (changes.Count == 0)
            {
                Close();
                return;
            }
            try
            {
                SettingsFile.Save(_state.SettingsPath, changes);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            {
                Say("Not saved: " + ex.Message);
                return;
            }
            _state.ReloadSettings();
            if (changes.Any(c => c.Section == SettingsFile.AppSection && c.Name == RenderingSetting.Name))
                SavedMessage = _renderingEnvironment != null
                    ? $"Settings saved. Rendering stays \"{_renderingEnvironment}\" while {RenderingSetting.EnvironmentVariable} is set."
                    : "Settings saved. Restart to apply the rendering choice.";
            Saved = true;
            Close();
        }

        private void Say(string text)
        {
            _status.Text = text;
            _status.IsVisible = true;
        }
    }
}
