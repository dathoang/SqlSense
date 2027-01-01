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
using Avalonia.Platform.Storage;
using Avalonia.Styling;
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
            Padding = new Thickness(0);
            Ui.Paint(this, BackgroundProperty, Ui.Chrome);
            _messages = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                Padding = new Thickness(Ui.Space2, 6),
                FontFamily = Ui.Mono,
                FontSize = Ui.MonoSize,
            };
            // The same page as the grid and the editor, focused or not, and no focus outline around a read-only box.
            foreach (var key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused", "TextControlBackgroundDisabled" })
                _messages.Resources[key] = Brushes.Transparent;
            _messages.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
            _messagesTab = Ui.Tab("Messages", Ui.Paint(new Border { Child = _messages }, Border.BackgroundProperty, Ui.Surface));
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

        /// <summary>The script of the run shown here; the INSERT script takes its table name from it.</summary>
        public string Script { get; set; }

        /// <summary>Something to tell the user (a file saved, an export that failed).</summary>
        public event Action<string> Status;

        /// <summary>A script made from the results, to open as a new query.</summary>
        public event Action<string> OpenScript;

        public void AddResult(ResultSet set)
        {
            var view = new GridView(this, set, _sets++);
            var tab = Ui.Tab($"Result {_sets}  ({set.Total:N0})", view.Grid);
            Items.Insert(Items.Count - 1, tab);
            if (_sets == 1) SelectedItem = tab;
        }

        public void ShowMessages() => SelectedItem = _messagesTab;

        /// <summary>The grid of the result set at <paramref name="index"/>, for tests and the self-check.</summary>
        internal GridView ViewAt(int index) => ((Items[index] as TabItem)?.Content as DataGrid)?.Tag as GridView;

        /// <summary>One result set's grid: its rows in the order shown, and what the menu does with them.</summary>
        internal sealed class GridView
        {
            private readonly ResultsView _owner;
            private readonly ResultSet _set;
            private readonly int _index;
            private readonly string[] _headers;
            private int _sortColumn = -1;
            private bool _descending;

            public GridView(ResultsView owner, ResultSet set, int index)
            {
                _owner = owner;
                _set = set;
                _index = index;
                _headers = set.Columns.Select(c => string.IsNullOrEmpty(c) ? "(no name)" : c).ToArray();
                Rows = set.Rows;
                Grid = Build();
            }

            public DataGrid Grid { get; }

            /// <summary>The rows in the order shown.</summary>
            public IReadOnlyList<object[]> Rows { get; private set; }

            private DataGrid Build()
            {
                var grid = new DataGrid
                {
                    Tag = this,
                    IsReadOnly = true,
                    CanUserResizeColumns = true,
                    CanUserReorderColumns = true,
                    CanUserSortColumns = true,
                    GridLinesVisibility = DataGridGridLinesVisibility.All,
                    HeadersVisibility = DataGridHeadersVisibility.Column,
                    SelectionMode = DataGridSelectionMode.Extended,
                    ClipboardCopyMode = DataGridClipboardCopyMode.None,
                    RowHeight = Ui.RowHeight,
                    FontSize = Ui.Small,
                    BorderThickness = new Thickness(0),
                };
                Ui.Paint(grid, BackgroundProperty, Ui.Surface);
                Ui.Override(grid, "DataGridColumnHeaderBackgroundBrush", Ui.Chrome);
                // Headers in the UI font, a step smaller than the cells and starting where the cells' text starts.
                var headers = new Style(x => x.OfType<DataGridColumnHeader>());
                headers.Setters.Add(new Setter(FontSizeProperty, Ui.Small));
                headers.Setters.Add(new Setter(PaddingProperty, new Thickness(Ui.Space2, 0, 0, 0)));
                headers.Setters.Add(new Setter(MinHeightProperty, Ui.ControlHeight));
                grid.Styles.Add(headers);
                for (var i = 0; i < _set.Columns.Length; i++)
                {
                    var index = i;
                    var right = _set.RightAlign[i];
                    grid.Columns.Add(new DataGridTemplateColumn
                    {
                        Header = _headers[i],
                        Tag = i,
                        CanUserSort = true,
                        MaxWidth = 480,
                        // No bindings: the cell reads its value when the recycled row gets a new item.
                        CellTemplate = new FuncDataTemplate<object[]>((_, __) =>
                        {
                            var cell = new TextBlock
                            {
                                Margin = new Thickness(Ui.Space2, 0),
                                FontFamily = Ui.Mono,
                                FontSize = Ui.MonoSize,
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
                grid.ItemsSource = _set.Rows;
                // The grid's own sorting reads properties by name, which a natively compiled build can't do: the rows
                // are ordered here and handed back.
                grid.Sorting += (s, e) =>
                {
                    e.Handled = true;
                    if (e.Column?.Tag is int column) SortBy(column);
                };
                grid.KeyDown += (s, e) =>
                {
                    if (e.Key == Key.C && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.Control)
                    {
                        Copy(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                        e.Handled = true;
                    }
                    else if (e.Key == Key.A && e.KeyModifiers == KeyModifiers.Control)
                    {
                        grid.SelectAll();
                        e.Handled = true;
                    }
                };
                var menu = new ContextMenu();
                menu.Items.Add(Item("Copy", () => Copy(false)));
                menu.Items.Add(Item("Copy with headers", () => Copy(true)));
                menu.Items.Add(Item("Copy as INSERT script", CopyInsertScript));
                menu.Items.Add(Item("Select all", grid.SelectAll));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("INSERT script in a new query", OpenInsertScript));
                menu.Items.Add(Item("Save as Excel…", () => _ = SaveAsync(true)));
                menu.Items.Add(Item("Save as CSV…", () => _ = SaveAsync(false)));
                grid.ContextMenu = menu;
                return grid;
            }

            /// <summary>A click on a header: ascending, then descending, then the order the server sent.</summary>
            public void SortBy(int column)
            {
                if (column < 0 || column >= _headers.Length) return;
                var sortColumn = _sortColumn != column || !_descending ? column : -1;
                var descending = _sortColumn == column && !_descending;
                // The state changes only once the rows are in that order.
                Rows = sortColumn < 0 ? _set.Rows : ResultExport.Sort(_set.Rows, sortColumn, descending);
                _sortColumn = sortColumn;
                _descending = descending;
                foreach (var c in Grid.Columns)
                    if (c.Tag is int i) c.Header = _headers[i] + (i != _sortColumn ? "" : _descending ? "  ▼" : "  ▲");
                Grid.ItemsSource = Rows;
            }

            /// <summary>The selected rows, in the order shown.</summary>
            private List<object[]> Selected()
            {
                var picked = Grid.SelectedItems;
                if (picked == null || picked.Count == 0) return new List<object[]>();
                if (picked.Count == 1) return picked.OfType<object[]>().ToList();
                var set = new HashSet<object[]>(picked.OfType<object[]>());
                return Rows.Where(set.Contains).ToList();
            }

            /// <summary>What an export takes: the selection when it is more than one row, else everything.</summary>
            private IReadOnlyList<object[]> Chosen()
            {
                var selected = Selected();
                return selected.Count > 1 ? selected : Rows;
            }

            private void Copy(bool headers)
            {
                var rows = Selected();
                if (rows.Count > 0) _ = SetClipboardAsync(CopyText(_set, rows, headers));
            }

            private void CopyInsertScript()
            {
                var rows = Selected();
                if (rows.Count == 0) return;
                _ = SetClipboardAsync(ResultExport.InsertScript(_set, rows, _owner.Script, _index));
                _owner.Status?.Invoke($"Copied an INSERT script of {rows.Count:N0} row{(rows.Count == 1 ? "" : "s")}.");
            }

            private async void OpenInsertScript()
            {
                try
                {
                    var rows = Chosen();
                    var script = _owner.Script;
                    var text = await System.Threading.Tasks.Task.Run(() => ResultExport.InsertScript(_set, rows, script, _index));
                    _owner.OpenScript?.Invoke(text);
                }
                catch (Exception ex)
                {
                    SqlSense.Diagnostics.Log.Error("INSERT script", ex);
                    _owner.Status?.Invoke("INSERT script failed: " + ex.Message);
                }
            }

            private async System.Threading.Tasks.Task SaveAsync(bool xlsx)
            {
                try
                {
                    var storage = TopLevel.GetTopLevel(Grid)?.StorageProvider;
                    if (storage == null) return;
                    var extension = xlsx ? "xlsx" : "csv";
                    var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
                    {
                        Title = xlsx ? "Save as Excel" : "Save as CSV",
                        SuggestedFileName = "Result " + (_index + 1) + "." + extension,
                        DefaultExtension = extension,
                        FileTypeChoices = new[]
                        {
                            new Avalonia.Platform.Storage.FilePickerFileType(xlsx ? "Excel workbook" : "CSV") { Patterns = new[] { "*." + extension } },
                        },
                    });
                    var path = file?.TryGetLocalPath();
                    if (path == null) return;
                    var rows = Chosen();
                    await System.Threading.Tasks.Task.Run(() =>
                    {
                        if (xlsx) ResultExport.SaveXlsx(path, _set, rows);
                        else ResultExport.SaveCsv(path, _set, rows);
                    });
                    _owner.Status?.Invoke($"Saved {rows.Count:N0} row{(rows.Count == 1 ? "" : "s")} to {path}");
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
                {
                    _owner.Status?.Invoke("Can't save: " + ex.Message);
                }
                catch (Exception ex)
                {
                    SqlSense.Diagnostics.Log.Error("Saving results", ex);
                    _owner.Status?.Invoke("Saving failed: " + ex.Message);
                }
            }

            private async System.Threading.Tasks.Task SetClipboardAsync(string text)
            {
                var clipboard = TopLevel.GetTopLevel(Grid)?.Clipboard;
                if (clipboard == null) return;
                try
                {
                    await clipboard.SetTextAsync(text);
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is TimeoutException)
                {
                    SqlSense.Diagnostics.Log.Error("Copy failed", ex);
                }
            }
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
            cell.Opacity = ValueText.IsNull(value) ? Ui.Faint : 1;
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
    }
}
