using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using SqlSense.App.Data;

namespace SqlSense.App.Views
{
    /// <summary>
    /// One cell's value in full, to read and to copy from: long text, XML and JSON don't fit a grid cell. Read-only,
    /// wrapped, in the font of the data.
    /// </summary>
    internal sealed class ValueWindow : Window
    {
        /// <summary>
        /// More than this is not put in the text box: it lays out every character, wrapped, on the UI thread. The
        /// window says so, and Copy still takes all.
        /// </summary>
        internal const int MaxShown = 200_000;

        private readonly string _full;
        private readonly TextBox _text;

        public ValueWindow(string column, string type, object value)
        {
            var isNull = ValueText.IsNull(value);
            _full = ResultExport.FullText(value);
            Title = string.IsNullOrEmpty(type) ? column : column + " (" + type + ")";
            Width = 640;
            Height = 420;
            MinWidth = 320;
            MinHeight = 200;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Ui.Dialog(this);

            _text = new TextBox
            {
                Text = _full.Length > MaxShown ? _full.Substring(0, MaxShown) : _full,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = Ui.Mono,
                FontSize = Ui.MonoSize,
                CornerRadius = Ui.Radius,
                Padding = new Thickness(Ui.Space2, 6),
                VerticalContentAlignment = VerticalAlignment.Top,
            };
            var note = new TextBlock
            {
                Text = isNull ? "NULL"
                    : _full.Length > MaxShown ? $"The first {MaxShown:N0} of {_full.Length:N0} characters are shown; Copy takes all"
                    : $"{_full.Length:N0} character{(_full.Length == 1 ? "" : "s")}",
                FontSize = Ui.Small,
                Opacity = Ui.Muted,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var copy = Ui.DialogButton("Copy");
            copy.Click += async (s, e) =>
            {
                try
                {
                    if (Clipboard != null) await Clipboard.SetTextAsync(_full);
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is TimeoutException)
                {
                    SqlSense.Diagnostics.Log.Error("Copy failed", ex);
                }
            };
            var close = Ui.DialogButton("Close", primary: true);
            close.IsCancel = true;
            close.Click += (s, e) => Close();

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Space2 };
            buttons.Children.Add(copy);
            buttons.Children.Add(close);
            var foot = new DockPanel { Margin = new Thickness(0, Ui.Space3, 0, 0) };
            DockPanel.SetDock(buttons, Dock.Right);
            foot.Children.Add(buttons);
            foot.Children.Add(note);
            var root = new DockPanel { Margin = new Thickness(Ui.Space3) };
            DockPanel.SetDock(foot, Dock.Bottom);
            root.Children.Add(foot);
            root.Children.Add(_text);
            Content = root;

            KeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                Close();
                e.Handled = true;
            };
            Opened += (s, e) => _text.Focus();
        }

        /// <summary>The whole value, as Copy gives it.</summary>
        internal string FullText => _full;

        /// <summary>What the text box shows.</summary>
        internal string ShownText => _text.Text;
    }
}
