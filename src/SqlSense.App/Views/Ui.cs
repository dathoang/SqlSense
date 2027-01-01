using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;

namespace SqlSense.App.Views
{
    /// <summary>
    /// The look every view shares: fonts, sizes, the spacing scale, the few surface colours (each with a light and a
    /// dark value, since the app follows the system theme) and the controls built the same way everywhere. Plain code,
    /// no bindings and no resource lookups by type: the app is compiled natively.
    /// </summary>
    internal static class Ui
    {
        // ------------------------------------------------------------------ type

        /// <summary>What SQL and data are shown in: the editor, result cells, messages, suggested names.</summary>
        public static readonly FontFamily Mono = new FontFamily("Cascadia Code,JetBrains Mono,DejaVu Sans Mono,Consolas,Menlo,monospace");

        /// <summary>The editor, result cells and messages.</summary>
        public const double MonoSize = 13;

        /// <summary>Code in a secondary place (the quick info under the pointer).</summary>
        public const double MonoSmall = 12;

        /// <summary>Buttons, tab titles, lists, dialogs.</summary>
        public const double Text = 13;

        /// <summary>The status bar, column headers, secondary lines.</summary>
        public const double Small = 12;

        /// <summary>The kind of a thing next to its name ("table", "keyword").</summary>
        public const double Caption = 11;

        /// <summary>Secondary text.</summary>
        public const double Muted = 0.7;

        /// <summary>Captions, and NULL in a cell.</summary>
        public const double Faint = 0.5;

        // ------------------------------------------------------------------ space

        /// <summary>The spacing scale: 4 inside a group, 8 between controls and as the edge of a panel, 12 and 16 for dialogs.</summary>
        public const double Space1 = 4, Space2 = 8, Space3 = 12, Space4 = 16;

        /// <summary>Buttons, combo boxes and text boxes in a row are this tall.</summary>
        public const double ControlHeight = 28;

        /// <summary>A row of a list or a grid, and a tab header.</summary>
        public const double RowHeight = 24, TabHeight = 30;

        public static readonly CornerRadius Radius = new CornerRadius(4);

        // ------------------------------------------------------------------ colour

        /// <summary>A colour with its value in each theme.</summary>
        internal sealed class Tone
        {
            public Tone(string light, string dark)
            {
                Light = new ImmutableSolidColorBrush(Color.Parse(light));
                Dark = new ImmutableSolidColorBrush(Color.Parse(dark));
            }

            public IBrush Light { get; }
            public IBrush Dark { get; }
        }

        /// <summary>Where the work is: the editor, the result grid, the messages.</summary>
        public static readonly Tone Surface = new Tone("#FFFFFF", "#1E1E1E");

        /// <summary>Around it: the toolbar, the tab strips, the object list, the status bar, dialogs.</summary>
        public static readonly Tone Chrome = new Tone("#F3F3F5", "#252526");

        /// <summary>A hairline between two areas, and the outline of a swatch.</summary>
        public static readonly Tone Line = new Tone("#D0D0D7", "#3F3F46");

        /// <summary>The bar that is dragged to resize two areas.</summary>
        public static readonly Tone Divider = new Tone("#E2E2E8", "#303033");

        /// <summary>Sets a brush property to a tone, now and whenever the theme changes.</summary>
        public static T Paint<T>(T control, StyledProperty<IBrush> property, Tone tone) where T : Control
        {
            void Apply() => control.SetValue(property, control.ActualThemeVariant == ThemeVariant.Dark ? tone.Dark : tone.Light);
            Apply();
            control.ActualThemeVariantChanged += (s, e) => Apply();
            return control;
        }

        /// <summary>Gives one of the theme's own brushes (looked up by the control's template) a tone under this control.</summary>
        public static void Override(Control control, string key, Tone tone)
        {
            Themed(control, ThemeVariant.Light)[key] = tone.Light;
            Themed(control, ThemeVariant.Dark)[key] = tone.Dark;
        }

