using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SqlSense.App.Data;
using SqlSense.App.Views;
using Xunit;

namespace SqlSense.App.Tests
{
    /// <summary>The results grid: filtering, ordering by several columns, one cell's value, every result in one workbook.</summary>
    public class ResultsGridTests
    {
        private static ResultSet People()
        {
            var set = new ResultSet { Columns = new[] { "Id", "Name", "City" }, RightAlign = new[] { true, false, false }, Types = new[] { "int", "nvarchar", "nvarchar" } };
            set.Rows.Add(new object[] { 1, "Ann", "Hanoi" });
            set.Rows.Add(new object[] { 2, "Bob", "Hue" });
            set.Rows.Add(new object[] { 3, "Chi", "Hanoi" });
            set.Rows.Add(new object[] { 4, "ann", DBNull.Value });
            set.Rows.Add(new object[] { 5, "Dan", "Hue" });
            set.Total = 5;
            return set;
        }

        private static (ResultsView Results, Window Window) Shown(params ResultSet[] sets)
        {
            var results = new ResultsView();
            var window = new Window { Content = results, Width = 700, Height = 400 };
            window.Show();
            foreach (var set in sets) results.AddResult(set);
            Dispatcher.UIThread.RunJobs();
            return (results, window);
        }

        private static object[] Ids(IEnumerable<object[]> rows) => rows.Select(r => r[0]).ToArray();

        [Fact]
        public void A_filter_keeps_rows_with_the_text_in_any_cell_as_shown()
        {
            var set = People();
            set.Rows.Add(new object[] { 6, new string('x', 400) + "needle", new DateTime(2026, 3, 4) });
            Assert.Equal(new object[] { 1, 3, 4, 5 }, Ids(ResultExport.Filter(set.Rows, "AN")));
            Assert.Equal(new object[] { 1, 4 }, Ids(ResultExport.Filter(set.Rows, "ANN")));
            Assert.Equal(new object[] { 2, 5 }, Ids(ResultExport.Filter(set.Rows, "hue")));
            // Numbers and dates match by the text of their cell, NULL by the word shown for it.
            Assert.Equal(new object[] { 5 }, Ids(ResultExport.Filter(set.Rows, "5")));
            Assert.Equal(new object[] { 6 }, Ids(ResultExport.Filter(set.Rows, "2026-03")));
            Assert.Equal(new object[] { 4 }, Ids(ResultExport.Filter(set.Rows, "null")));
            // Only what the cell shows counts: text past the cut of a long value doesn't.
            Assert.Empty(ResultExport.Filter(set.Rows, "needle"));
            Assert.Equal(new object[] { 6 }, Ids(ResultExport.Filter(set.Rows, "xxx")));
            Assert.Empty(ResultExport.Filter(set.Rows, "zzz"));
            // A search that is no longer wanted gives up.
            var many = Enumerable.Range(0, 5000).Select(i => new object[] { i }).ToList();
            Assert.Null(ResultExport.Filter(many, "1", () => true));
        }

