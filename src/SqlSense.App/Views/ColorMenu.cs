using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using SqlSense.Core.Connections;

namespace SqlSense.App.Views
{
    /// <summary>
    /// The menu under the toolbar's Colour button: a palette for the server and one for the database of the query in
    /// front, each with the entry now in effect ticked, a colour of one's own, and the rules file itself.
    /// </summary>
    internal sealed class ColorMenu
    {
        /// <summary>Entries that are not a palette colour, as <see cref="InEffect"/> names them.</summary>
        public const string Custom = "(custom)", None = "(none)", Server = "(server)";

        private readonly Func<ConnectionColorRules> _rules;
        private readonly Func<QueryTab> _active;
        private readonly List<(bool Database, string Key, TextBlock Tick)> _ticks = new List<(bool, string, TextBlock)>();

        /// <param name="set">Database or server; the colour; whether the rule is removed (as MainWindow.SetColor).</param>
        /// <param name="custom">Asks for a colour of one's own, for the database or the server.</param>
        /// <param name="editRules">Opens the rules file.</param>
        public ColorMenu(Func<ConnectionColorRules> rules, Func<QueryTab> active, Action<bool, uint?, bool> set, Action<bool> custom, Action editRules)
        {
            _rules = rules;
            _active = active;
            Flyout.Items.Add(Palette("This server", false, set, custom));
            Flyout.Items.Add(Palette("This database", true, set, custom));
            Flyout.Items.Add(new Separator());
            var edit = new MenuItem { Header = new TextBlock { Text = "Edit colour rules…" } };
            edit.Click += (s, e) => editRules();
            Flyout.Items.Add(edit);
            Flyout.Opening += (s, e) => Refresh();
        }

        public MenuFlyout Flyout { get; } = new MenuFlyout();

        private MenuItem Palette(string header, bool database, Action<bool, uint?, bool> set, Action<bool> custom)
        {
            var menu = new MenuItem { Header = header };
            foreach (var pair in ColorText.Palette)
            {
                var argb = pair.Value;
                var swatch = Ui.Swatch(12);
                swatch.Background = new SolidColorBrush(Color.FromUInt32(argb));
                menu.Items.Add(Item(database, pair.Key, pair.Key, swatch, () => set(database, argb, false)));
            }
            menu.Items.Add(Item(database, Custom, "Custom colour…", null, () => custom(database)));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(database, None, database ? "No colour (not even the server's)" : "No colour", null, () => set(database, null, !database)));
            if (database) menu.Items.Add(Item(true, Server, "Same as the server", null, () => set(true, null, true)));
            return menu;
        }

