using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
            // Another result in front: the selection summary is about that one.
            SelectionChanged += (s, e) => Summarize();
        }

        public int ResultSets => _sets;
        public string Messages => _text.ToString();

        public void Clear()
        {
            while (Items.Count > 1) Items.RemoveAt(0);
            _views.Clear();
            Summarize();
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
            Dispatcher.UIThread.Post(FlushMessages, DispatcherPriority.Background);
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

        /// <summary>
        /// A script is being made from a result, to open as a new query: raised when it is asked for, with the
        /// result it is made from (which knows where its rows came from) and the text on its way.
        /// </summary>
        public event Action<ResultSet, Task<string>> OpenScript;

        /// <summary>
        /// Writes the text of a script that was asked for; null: on a pool thread. The tests put their own here, to
        /// decide when the text arrives.
        /// </summary>
        internal Func<Func<string>, Task<string>> ScriptSource { get; set; }

        private readonly List<GridView> _views = new List<GridView>();

        public void AddResult(ResultSet set)
        {
            var view = new GridView(this, set, _sets++);
            var tab = Ui.Tab(view.Title, view.Content);
            view.Tab = tab;
            _views.Add(view);
            Items.Insert(Items.Count - 1, tab);
            if (_sets == 1) SelectedItem = tab;
            Summarize();
        }

        public void ShowMessages() => SelectedItem = _messagesTab;

        /// <summary>The grid of the result set at <paramref name="index"/>, for tests and the self-check.</summary>
        internal GridView ViewAt(int index) => index >= 0 && index < _views.Count ? _views[index] : null;

        private void Say(string text) => Status?.Invoke(text);

        /// <summary>
        /// "N rows selected" while the grid in front has several rows selected, else empty. It has a place of its
        /// own (not <see cref="Status"/>), so it never replaces or wipes a message about something else.
        /// </summary>
        public string SelectionSummary { get; private set; } = "";

        /// <summary><see cref="SelectionSummary"/> is another text now.</summary>
        public event Action<string> SelectionSummaryChanged;

        /// <summary>Brings the summary up to date: after a selection changed, another result came in front, or a run began.</summary>
        private void Summarize()
        {
            var front = _views.FirstOrDefault(v => ReferenceEquals(v.Tab, SelectedItem));
            var selected = front?.Grid.SelectedItems?.Count ?? 0;
            var text = selected > 1 ? $"{selected:N0} rows selected" : "";
            if (text == SelectionSummary) return;
            SelectionSummary = text;
            SelectionSummaryChanged?.Invoke(text);
        }

        /// <summary>What a save tells the user: the rows written, and any result that Excel's sheet limit cut short.</summary>
        internal static string SavedText(string path, IReadOnlyList<int> rows, bool xlsx)
        {
            int Written(int count) => xlsx ? ResultExport.SheetRows(count) : count;
            string Count(long count) => $"{count:N0} row{(count == 1 ? "" : "s")}";
            const string why = " (a sheet holds no more)";
            if (rows.Count == 1)
                return Written(rows[0]) == rows[0]
                    ? $"Saved {Count(rows[0])} to {path}"
                    : $"Saved the first {Written(rows[0]):N0} of {Count(rows[0])} to {path}{why}";
            var text = new StringBuilder($"Saved {rows.Count:N0} results ({Count(rows.Sum(r => (long)Written(r)))}) to {path}");
            for (var i = 0; i < rows.Count; i++)
                if (Written(rows[i]) != rows[i]) text.Append($"; Result {i + 1} cut to the first {Written(rows[i]):N0} of {Count(rows[i])}{why}");
            return text.ToString();
        }

        /// <summary>Asks where to save; null when the user backs out.</summary>
        private static async Task<string> PickFileAsync(Control from, string title, string name, string extension, string kind)
        {
            var storage = TopLevel.GetTopLevel(from)?.StorageProvider;
            if (storage == null) return null;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = name + "." + extension,
                DefaultExtension = extension,
                FileTypeChoices = new[] { new FilePickerFileType(kind) { Patterns = new[] { "*." + extension } } },
            });
            return file?.TryGetLocalPath();
        }

        /// <summary>Runs a save, telling the user how it went.</summary>
        private async Task SaveAsync(Func<Task<string>> save)
        {
            try
            {
                var done = await save();
                if (done != null) Say(done);
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                Say("Can't save: " + ex.Message);
            }
            catch (Exception ex)
            {
                SqlSense.Diagnostics.Log.Error("Saving results", ex);
                Say("Saving failed: " + ex.Message);
            }
        }

        /// <summary>Every result of the run in one workbook, a sheet each, with the rows each grid shows.</summary>
        private Task SaveAllAsync() => SaveAsync(async () =>
        {
            // What is on screen when the command is given: the window stays usable while the file is chosen, and a
            // new run in that time must not change (or empty) what is saved.
            var results = AllShown();
            if (results.Count == 0) return null;
            var path = await PickFileAsync(this, "Save all results as Excel", "Results", "xlsx", "Excel workbook");
            if (path == null) return null;
            await Task.Run(() => ResultExport.SaveXlsx(path, results));
            return SavedText(path, results.Select(r => r.Rows.Count).ToList(), xlsx: true);
        });

        /// <summary>Each result with its rows as shown now (filtered, in the order on screen).</summary>
        internal List<(ResultSet Set, IReadOnlyList<object[]> Rows)> AllShown() => _views.Select(v => (v.Set, v.Rows)).ToList();

        /// <summary>One result set's grid: its rows as shown (filtered, ordered), and what the menu does with them.</summary>
        internal sealed class GridView
        {
            /// <summary>How long typing in the filter box must pause before the rows are searched.</summary>
            private const int TypingPause = 200;

            private readonly ResultsView _owner;
            private readonly ResultSet _set;
            private readonly int _index;
            private readonly string[] _headers;

            // The order: the columns of the header clicks, the first the most significant.
            private readonly List<SortKey> _keys = new List<SortKey>();
            private int _sortVersion;
            private KeyModifiers _released;

            // The filter: the text the rows shown answer to, and those rows in the server's order.
            // _wanted is the text last asked for, ahead of _filter while its search runs.
            private string _filter = "", _wanted = "";
            private IReadOnlyList<object[]> _matching;
            private int _filterRun;
            private Task _search = Task.CompletedTask;
            private readonly TextBox _filterBox = Ui.Field(new TextBox { PlaceholderText = "Filter rows: text in any column" });
            private readonly TextBlock _filterCount = new TextBlock { FontSize = Ui.Small, Opacity = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Ui.Space2, 0) };
            private readonly Border _filterBar;
            private readonly DispatcherTimer _typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(TypingPause) };

            // The cell the menu was opened on.
            private object[] _cellRow;
            private int _cellColumn = -1;
            private MenuItem _copyCell, _viewValue, _saveAll;

            public GridView(ResultsView owner, ResultSet set, int index)
            {
                _owner = owner;
                _set = set;
                _index = index;
                _headers = set.Columns.Select(c => string.IsNullOrEmpty(c) ? "(no name)" : c).ToArray();
                Rows = _matching = set.Rows;
                Grid = Build();
                _filterBar = BuildFilterBar();
                var panel = new DockPanel { Tag = this };
                DockPanel.SetDock(_filterBar, Dock.Top);
                panel.Children.Add(_filterBar);
                panel.Children.Add(Grid);
                panel.KeyDown += OnPanelKey;
                Content = panel;
            }

            public DataGrid Grid { get; }

            /// <summary>What the tab holds: the filter box (hidden until asked for) above the grid.</summary>
            public Control Content { get; }

            /// <summary>The tab this result is on; its header follows the filter.</summary>
            public TabItem Tab { get; set; }

            public ResultSet Set => _set;

            /// <summary>The rows shown, in the order shown.</summary>
            public IReadOnlyList<object[]> Rows { get; private set; }

            /// <summary>The filter the rows shown answer to; empty when there is none.</summary>
            public string Filter => _filter;

            public bool FilterVisible => _filterBar.IsVisible;

            /// <summary>The tab's header: the row count, or "shown / loaded" while a filter is on.</summary>
            public string Title => _filter.Length == 0
                ? $"Result {_index + 1}  ({_set.Total:N0})"
                : $"Result {_index + 1}  ({Rows.Count:N0} / {_set.Rows.Count:N0})";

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
                                // The column, for the menu to know which cell it was opened on.
                                Tag = index,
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
                // are ordered here and handed back. The event doesn't say whether Shift was down, so the release of
                // the click that caused it is watched on its way to the header.
                grid.AddHandler(InputElement.PointerReleasedEvent, (s, e) => _released = e.KeyModifiers, RoutingStrategies.Tunnel);
                grid.Sorting += (s, e) =>
                {
                    e.Handled = true;
                    var add = _released.HasFlag(KeyModifiers.Shift);
                    _released = KeyModifiers.None;
                    if (e.Column?.Tag is int column) SortBy(column, add);
                };
                grid.KeyDown += (s, e) =>
                {
                    // The platform's own keys (Cmd on macOS); with Shift, Copy takes the headers along.
                    var plain = e.KeyModifiers & ~KeyModifiers.Shift;
                    if (Ui.CopyGestures().Any(g => g.Key == e.Key && g.KeyModifiers == plain))
                    {
                        Copy(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                        e.Handled = true;
                    }
                    else if (Ui.SelectAllGestures().Any(g => g.Matches(e)))
                    {
                        grid.SelectAll();
                        e.Handled = true;
                    }
                };
                grid.SelectionChanged += (s, e) => _owner.Summarize();

                var menu = new ContextMenu();
                menu.Items.Add(Item("Copy", () => Copy(false)));
                menu.Items.Add(Item("Copy with headers", () => Copy(true)));
                menu.Items.Add(_copyCell = Item("Copy cell", CopyCell));
                menu.Items.Add(Item("Copy as INSERT script", CopyInsertScript));
                menu.Items.Add(Item("Select all", grid.SelectAll));
                menu.Items.Add(new Separator());
                menu.Items.Add(_viewValue = Item("View value…", () => ViewValue()));
                var filter = Item("Filter rows…", ShowFilter);
                filter.InputGesture = new KeyGesture(Key.F, Ui.CommandModifier);
                menu.Items.Add(filter);
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("INSERT script in a new query", OpenInsertScript));
                menu.Items.Add(Item("Save as Excel…", () => _ = SaveAsync(true)));
                menu.Items.Add(_saveAll = Item("Save all results as Excel…", () => _ = _owner.SaveAllAsync()));
                menu.Items.Add(Item("Save as CSV…", () => _ = SaveAsync(false)));
                // Before the menu opens: which cell it is for (none when it was opened from the keyboard), and
                // whether there is more than one result to save together.
                grid.AddHandler(ContextRequestedEvent, (s, e) => PickCell(e.Source as Visual), RoutingStrategies.Tunnel);
                menu.Opening += (s, e) => SyncMenu();
                SyncMenu();
                grid.ContextMenu = menu;
                return grid;
            }

            private void SyncMenu()
            {
                _copyCell.IsEnabled = _viewValue.IsEnabled = _cellRow != null;
                _saveAll.IsVisible = _owner.ResultSets > 1;
            }

            // ------------------------------------------------------------------ order

            /// <summary>A click on a header: ascending, then descending, then the order the server sent.</summary>
            public void SortBy(int column) => SortBy(column, false);

            /// <summary>
            /// A click on a header. Plain: that column alone, ascending, then descending, then the order the server
            /// sent. With <paramref name="add"/> (Shift): the column joins the order after those already in it, and
            /// a column in it turns descending, then leaves.
            /// </summary>
            public void SortBy(int column, bool add)
            {
                if (column < 0 || column >= _headers.Length) return;
                var keys = new List<SortKey>(_keys);
                var at = keys.FindIndex(k => k.Column == column);
                if (!add)
                {
                    var alone = keys.Count == 1 && at == 0;
                    var descending = alone && !keys[0].Descending;
                    var restore = alone && keys[0].Descending;
                    keys.Clear();
                    if (!restore) keys.Add(new SortKey(column, descending));
                }
                else if (at < 0) keys.Add(new SortKey(column, false));
                else if (!keys[at].Descending) keys[at] = new SortKey(column, true);
                else keys.RemoveAt(at);

                // The state changes only once the rows are in that order.
                var rows = ResultExport.Sort(_matching, keys);
                _keys.Clear();
                _keys.AddRange(keys);
                _sortVersion++;
                for (var c = 0; c < Grid.Columns.Count; c++)
                    if (Grid.Columns[c].Tag is int i) Grid.Columns[c].Header = Header(i);
                Show(rows);
            }

            /// <summary>"Name", "Name  ▲" when it is the only column of the order, "Name  ▲2" when one of several.</summary>
            private string Header(int column)
            {
                var at = _keys.FindIndex(k => k.Column == column);
                if (at < 0) return _headers[column];
                return _headers[column] + (_keys[at].Descending ? "  ▼" : "  ▲")
                    + (_keys.Count > 1 ? (at + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : "");
            }

            private void Show(IReadOnlyList<object[]> rows)
            {
                Rows = rows;
                Grid.ItemsSource = rows;
                if (Tab != null) Tab.Header = Title;
                _filterCount.Text = _filter.Length == 0 ? "" : $"{rows.Count:N0} of {_set.Rows.Count:N0} rows";
            }

            // ------------------------------------------------------------------ filter

            private Border BuildFilterBar()
            {
                var close = Ui.Button("✕", "Clear the filter and hide it (Esc)", HideFilter, quiet: true);
                var row = new DockPanel();
                DockPanel.SetDock(close, Dock.Right);
                DockPanel.SetDock(_filterCount, Dock.Right);
                row.Children.Add(close);
                row.Children.Add(_filterCount);
                row.Children.Add(_filterBox);
                var bar = new Border { Child = row, Padding = new Thickness(Ui.Space2, Ui.Space1), BorderThickness = new Thickness(0, 0, 0, 1), IsVisible = false };
                Ui.Paint(bar, Border.BackgroundProperty, Ui.Chrome);
                Ui.Paint(bar, Border.BorderBrushProperty, Ui.Line);
                // Searching waits for a pause in the typing: each search looks at every cell.
                _typing.Tick += (s, e) =>
                {
                    _typing.Stop();
                    _ = ApplyFilterAsync(_filterBox.Text);
                };
                _filterBox.TextChanged += (s, e) =>
                {
                    _typing.Stop();
                    if ((_filterBox.Text ?? "") != _wanted) _typing.Start();
                };
                return bar;
            }

            private void OnPanelKey(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.F && e.KeyModifiers == Ui.CommandModifier) ShowFilter();
                else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _filterBar.IsVisible) HideFilter();
                else return;
                e.Handled = true;
            }

            /// <summary>Shows the filter box and puts the caret in it.</summary>
            public void ShowFilter()
            {
                _filterBar.IsVisible = true;
                _filterBox.Focus();
                _filterBox.SelectAll();
            }

            /// <summary>Takes the filter off and hides its box.</summary>
            public void HideFilter()
            {
                var inBox = _filterBar.IsKeyboardFocusWithin;
                _ = SetFilter("");
                _filterBar.IsVisible = false;
                if (inBox) Grid.Focus();
            }

            /// <summary>
            /// Filters now, without waiting for a pause in typing. The task ends when the rows are shown, or when a
            /// later filter has made this one pointless.
            /// </summary>
            public Task SetFilter(string text)
            {
                _filterBox.Text = text ?? "";
                _typing.Stop();
                return ApplyFilterAsync(text);
            }

            /// <summary>
            /// Keeps the rows with the text in a cell, in the current order. The search (and the ordering of what it
            /// finds) runs off the UI thread; an answer that a newer filter has overtaken is dropped.
            /// </summary>
            private Task ApplyFilterAsync(string text)
            {
                text = text ?? "";
                // Already asked for: the search on its way (or done) is the answer.
                if (text == _wanted) return _search;
                _wanted = text;
                return _search = SearchAsync(text, ++_filterRun);
            }

            private async Task SearchAsync(string text, int run)
            {
                try
                {
                    IReadOnlyList<object[]> matching = _set.Rows, rows = _set.Rows;
                    if (text.Length > 0 || _keys.Count > 0)
                    {
                        var all = _set.Rows;
                        var keys = _keys.ToArray();
                        var version = _sortVersion;
                        var found = await Task.Run(() =>
                        {
                            var kept = text.Length == 0 ? all : (IReadOnlyList<object[]>)ResultExport.Filter(all, text, () => Volatile.Read(ref _filterRun) != run);
                            return kept == null ? default : (Matching: kept, Rows: ResultExport.Sort(kept, keys));
                        });
                        if (run != _filterRun || found.Matching == null) return;
                        matching = found.Matching;
                        // A header was clicked while the search ran: its order, not the one the search started with.
                        rows = version == _sortVersion ? found.Rows : ResultExport.Sort(matching, _keys);
                    }
                    _filter = text;
                    _matching = matching;
                    Show(rows);
                }
                catch (Exception ex)
                {
                    SqlSense.Diagnostics.Log.Error("Filtering results", ex);
                    if (run == _filterRun) _wanted = _filter;
                    _owner.Say("Filtering failed: " + ex.Message);
                }
            }

            // ------------------------------------------------------------------ cell

            /// <summary>Remembers the cell a visual belongs to (the one under the pointer when the menu opens).</summary>
            private void PickCell(Visual source)
            {
                _cellRow = null;
                _cellColumn = -1;
                for (var visual = source; visual != null && !ReferenceEquals(visual, Grid); visual = visual.GetVisualParent())
                {
                    if (!(visual is DataGridCell cell)) continue;
                    if (cell.Content is TextBlock text && text.Tag is int column && text.DataContext is object[] row) PickCell(row, column);
                    break;
                }
                SyncMenu();
            }

            /// <summary>Makes a cell the one "Copy cell" and "View value" act on.</summary>
            internal void PickCell(object[] row, int column)
            {
                var valid = row != null && column >= 0 && column < row.Length;
                _cellRow = valid ? row : null;
                _cellColumn = valid ? column : -1;
                SyncMenu();
            }

            /// <summary>The picked cell's value in full (NULL: empty); null when no cell is picked.</summary>
            internal string PickedCellText => _cellRow == null ? null : ResultExport.FullText(_cellRow[_cellColumn]);

            private void CopyCell()
            {
                var text = PickedCellText;
                if (text != null) _ = SetClipboardAsync(text);
            }

            /// <summary>Opens the picked cell's value in a window of its own; null when no cell is picked.</summary>
            internal ValueWindow ViewValue()
            {
                if (_cellRow == null) return null;
                var value = _cellRow[_cellColumn];
                var window = new ValueWindow(_headers[_cellColumn], _cellColumn < (_set.Types?.Length ?? 0) ? _set.Types[_cellColumn] : null, value);
                if (TopLevel.GetTopLevel(Grid) is Window owner) window.Show(owner);
                else window.Show();
                return window;
            }

            // ------------------------------------------------------------------ rows

            /// <summary>The selected rows, in the order shown.</summary>
            private List<object[]> Selected()
            {
                var picked = Grid.SelectedItems;
                if (picked == null || picked.Count == 0) return new List<object[]>();
                if (picked.Count == 1) return picked.OfType<object[]>().ToList();
                var set = new HashSet<object[]>(picked.OfType<object[]>());
                return Rows.Where(set.Contains).ToList();
            }

            /// <summary>What an export takes: the selection when it is more than one row, else every row shown.</summary>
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
                _owner.Say($"Copied an INSERT script of {rows.Count:N0} row{(rows.Count == 1 ? "" : "s")}.");
            }

            private void OpenInsertScript()
            {
                var rows = Chosen();
                var script = _owner.Script;
                // Said now, with the text still being written: whoever opens it settles at this moment what the
                // script is for, not when it arrives (another run may have filled this view by then).
                Func<string> write = () => ResultExport.InsertScript(_set, rows, script, _index);
                _owner.OpenScript?.Invoke(_set, _owner.ScriptSource?.Invoke(write) ?? Task.Run(write));
            }

            private Task SaveAsync(bool xlsx) => _owner.SaveAsync(async () =>
            {
                // The rows as they are when the command is given, not when the file has been chosen.
                var rows = Chosen();
                var path = await PickFileAsync(Grid, xlsx ? "Save as Excel" : "Save as CSV", "Result " + (_index + 1), xlsx ? "xlsx" : "csv", xlsx ? "Excel workbook" : "CSV");
                if (path == null) return null;
                await Task.Run(() =>
                {
                    if (xlsx) ResultExport.SaveXlsx(path, _set, rows);
                    else ResultExport.SaveCsv(path, _set, rows);
                });
                return SavedText(path, new[] { rows.Count }, xlsx);
            });

            private async Task SetClipboardAsync(string text)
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