        [Fact]
        public void Rows_sort_by_several_columns()
        {
            var set = People();
            // City (NULL first), then name descending; equal rows keep the server's order.
            var rows = ResultExport.Sort(set.Rows, new[] { new SortKey(2, false), new SortKey(1, true) });
            Assert.Equal(new object[] { 4, 3, 1, 5, 2 }, Ids(rows));
            rows = ResultExport.Sort(set.Rows, new[] { new SortKey(2, true), new SortKey(0, true) });
            Assert.Equal(new object[] { 5, 2, 3, 1, 4 }, Ids(rows));
            // "Ann" and "ann" are equal: the second key decides.
            rows = ResultExport.Sort(set.Rows, new[] { new SortKey(1, false), new SortKey(0, true) });
            Assert.Equal(new object[] { 4, 1, 2, 3, 5 }, Ids(rows));
            Assert.Same(set.Rows, ResultExport.Sort(set.Rows, new SortKey[0]));
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task A_filter_composes_with_the_order()
        {
            var set = People();
            var (results, window) = Shown(set);
            var view = results.ViewAt(0);
            var tab = (TabItem)results.Items[0];
            Assert.Equal("Result 1  (5)", tab.Header);
            Assert.False(view.FilterVisible);

            // Order first, then filter: the rows kept stay in that order.
            view.SortBy(0);
            view.SortBy(0);
            await view.SetFilter("an");
            Assert.Equal(new object[] { 5, 4, 3, 1 }, Ids(view.Rows));
            Assert.Same(view.Rows, view.Grid.ItemsSource);
            Assert.Equal("Result 1  (4 / 5)", tab.Header);
            Assert.Equal("Id  ▼", view.Grid.Columns[0].Header);

            // A new order applies to the rows the filter kept, and a new filter keeps the order.
            view.SortBy(1);
            Assert.Equal(new object[] { 1, 4, 3, 5 }, Ids(view.Rows));
            await view.SetFilter("HANOI");
            Assert.Equal(new object[] { 1, 3 }, Ids(view.Rows));
            Assert.Equal("Result 1  (2 / 5)", tab.Header);
            Assert.Equal("Name  ▲", view.Grid.Columns[1].Header);

            // Select all and the exports take the rows shown.
            view.Grid.SelectAll();
            Assert.Equal(2, view.Grid.SelectedItems.Count);
            Assert.Equal(new object[] { 1, 3 }, Ids(results.AllShown()[0].Rows));

            // Nothing found is a state too, not an error.
            await view.SetFilter("no such text");
            Assert.Empty(view.Rows);
            Assert.Equal("Result 1  (0 / 5)", tab.Header);

            // Without the filter every row is back, still ordered; without the order too, the server's rows as they came.
            view.HideFilter();
            await view.SetFilter("");
            Assert.Equal(new object[] { 1, 4, 2, 3, 5 }, Ids(view.Rows));
            Assert.Equal("Result 1  (5)", tab.Header);
            view.SortBy(1);
            view.SortBy(1);
            Assert.Same(set.Rows, view.Rows);
            await view.SetFilter("hue");
            Assert.Equal(new object[] { 2, 5 }, Ids(view.Rows));
            view.HideFilter();
            Assert.Same(set.Rows, view.Rows);
            Assert.Equal("", view.Filter);
            window.Close();
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task The_filter_box_opens_with_ctrl_f_and_esc_takes_it_away()
        {
            var (results, window) = Shown(People());
            var view = results.ViewAt(0);
            view.Grid.Focus();
            window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.FilterVisible);
            var box = view.Content.GetVisualDescendants().OfType<TextBox>().First();
            Assert.True(box.IsKeyboardFocusWithin);

            // Typing filters after a short pause, not on every key.
            window.KeyTextInput("hue");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(5, view.Rows.Count);
            for (var i = 0; i < 100 && view.Rows.Count != 2; i++)
            {
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(new object[] { 2, 5 }, Ids(view.Rows));
            Assert.Equal("hue", view.Filter);

            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.FilterVisible);
            Assert.Equal(5, view.Rows.Count);
            Assert.Equal("", box.Text);
            Assert.True(view.Grid.IsKeyboardFocusWithin);
            window.Close();
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task A_large_result_filters_off_the_ui_thread_and_the_latest_filter_wins()
        {
            var set = new ResultSet { Columns = Enumerable.Range(0, 20).Select(i => "C" + i).ToArray(), RightAlign = new bool[20], Types = new string[20] };
            for (var r = 0; r < 100_000; r++)
            {
                var row = new object[20];
                for (var c = 0; c < 20; c++) row[c] = c % 2 == 0 ? (object)(r * 20 + c) : "row " + r + " col " + c;
                set.Rows.Add(row);
            }
            set.Total = set.Rows.Count;
            var (results, window) = Shown(set);
            var view = results.ViewAt(0);

            // The first search is overtaken before it ends: its rows never show.
            var first = view.SetFilter("col");
            Assert.False(first.IsCompleted);
            Assert.Same(set.Rows, view.Rows);
            var second = view.SetFilter("row 99999 ");
            await first;
            await second;
            Assert.Equal("row 99999 ", view.Filter);
            Assert.Equal(new object[] { 99999 * 20 }, Ids(view.Rows));
            Assert.Equal("Result 1  (1 / 100,000)", ((TabItem)results.Items[0]).Header);

            // An order asked for while a search runs is the order its rows get.
            var third = view.SetFilter("row 9999");
            view.SortBy(0);
            view.SortBy(0);
            await third;
            Assert.Equal(11, view.Rows.Count);
            Assert.Equal(99999 * 20, view.Rows[0][0]);
            Assert.Equal(9999 * 20, view.Rows[10][0]);
            window.Close();
        }

        [AvaloniaFact]
        public void Shift_click_adds_a_column_to_the_order()
        {
            var set = People();
            var (results, window) = Shown(set);
            var view = results.ViewAt(0);
            void Click(string column, bool shift)
            {
                var header = view.Grid.GetVisualDescendants().OfType<DataGridColumnHeader>().First(h => ((h.Content as string) ?? "").StartsWith(column, StringComparison.Ordinal));
                var point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window).Value;
                var modifiers = shift ? RawInputModifiers.Shift : RawInputModifiers.None;
                window.MouseDown(point, MouseButton.Left, modifiers);
                window.MouseUp(point, MouseButton.Left, modifiers);
                Dispatcher.UIThread.RunJobs();
            }
            string[] Headers() => view.Grid.Columns.Select(c => (string)c.Header).ToArray();

            // Real clicks: City, then Shift on Name twice (ascending, then descending).
            Click("City", false);
            Assert.Equal(new[] { "Id", "Name", "City  ▲" }, Headers());
            Click("Name", true);
            Assert.Equal(new[] { "Id", "Name  ▲2", "City  ▲1" }, Headers());
            Assert.Equal(new object[] { 4, 1, 3, 2, 5 }, Ids(view.Rows));
            Click("Name", true);
            Assert.Equal(new[] { "Id", "Name  ▼2", "City  ▲1" }, Headers());
            Assert.Equal(new object[] { 4, 3, 1, 5, 2 }, Ids(view.Rows));
            Assert.Same(view.Rows, view.Grid.ItemsSource);

            // A third key, then the first one reversed: positions stay.
            view.SortBy(0, add: true);
            view.SortBy(2, add: true);
            Assert.Equal(new[] { "Id  ▲3", "Name  ▼2", "City  ▼1" }, Headers());
            Assert.Equal(new object[] { 5, 2, 3, 1, 4 }, Ids(view.Rows));

            // Shift on a descending column takes it out; the others move up, and one alone reads as before.
            view.SortBy(2, add: true);
            Assert.Equal(new[] { "Id  ▲2", "Name  ▼1", "City" }, Headers());
            Assert.Equal(new object[] { 5, 3, 2, 1, 4 }, Ids(view.Rows));
            view.SortBy(0, add: true);
            view.SortBy(0, add: true);
            Assert.Equal(new[] { "Id", "Name  ▼", "City" }, Headers());

            // A plain click starts over with that column alone, and cycles as it always did.
            view.SortBy(1, add: true);
            Assert.Same(set.Rows, view.Rows);
            view.SortBy(2, add: true);
            view.SortBy(0, add: true);
            Click("Id", false);
            Assert.Equal(new[] { "Id  ▲", "Name", "City" }, Headers());
            Click("Id", false);
            Assert.Equal(new[] { "Id  ▼", "Name", "City" }, Headers());
            Assert.Equal(new object[] { 5, 4, 3, 2, 1 }, Ids(view.Rows));
            Click("Id", false);
            Assert.Equal(new[] { "Id", "Name", "City" }, Headers());
            Assert.Same(set.Rows, view.Rows);
            window.Close();
        }

        [AvaloniaFact]
        public void A_cell_copies_and_opens_in_full()
        {
            var set = new ResultSet { Columns = new[] { "Id", "Doc", "Hash", "At" }, RightAlign = new[] { true, false, false, false }, Types = new[] { "int", "nvarchar", "varbinary", "datetime2" } };
            var doc = "{\n  \"text\": \"" + new string('y', 5000) + "\"\n}";
            var hash = Enumerable.Range(0, 100).Select(i => (byte)i).ToArray();
            set.Rows.Add(new object[] { 1, doc, hash, new DateTime(2026, 1, 1, 10, 0, 0).AddTicks(4567) });
            set.Rows.Add(new object[] { 2, DBNull.Value, DBNull.Value, DBNull.Value });
            set.Total = 2;
            var (results, window) = Shown(set);
            var view = results.ViewAt(0);
            var menu = view.Grid.ContextMenu.Items.OfType<MenuItem>().ToDictionary(i => (string)i.Header);

            // No cell yet: nothing to copy.
            Assert.Null(view.PickedCellText);
            Assert.False(menu["Copy cell"].IsEnabled);
            Assert.False(menu["View value…"].IsEnabled);
            Assert.Null(view.ViewValue());

            // The menu opened on a cell: a right click picks the cell under the pointer.
            var cell = view.Grid.GetVisualDescendants().OfType<DataGridCell>()
                .First(c => c.Content is TextBlock t && Equals(t.Tag, 1) && t.DataContext is object[] row && Equals(row[0], 1));
            var point = cell.TranslatePoint(new Point(cell.Bounds.Width - 2, cell.Bounds.Height / 2), window).Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(doc, view.PickedCellText);
            Assert.True(menu["Copy cell"].IsEnabled);
            Assert.True(menu["View value…"].IsEnabled);
            view.Grid.ContextMenu.Close();

            // The whole value, not the 300 characters of the cell; every byte and every digit; NULL is empty.
            Assert.Equal(5016, view.PickedCellText.Length);
            view.PickCell(set.Rows[0], 2);
            Assert.Equal("0x" + Convert.ToHexString(hash), view.PickedCellText);
            view.PickCell(set.Rows[0], 3);
            Assert.Equal("2026-01-01 10:00:00.0004567", view.PickedCellText);
            view.PickCell(set.Rows[0], 0);
            Assert.Equal("1", view.PickedCellText);
            view.PickCell(set.Rows[1], 1);
            Assert.Equal("", view.PickedCellText);

            // The window shows it wrapped, read-only, in the data font.
            var nullWindow = view.ViewValue();
            Assert.Equal("", nullWindow.ShownText);
            nullWindow.Close();
            view.PickCell(set.Rows[0], 1);
            var value = view.ViewValue();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Doc (nvarchar)", value.Title);
            Assert.Equal(doc, value.ShownText);
            Assert.Equal(doc, value.FullText);
            var box = value.GetVisualDescendants().OfType<TextBox>().Single();
            Assert.True(box.IsReadOnly);
            Assert.Equal(Avalonia.Media.TextWrapping.Wrap, box.TextWrapping);
            Assert.Same(Ui.Mono, box.FontFamily);
            value.Close();

            // A cell outside the row is no cell.
            view.PickCell(set.Rows[0], 9);
            Assert.Null(view.PickedCellText);
            window.Close();
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task All_results_save_into_one_workbook_with_the_rows_shown()
        {
            var one = People();
            var two = new ResultSet { Columns = new[] { "Total" }, RightAlign = new[] { true }, Types = new[] { "money" }, Total = 1 };
            two.Rows.Add(new object[] { 12.5m });
            var (results, window) = Shown(one);
            var item = results.ViewAt(0).Grid.ContextMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "Save all results as Excel…");
            Assert.False(item.IsVisible);

            results.AddResult(two);
            results.AddResult(People());
            Dispatcher.UIThread.RunJobs();
            // Filtered and ordered, as on screen.
            await results.ViewAt(0).SetFilter("hue");
            results.ViewAt(0).SortBy(0);
            results.ViewAt(0).SortBy(0);
            Dispatcher.UIThread.RunJobs();
            // The menu decides when it opens.
            var cell = results.ViewAt(0).Grid.GetVisualDescendants().OfType<DataGridCell>().First();
            var point = cell.TranslatePoint(new Point(4, 4), window).Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            Assert.True(item.IsVisible);
            results.ViewAt(0).Grid.ContextMenu.Close();

            var path = Path.Combine(Path.GetTempPath(), "sqlsense-app-tests-" + Guid.NewGuid().ToString("N") + ".xlsx");
            try
            {
                var shown = results.AllShown();
                Assert.Equal(3, shown.Count);
                ResultExport.SaveXlsx(path, shown);
                using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
                {
                    Assert.Equal(3, zip.Entries.Count(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal)));
                    string Read(string name)
                    {
                        using (var reader = new StreamReader(zip.GetEntry(name).Open())) return reader.ReadToEnd();
                    }
                    var workbook = Read("xl/workbook.xml");
                    Assert.Contains("<sheet name=\"Result 1\" sheetId=\"1\"", workbook);
                    Assert.Contains("<sheet name=\"Result 2\" sheetId=\"2\"", workbook);
                    Assert.Contains("<sheet name=\"Result 3\" sheetId=\"3\"", workbook);
                    var first = Read("xl/worksheets/sheet1.xml");
                    Assert.Equal(3, first.Split(new[] { "<row " }, StringSplitOptions.None).Length - 1);
                    Assert.True(first.IndexOf("Dan", StringComparison.Ordinal) < first.IndexOf("Bob", StringComparison.Ordinal));
                    Assert.DoesNotContain("Ann", first);
                    Assert.Contains("<v>12.5</v>", Read("xl/worksheets/sheet2.xml"));
                    Assert.Equal(6, Read("xl/worksheets/sheet3.xml").Split(new[] { "<row " }, StringSplitOptions.None).Length - 1);
                }
            }
            finally
            {
                File.Delete(path);
            }

            // A new run starts without the old results.
            results.Clear();
            Assert.Null(results.ViewAt(0));
            Assert.Empty(results.AllShown());
            window.Close();
        }