        private static ResourceDictionary Themed(Control control, ThemeVariant theme)
        {
            if (control.Resources.ThemeDictionaries.TryGetValue(theme, out var found) && found is ResourceDictionary existing) return existing;
            var created = new ResourceDictionary();
            control.Resources.ThemeDictionaries[theme] = created;
            return created;
        }

        // ------------------------------------------------------------------ controls

        /// <summary>A list on the chrome: no plate of its own, rows of the standard height, text starting at 12.</summary>
        public static ListBox List(ListBox list)
        {
            list.Background = Brushes.Transparent;
            var rows = new Style(x => x.OfType<ListBoxItem>());
            rows.Setters.Add(new Setter(TemplatedControl.PaddingProperty, new Thickness(Space3, 0)));
            rows.Setters.Add(new Setter(Layoutable.MinHeightProperty, RowHeight));
            rows.Setters.Add(new Setter(ContentControl.VerticalContentAlignmentProperty, VerticalAlignment.Center));
            list.Styles.Add(rows);
            return list;
        }

        /// <summary>A button of the standard height. <paramref name="quiet"/>: no plate until the pointer is on it.</summary>
        public static Button Button(string text, string tip = null, Action action = null, string glyph = null, bool quiet = false)
        {
            var button = new Button { Content = Label(text, glyph) };
            Size(button);
            if (quiet) Quiet(button);
            if (tip != null) ToolTip.SetTip(button, tip);
            if (action != null) button.Click += (s, e) => action();
            return button;
        }

        /// <summary>A button of a dialog: standard height, and wide enough that short labels make equal buttons.</summary>
        public static Button DialogButton(string text, bool primary = false)
        {
            var button = Button(text);
            button.MinWidth = 76;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            if (primary) button.Classes.Add("accent");
            return button;
        }

        /// <summary>A button that stays down while what it shows is shown.</summary>
        public static ToggleButton Toggle(string text, string tip)
        {
            var button = new ToggleButton { Content = Label(text, null) };
            Size(button);
            // The theme fills a checked toggle with the accent colour, which here belongs to Run alone: a checked
            // one gets a quiet plate instead.
            button.Resources["ToggleButtonBackground"] = Brushes.Transparent;
            button.Resources["ToggleButtonBorderBrush"] = Brushes.Transparent;
            button.Resources["ToggleButtonBorderBrushChecked"] = Brushes.Transparent;
            button.Resources["ToggleButtonBorderBrushCheckedPointerOver"] = Brushes.Transparent;
            button.Resources["ToggleButtonBorderBrushCheckedPressed"] = Brushes.Transparent;
            button.Resources.ThemeDictionaries[ThemeVariant.Light] = Checked("#1F000000", "#2E000000", "#E6000000");
            button.Resources.ThemeDictionaries[ThemeVariant.Dark] = Checked("#29FFFFFF", "#3DFFFFFF", "#FFFFFFFF");
            ToolTip.SetTip(button, tip);
            return button;
        }

        private static ResourceDictionary Checked(string plate, string hover, string text)
        {
            var on = new ImmutableSolidColorBrush(Color.Parse(plate));
            var over = new ImmutableSolidColorBrush(Color.Parse(hover));
            var ink = new ImmutableSolidColorBrush(Color.Parse(text));
            return new ResourceDictionary
            {
                ["ToggleButtonBackgroundChecked"] = on,
                ["ToggleButtonBackgroundCheckedPointerOver"] = over,
                ["ToggleButtonBackgroundCheckedPressed"] = over,
                ["ToggleButtonForegroundChecked"] = ink,
                ["ToggleButtonForegroundCheckedPointerOver"] = ink,
                ["ToggleButtonForegroundCheckedPressed"] = ink,
            };
        }