        private MenuItem Item(bool database, string key, string text, Control icon, Action action)
        {
            // The header is a panel, not a string: the tick sits after the name, and a menu reads "_" in a string as
            // an access key.
            var tick = new TextBlock { Text = "✓", Margin = new Thickness(Ui.Space3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(tick);
            var item = new MenuItem { Header = header, Icon = icon };
            item.Click += (s, e) => action();
            _ticks.Add((database, key, tick));
            return item;
        }

        /// <summary>Ticks what is in effect for the query in front; nothing without a connection.</summary>
        internal void Refresh()
        {
            var tab = _active();
            var server = tab?.Connection?.Server;
            var rules = _rules();
            var forServer = InEffect(rules, server, null, false);
            var forDatabase = InEffect(rules, server, tab?.Database, true);
            foreach (var entry in _ticks) entry.Tick.IsVisible = entry.Key == (entry.Database ? forDatabase : forServer);
        }

        /// <summary>The ticked entry of a palette (its key), for the tests; null when none is.</summary>
        internal string Ticked(bool database) => _ticks.Where(t => t.Database == database && t.Tick.IsVisible).Select(t => t.Key).FirstOrDefault();

        /// <summary>
        /// The entry of a palette that says what the rules do now. For the server: the colour of the first rule for
        /// the server alone that matches it (<see cref="None"/> without one). For the database: the colour of the rule
        /// naming a database that applies, and <see cref="Server"/> when the server's rule is what applies. A colour
        /// outside the palette is <see cref="Custom"/>. Null when there is no server, or no database to ask about.
        /// </summary>
        internal static string InEffect(ConnectionColorRules rules, string server, string database, bool forDatabase)
        {
            if (string.IsNullOrEmpty(server) || (forDatabase && string.IsNullOrEmpty(database))) return null;
            ConnectionColorRule rule;
            if (forDatabase)
            {
                rule = rules.Find(server, database);
                if (rule?.DatabasePattern == null) return Server;
            }
            else
            {
                rule = rules.Rules.FirstOrDefault(r => r.DatabasePattern == null && r.Matches(server, null));
                if (rule == null) return None;
            }
            if (!(rule.Argb is uint argb)) return None;
            foreach (var pair in ColorText.Palette)
                if (pair.Value == argb) return pair.Key;
            return Custom;
        }

        /// <summary>#RRGGBB, for the custom colour box (the palette's names are not used there).</summary>
        internal static string Hex(uint argb) => "#" + (argb & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);
    }

    /// <summary>Asks for a colour as text (#RRGGBB or a palette name), showing it while it is typed.</summary>
    internal sealed class ColorDialog : Window
    {
        private readonly TextBox _text = Ui.Field(new TextBox { PlaceholderText = "#RRGGBB", Width = 160, FontFamily = Ui.Mono });
        private readonly Border _swatch = Ui.Swatch(20);
        private readonly TextBlock _hint = new TextBlock { FontSize = Ui.Small, Opacity = Ui.Muted, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 };
        private readonly Button _ok = Ui.DialogButton("OK", primary: true);

        /// <summary>The colour chosen (ARGB); null when the dialog was cancelled.</summary>
        public uint? Result { get; private set; }

        public ColorDialog(string target, uint? current)
        {
            Title = "Custom colour";
            SizeToContent = SizeToContent.WidthAndHeight;
            CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Ui.Dialog(this);

            var cancel = Ui.DialogButton("Cancel");
            cancel.IsCancel = true;
            _ok.IsDefault = true;
            _ok.Click += (s, e) => Accept();
            cancel.Click += (s, e) => Close();
            // The property, not TextChanged: that event comes later, and OK must never be ahead of the text.
            _text.PropertyChanged += (s, e) =>
            {
                if (e.Property == TextBox.TextProperty) Preview();
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Space2 };
            row.Children.Add(_text);
            row.Children.Add(_swatch);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Space2, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(_ok);
            buttons.Children.Add(cancel);
            var panel = new StackPanel { Margin = new Thickness(Ui.Space4), Spacing = Ui.Space3, MinWidth = 320 };
            panel.Children.Add(new TextBlock { Text = "Colour of " + target, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 });
            panel.Children.Add(row);
            panel.Children.Add(_hint);
            panel.Children.Add(buttons);
            Content = panel;

            _text.Text = current is uint argb ? ColorMenu.Hex(argb) : "";
            Preview();
            Opened += (s, e) =>
            {
                _text.Focus();
                _text.SelectAll();
            };
        }

        internal string Text
        {
            get => _text.Text;
            set => _text.Text = value;
        }

        internal IBrush Shown => _swatch.Background;
        internal bool CanAccept => _ok.IsEnabled;

        private void Preview()
        {
            var valid = ColorText.TryParse(_text.Text, out var argb);
            _ok.IsEnabled = valid;
            // The status bar and the tab are painted opaque: what is shown is what will be seen.
            _swatch.Background = valid ? new SolidColorBrush(Color.FromUInt32(argb | 0xFF000000)) : null;
            _hint.Text = valid || string.IsNullOrWhiteSpace(_text.Text) ? "Six hex digits after #, as in #8E44AD." : "Not a colour: write it as #RRGGBB, for example #8E44AD.";
        }

        internal void Accept()
        {
            if (!ColorText.TryParse(_text.Text, out var argb)) return;
            Result = argb | 0xFF000000;
            Close();
        }
    }
}