        [AvaloniaFact]
        public void Several_selected_rows_are_counted_for_the_result_in_front()
        {
            var (results, window) = Shown(People(), People());
            var status = new List<string>();
            var summary = new List<string>();
            results.Status += status.Add;
            results.SelectionSummaryChanged += summary.Add;
            var first = results.ViewAt(0);
            var second = results.ViewAt(1);

            first.Grid.SelectedItem = first.Rows[0];
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(summary);
            Assert.Equal("", results.SelectionSummary);
            first.Grid.SelectAll();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("5 rows selected", results.SelectionSummary);
            Assert.Equal(new[] { "5 rows selected" }, summary);

            // The summary is about the result in front: another one has its own selection.
            results.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("", results.SelectionSummary);
            second.Grid.SelectedItems.Add(second.Rows[0]);
            second.Grid.SelectedItems.Add(second.Rows[1]);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("2 rows selected", results.SelectionSummary);
            results.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("5 rows selected", results.SelectionSummary);
            results.ShowMessages();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("", results.SelectionSummary);
            results.SelectedIndex = 0;

            // Back to one row: the summary goes, once, and the status line was never written to.
            first.Grid.SelectedItems.Clear();
            first.Grid.SelectedItem = first.Rows[1];
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("", summary.Last());
            var count = summary.Count;
            first.Grid.SelectedItem = first.Rows[2];
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(count, summary.Count);
            Assert.Empty(status);

            // A new run has no selection.
            first.Grid.SelectAll();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("5 rows selected", results.SelectionSummary);
            results.Clear();
            Assert.Equal("", results.SelectionSummary);
            window.Close();
        }

