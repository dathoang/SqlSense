using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using SqlSense.App.Data;

namespace SqlSense.App.Views
{
    /// <summary>What a run produced: one grid per result set, then the messages.</summary>
    internal sealed class ResultsView : TabControl
    {
        private readonly TextBox _messages;
        private readonly TabItem _messagesTab;
        private readonly StringBuilder _text = new StringBuilder();
        private int _sets;

        protected override Type StyleKeyOverride => typeof(TabControl);

        public ResultsView()
        {
            _messages = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                BorderThickness = new Thickness(0),
                FontFamily = new FontFamily("Cascadia Code,JetBrains Mono,DejaVu Sans Mono,Consolas,Menlo,monospace"),
                FontSize = 12.5,
            };
            _messagesTab = new TabItem { Header = "Messages", Content = _messages, FontSize = 13, MinHeight = 30 };
            Items.Add(_messagesTab);
        }

        public int ResultSets => _sets;
        public string Messages => _text.ToString();

        public void Clear()
        {
            while (Items.Count > 1) Items.RemoveAt(0);
            _sets = 0;
            _text.Clear();
            _messagesCut = false;
            _messages.Text = "";
            SelectedItem = _messagesTab;
        }

        private const int MaxMessageChars = 2_000_000;
        private bool _messagesQueued;
        private bool _messagesCut;

        /// <summary>
        /// Adds a line. The text box is refreshed once per burst, not once per line: a script that PRINTs in a loop
        /// sends tens of thousands, and setting the text each time would freeze the window.
        /// </summary>
        public void AddMessage(string message)
        {
            if (_text.Length > MaxMessageChars)
            {
                if (_messagesCut) return;
                _messagesCut = true;
                message = "… more messages than can be shown; the rest are left out.";
            }
            _text.Append(message).Append('\n');
            if (_messagesQueued) return;
            _messagesQueued = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(FlushMessages, Avalonia.Threading.DispatcherPriority.Background);
        }

        private void FlushMessages()
        {
            _messagesQueued = false;
            _messages.Text = _text.ToString();
            _messages.CaretIndex = _text.Length;
        }

        public void AddResult(ResultSet set)
        {
            _sets++;
            var grid = BuildGrid(set);
            var tab = new TabItem { Header = $"Result {_sets}  ({set.Total:N0})", Content = grid, FontSize = 13, MinHeight = 30 };
            Items.Insert(Items.Count - 1, tab);
            if (_sets == 1) SelectedItem = tab;
        }

        public void ShowMessages() => SelectedItem = _messagesTab;

        private static DataGrid BuildGrid(ResultSet set)
        {
            var grid = new DataGrid
            {
                IsReadOnly = true,
                CanUserResizeColumns = true,
                CanUserReorderColumns = true,
                CanUserSortColumns = false,
                GridLinesVisibility = DataGridGridLinesVisibility.All,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                SelectionMode = DataGridSelectionMode.Extended,
                ClipboardCopyMode = DataGridClipboardCopyMode.None,
                RowHeight = 24,
                FontSize = 12.5,
            };
            for (var i = 0; i < set.Columns.Length; i++)
            {
                var index = i;
                var right = set.RightAlign[i];
                grid.Columns.Add(new DataGridTemplateColumn
                {
                    Header = string.IsNullOrEmpty(set.Columns[i]) ? "(no name)" : set.Columns[i],
                    MaxWidth = 480,
                    // No bindings: the cell reads its value when the recycled row gets a new item.
                    CellTemplate = new FuncDataTemplate<object[]>((_, __) =>
                    {
                        var cell = new TextBlock
                        {
                            Margin = new Thickness(6, 0),
                            VerticalAlignment = VerticalAlignment.Center,
                            HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                            TextTrimming = TextTrimming.CharacterEllipsis,
                        };
                        cell.DataContextChanged += (s, e) => Fill(cell, index);
                        Fill(cell, index);
                        return cell;
                    }),
                });
            }
            grid.ItemsSource = set.Rows;
            grid.KeyDown += (s, e) =>
            {
                if (e.Key == Key.C && e.KeyModifiers == KeyModifiers.Control)
                {
                    Copy(grid, set, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                    e.Handled = true;
                }
                else if (e.Key == Key.A && e.KeyModifiers == KeyModifiers.Control)
                {
                    grid.SelectAll();
                    e.Handled = true;
                }
            };
            var menu = new ContextMenu();
            menu.Items.Add(Item("Copy", () => Copy(grid, set, false)));
            menu.Items.Add(Item("Copy with headers", () => Copy(grid, set, true)));
            menu.Items.Add(Item("Select all", grid.SelectAll));
            grid.ContextMenu = menu;
            return grid;
        }

        private static MenuItem Item(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (s, e) => action();
            return item;
        }

        private static void Fill(TextBlock cell, int index)
        {
            if (!(cell.DataContext is object[] row) || index >= row.Length)
            {
                cell.Text = "";
                return;
            }
            var value = row[index];
            cell.Text = ValueText.ForCell(value);
            cell.Opacity = ValueText.IsNull(value) ? 0.45 : 1;
        }

        /// <summary>Selected rows as tab-separated text, which pastes into spreadsheets.</summary>
        internal static string CopyText(ResultSet set, IEnumerable<object[]> rows, bool headers)
        {
            var text = new StringBuilder();
            if (headers) text.Append(string.Join("\t", set.Columns)).Append('\n');
            foreach (var row in rows)
            {
                for (var i = 0; i < row.Length; i++)
                {
                    if (i > 0) text.Append('\t');
                    if (!ValueText.IsNull(row[i])) text.Append(ValueText.Format(row[i]).Replace('\t', ' ').Replace("\r\n", " ").Replace('\n', ' '));
                }
                text.Append('\n');
            }
            return text.ToString();
        }

        private static async void Copy(DataGrid grid, ResultSet set, bool headers)
        {
            var rows = grid.SelectedItems.OfType<object[]>().ToList();
            if (rows.Count == 0) return;
            var clipboard = TopLevel.GetTopLevel(grid)?.Clipboard;
            if (clipboard == null) return;
            try
            {
                await clipboard.SetTextAsync(CopyText(set, rows, headers));
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is TimeoutException)
            {
                SqlSense.Diagnostics.Log.Error("Copy failed", ex);
            }
        }
    }
}