        /// <summary>No plate and no outline until the pointer is on the button (the theme's hover and pressed looks stay).</summary>
        public static void Quiet(Button button)
        {
            button.Resources["ButtonBackground"] = Brushes.Transparent;
            button.Resources["ButtonBorderBrush"] = Brushes.Transparent;
            button.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
            button.Resources["ButtonBorderBrushDisabled"] = Brushes.Transparent;
        }

        private static void Size(Button button)
        {
            button.Height = ControlHeight;
            button.Padding = new Thickness(10, 0);
            button.FontSize = Text;
            button.CornerRadius = Radius;
            button.VerticalContentAlignment = VerticalAlignment.Center;
        }

        /// <summary>A combo box or a text box of the standard height.</summary>
        public static T Field<T>(T control) where T : TemplatedControl
        {
            control.Height = ControlHeight;
            control.MinHeight = ControlHeight;
            control.FontSize = Text;
            control.CornerRadius = Radius;
            if (control is TextBox text) text.VerticalContentAlignment = VerticalAlignment.Center;
            else if (control is ComboBox combo) combo.VerticalContentAlignment = VerticalAlignment.Center;
            return control;
        }

        /// <summary>A label, with a small glyph before it when there is one ("▶ Run").</summary>
        public static object Label(string text, string glyph)
        {
            if (glyph == null) return text;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            panel.Children.Add(new TextBlock { Text = glyph, FontSize = Caption - 1, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return panel;
        }

        /// <summary>The line between two groups of a toolbar.</summary>
        public static Control Separator()
        {
            var line = new Border { Width = 1, Height = 16, Margin = new Thickness(Space1, 0), VerticalAlignment = VerticalAlignment.Center };
            return Paint(line, Border.BackgroundProperty, Line);
        }

        /// <summary>A tab of the query or result tabs: the same height and text size in both.</summary>
        public static TabItem Tab(object header, object content) => new TabItem
        {
            Header = header,
            Content = content,
            FontSize = Text,
            MinHeight = TabHeight,
            Padding = new Thickness(Space3, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
        };

        /// <summary>The bar dragged to resize: between columns when <paramref name="columns"/>, else between rows.</summary>
        public static GridSplitter Splitter(bool columns)
        {
            var splitter = new GridSplitter { ResizeDirection = columns ? GridResizeDirection.Columns : GridResizeDirection.Rows };
            if (columns) splitter.Width = Space1;
            else splitter.Height = Space1;
            return Paint(splitter, TemplatedControl.BackgroundProperty, Divider);
        }

        // ------------------------------------------------------------------ keys

        /// <summary>The platform's gestures for Copy (Ctrl+C; Cmd+C on macOS).</summary>
        public static IReadOnlyList<KeyGesture> CopyGestures() =>
            Gestures(Application.Current?.PlatformSettings?.HotkeyConfiguration.Copy, Key.C);

        /// <summary>The platform's gestures for Select All (Ctrl+A; Cmd+A on macOS).</summary>
        public static IReadOnlyList<KeyGesture> SelectAllGestures() =>
            Gestures(Application.Current?.PlatformSettings?.HotkeyConfiguration.SelectAll, Key.A);

        /// <summary>The key the platform's commands are given with: Ctrl, or Cmd on macOS.</summary>
        public static KeyModifiers CommandModifier =>
            Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;

        private static IReadOnlyList<KeyGesture> Gestures(List<KeyGesture> platform, Key key) =>
            platform != null && platform.Count > 0 ? (IReadOnlyList<KeyGesture>)platform : new[] { new KeyGesture(key, CommandModifier) };

        /// <summary>The swatch of a connection colour: a small disc, outlined so a pale colour still shows.</summary>
        public static Border Swatch(double size)
        {
            var swatch = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
            return Paint(swatch, Border.BorderBrushProperty, Line);
        }

        /// <summary>A dialog window: the chrome colour, the UI text size.</summary>
        public static void Dialog(Window window)
        {
            window.FontSize = Text;
            Paint(window, TemplatedControl.BackgroundProperty, Chrome);
        }
    }
}