        [AvaloniaFact]
        public void The_status_bar_shows_the_selection_apart_from_messages()
        {
            var missing = TestPaths.Missing;
            var window = new MainWindow(AppState.Load(missing, missing), Array.Empty<string>());
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var tab = window.GetVisualDescendants().OfType<QueryTab>().First();
            tab.ShowResults(true);
            tab.Results.AddResult(People());
            Dispatcher.UIThread.RunJobs();
            var view = tab.Results.ViewAt(0);
            const string message = "Copied an INSERT script of 5 rows.";
            string[] Bar() => window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)
                .Where(t => t == message || (t ?? "").EndsWith("rows selected", StringComparison.Ordinal)).OrderBy(t => t, StringComparer.Ordinal).ToArray();

            view.Grid.SelectAll();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "5 rows selected" }, Bar());
            // A message about something else sits next to the count, and stays when the count goes.
            var copy = view.Grid.ContextMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "Copy as INSERT script");
            copy.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "5 rows selected", message }, Bar());
            view.Grid.SelectedItems.Clear();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { message }, Bar());
            window.CloseWithoutAsking();
        }

        [Fact]
        public void A_failed_export_leaves_the_file_that_was_there()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sqlsense-app-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var path = Path.Combine(dir, "Results.xlsx");
                File.WriteAllText(path, "before");

                // Fails half way: the old file is whole and nothing else is left behind.
                Assert.Throws<InvalidOperationException>(() => ResultExport.WriteFile(path, file =>
                {
                    file.Write(new byte[] { 1, 2, 3 }, 0, 3);
                    throw new InvalidOperationException("disk trouble");
                }));
                Assert.Equal("before", File.ReadAllText(path));
                Assert.Equal(new[] { path }, Directory.GetFileSystemEntries(dir));

                // No results (a new run cleared them): refused before the file is touched.
                Assert.Throws<ArgumentException>(() => ResultExport.SaveXlsx(path, new List<(ResultSet, IReadOnlyList<object[]>)>()));
                Assert.Equal("before", File.ReadAllText(path));
                Assert.Equal(new[] { path }, Directory.GetFileSystemEntries(dir));

                // Success replaces it, and a new file is made the same way.
                var set = People();
                ResultExport.SaveCsv(path, set, set.Rows);
                Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'I', (byte)'d' }, File.ReadAllBytes(path).Take(5));
                ResultExport.SaveXlsx(path, new List<(ResultSet, IReadOnlyList<object[]>)> { (set, set.Rows) });
                using (var zip = System.IO.Compression.ZipFile.OpenRead(path)) Assert.NotNull(zip.GetEntry("xl/worksheets/sheet1.xml"));
                var other = Path.Combine(dir, "New.xlsx");
                ResultExport.SaveXlsx(other, set, set.Rows);
                Assert.Equal(new[] { other, path }, Directory.GetFileSystemEntries(dir).OrderBy(x => x, StringComparer.Ordinal));

                // A folder that isn't there: an error, and still nothing left behind.
                Assert.ThrowsAny<IOException>(() => ResultExport.SaveCsv(Path.Combine(dir, "none", "a.csv"), set, set.Rows));
                Assert.Equal(2, Directory.GetFileSystemEntries(dir).Length);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void A_save_reports_the_rows_written()
        {
            Assert.Equal("Saved 1 row to /tmp/a.xlsx", ResultsView.SavedText("/tmp/a.xlsx", new[] { 1 }, xlsx: true));
            Assert.Equal("Saved 1,048,575 rows to /tmp/a.xlsx", ResultsView.SavedText("/tmp/a.xlsx", new[] { 1048575 }, xlsx: true));
            // A sheet holds 1,048,576 rows, the header among them: more is cut, and said.
            Assert.Equal(1048575, ResultExport.SheetRows(2000000));
            Assert.Equal("Saved the first 1,048,575 of 1,048,576 rows to /tmp/a.xlsx (a sheet holds no more)", ResultsView.SavedText("/tmp/a.xlsx", new[] { 1048576 }, xlsx: true));
            Assert.Equal("Saved 2,000,000 rows to /tmp/a.csv", ResultsView.SavedText("/tmp/a.csv", new[] { 2000000 }, xlsx: false));
            Assert.Equal("Saved 2 results (6 rows) to /tmp/a.xlsx", ResultsView.SavedText("/tmp/a.xlsx", new[] { 5, 1 }, xlsx: true));
            Assert.Equal(
                "Saved 3 results (1,048,581 rows) to /tmp/a.xlsx; Result 2 cut to the first 1,048,575 of 2,000,000 rows (a sheet holds no more)",
                ResultsView.SavedText("/tmp/a.xlsx", new[] { 5, 2000000, 1 }, xlsx: true));
        }

        [AvaloniaFact]
        public void A_very_long_value_is_shown_in_part_and_copied_whole()
        {
            var text = new string('z', ValueWindow.MaxShown + 50);
            // Not shown: laying that much text out is the slow part, and not what is checked here.
            var window = new ValueWindow("Doc", null, text);
            Assert.Equal(200_000, ValueWindow.MaxShown);
            Assert.Equal(ValueWindow.MaxShown, window.ShownText.Length);
            Assert.Equal(text, window.FullText);
            Assert.Contains(Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(window).OfType<TextBlock>(), t => t.Text == "The first 200,000 of 200,050 characters are shown; Copy takes all");
        }
    }
}
