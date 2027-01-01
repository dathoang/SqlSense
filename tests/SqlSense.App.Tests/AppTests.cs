using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SqlSense.App.Data;
using SqlSense.App.Editor;
using SqlSense.App.Views;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(SqlSense.App.Tests.TestAppBuilder))]

namespace SqlSense.App.Tests
{
    public static class TestAppBuilder
    {
        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<SqlSense.App.App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }

    public class EditorTests
    {
        private static readonly string Missing = TestPaths.Missing;

        /// <summary>An editor in a shown window, on the shared test database; the caret is where the | is.</summary>
        private static SqlEditor Editor(string text, bool schema = true)
        {
            var state = AppState.Load(Missing, Missing);
            var database = schema ? SqlSense.Core.Tests.TestSchema.Create() : null;
            var editor = new SqlEditor(state, _ => database);
            new Window { Content = editor, Width = 800, Height = 500 }.Show();
            var caret = text.IndexOf('|');
            editor.Text = text.Replace("|", "");
            editor.CaretOffset = caret < 0 ? editor.Text.Length : caret;
            return editor;
        }

        private static List<string> Labels(SqlEditor editor) => editor.OpenSuggestions?.Select(s => s.Text).ToList() ?? new List<string>();

        [AvaloniaFact]
        public void Suggestions_come_ranked_by_the_engine_and_insert_on_accept()
        {
            var editor = Editor("SELECT * FROM Cust|");
            editor.ShowSuggestions(true);
            Assert.Equal("dbo.Customers", Labels(editor)[0]);
            editor.AcceptSelected();
            Assert.StartsWith("SELECT * FROM dbo.Customers", editor.Text);
            Assert.Null(editor.OpenSuggestions);
        }

        [AvaloniaFact]
        public void They_work_without_a_database()
        {
            var editor = Editor("SEL|", schema: false);
            editor.ShowSuggestions(true);
            Assert.Equal("SELECT", Labels(editor)[0]);
        }

        /// <summary>An editor with "SEL" typed, and the window it is shown in.</summary>
        private static (Window Window, SqlEditor Editor) Shown()
        {
            var editor = new SqlEditor(AppState.Load(Missing, Missing), _ => null);
            var window = new Window { Content = editor, Width = 800, Height = 500 };
            window.Show();
            editor.Text = "SEL";
            editor.CaretOffset = 3;
            return (window, editor);
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task The_self_check_waits_for_the_list_and_leaves_it_open()
        {
            var (window, editor) = Shown();
            var (count, first, list) = await SelfCheck.SuggestionsAsync(window, editor, null);
            Assert.Equal((1, "SELECT", "shown"), (count, first, list));
            Assert.NotNull(editor.OpenSuggestions);
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task The_self_check_tells_a_list_closed_by_a_lost_focus_from_an_empty_one()
        {
            // The window stops being the one in front each time the list is open, which closes it (as it should). The
            // headless platform never says so itself, so its "deactivated" callback (not public) is called here.
            var (window, editor) = Shown();
            var platform = window.PlatformImpl;
            var callback = platform.GetType().GetProperty("Deactivated");
            Assert.True(callback != null, "Avalonia.Headless no longer has a Deactivated property on its window: this test needs another way to take the focus away.");
            var deactivated = (Action)callback.GetValue(platform);
            var stealing = true;
            void Steal()
            {
                if (!stealing) return;
                if (editor.OpenSuggestions != null) deactivated();
                Dispatcher.UIThread.Post(Steal, DispatcherPriority.Background);
            }
            Dispatcher.UIThread.Post(Steal, DispatcherPriority.Background);
            int count;
            string first, list;
            try { (count, first, list) = await SelfCheck.SuggestionsAsync(window, editor, null); }
            finally { stealing = false; }
            // What the engine offered is still reported: the list was not empty, it was closed.
            Assert.Equal((1, "SELECT", "lostfocus"), (count, first, list));
            Assert.Null(editor.OpenSuggestions);

            editor.Text = "zzzz";
            editor.CaretOffset = 4;
            Assert.Equal((0, null, "empty"), await SelfCheck.SuggestionsAsync(window, editor, null));
        }

        [AvaloniaFact]
        public void Typing_narrows_the_open_list()
        {
            var editor = Editor("SELECT * FROM |");
            editor.ShowSuggestions(true);
            var all = Labels(editor).Count;
            Assert.True(all > 3);
            editor.Document.Insert(editor.CaretOffset, "Cust");
            Dispatcher.UIThread.RunJobs();
            Assert.InRange(Labels(editor).Count, 1, all - 1);
            Assert.Equal("dbo.Customers", Labels(editor)[0]);
        }

        [AvaloniaFact]
        public void A_list_that_gets_shorter_than_its_selection_keeps_working()
        {
            var editor = Editor("SELECT * FROM |");
            editor.ShowSuggestions(true);
            Dispatcher.UIThread.RunJobs();
            // The real list box, not only the data behind it: the crash this guards against lived between the two.
            Assert.NotNull(editor.ShownSuggestions);
            var all = editor.ShownSuggestions.Count;
            editor.SelectSuggestion(all - 1);
            Dispatcher.UIThread.RunJobs();

            editor.Document.Insert(editor.CaretOffset, "Cust");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Labels(editor), editor.ShownSuggestions);
            Assert.InRange(editor.ShownSuggestions.Count, 1, all - 1);
            Assert.Equal("dbo.Customers", editor.ShownSuggestions[0]);
            editor.AcceptSelected();
            Assert.StartsWith("SELECT * FROM dbo.Customers", editor.Text);
        }

        [AvaloniaFact]
        public void A_bracket_the_editor_closed_is_not_doubled()
        {
            var editor = Editor("SELECT * FROM [Cust|]");
            editor.ShowSuggestions(true);
            Assert.NotEmpty(Labels(editor));
            editor.AcceptSelected();
            Assert.DoesNotContain("]]", editor.Text);
        }

        [AvaloniaFact]
        public void Format_is_one_undo_step()
        {
            var editor = Editor("select a,b from t where x=1");
            editor.Format();
            Assert.Equal("SELECT a,\n       b\nFROM t\nWHERE x = 1", editor.Text);
            editor.Undo();
            Assert.Equal("select a,b from t where x=1", editor.Text);
        }

        [AvaloniaFact]
        public void A_crlf_script_stays_crlf()
        {
            var editor = Editor("select a,b\r\nfrom t where x=1");
            editor.Format();
            Assert.Equal("SELECT a,\r\n       b\r\nFROM t\r\nWHERE x = 1", editor.Text);
        }

        [AvaloniaFact]
        public void Format_leaves_unfinished_sql_alone_and_says_why()
        {
            var editor = Editor("select 'abc from t");
            string status = null;
            editor.Status += s => status = s;
            editor.Format();
            Assert.Equal("select 'abc from t", editor.Text);
            Assert.NotNull(status);
        }
    }

    public class EditorActionTests
    {
        private static readonly string Missing = TestPaths.Missing;

        private static SqlEditor Editor(string text)
        {
            var database = SqlSense.Core.Tests.TestSchema.Create();
            var editor = new SqlEditor(AppState.Load(Missing, Missing), _ => database);
            new Window { Content = editor, Width = 800, Height = 500 }.Show();
            var caret = text.IndexOf('|');
            editor.Text = text.Replace("|", "");
            editor.CaretOffset = caret < 0 ? editor.Text.Length : caret;
            return editor;
        }

        [AvaloniaFact]
        public void A_star_expands_to_the_columns()
        {
            var editor = Editor("SELECT *| FROM dbo.Customers");
            Assert.True(editor.ExpandWildcard(false));
            Assert.Equal("SELECT CustomerID,\n       Name,\n       Email FROM dbo.Customers", editor.Text);
            editor.Undo();
            Assert.Equal("SELECT * FROM dbo.Customers", editor.Text);

            // From the menu the caret may be anywhere on the line; a * that is a multiplication is passed over.
            editor = Editor("SELECT 2 * 3, c.* FROM dbo.Customers c|");
            Assert.True(editor.ExpandWildcard(true));
            Assert.StartsWith("SELECT 2 * 3, c.CustomerID,", editor.Text);

            editor = Editor("SELECT 2 * 3|");
            Assert.False(editor.ExpandWildcard(true));
            Assert.Equal("SELECT 2 * 3", editor.Text);
        }

        [AvaloniaFact]
        public void An_insert_column_is_paired_with_its_values()
        {
            var editor = Editor("INSERT INTO dbo.Customers (Na|me, Email) VALUES ('a', 'b'), ('c', 'd')");
            var text = editor.Text;
            Assert.Equal(new[] { "Name", "'a'", "'c'" }, editor.HighlightedPairs.Select(r => text.Substring(r.Start, r.Length)));
            editor.CaretOffset = 0;
            Assert.Empty(editor.HighlightedPairs);
        }

        [AvaloniaFact]
        public void Picking_an_object_after_alter_scripts_its_definition()
        {
            var editor = Editor("ALTER PROCEDURE usp_Get|");
            string asked = null;
            editor.LoadDefinition = (obj, offset) =>
            {
                asked = obj.QualifiedName;
                return Task.FromResult("-- header\r\ncreate procedure dbo.usp_GetOrders as\r\nselect 1\r\n");
            };
            editor.ShowSuggestions(true);
            editor.AcceptSelected();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("dbo.usp_GetOrders", asked);
            Assert.Equal("-- header\nalter procedure dbo.usp_GetOrders as\nselect 1", editor.Text);
            Assert.Equal(0, editor.CaretOffset);
            editor.Undo();
            Assert.Equal("ALTER PROCEDURE dbo.usp_GetOrders", editor.Text);
        }

        [AvaloniaFact]
        public void A_definition_that_arrives_after_more_typing_is_dropped()
        {
            var editor = Editor("ALTER PROCEDURE usp_Get|");
            var loading = new TaskCompletionSource<string>();
            editor.LoadDefinition = (obj, offset) => loading.Task;
            string status = null;
            editor.Status += s => status = s;
            editor.ShowSuggestions(true);
            editor.AcceptSelected();
            editor.Document.Insert(editor.CaretOffset, " AS");
            loading.SetResult("CREATE PROCEDURE dbo.usp_GetOrders AS SELECT 1");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("ALTER PROCEDURE dbo.usp_GetOrders AS", editor.Text);
            Assert.Contains("not inserted", status);

            // An object without a readable definition leaves the name and says why.
            editor = Editor("ALTER PROCEDURE usp_Get|");
            editor.LoadDefinition = (obj, offset) => Task.FromResult<string>(null);
            editor.Status += s => status = s;
            editor.ShowSuggestions(true);
            editor.AcceptSelected();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("ALTER PROCEDURE dbo.usp_GetOrders", editor.Text);
            Assert.Contains("no readable definition", status);
        }
    }

    public class BrowserTests
    {
        [AvaloniaFact]
        public void Objects_are_listed_filtered_and_described()
        {
            var database = SqlSense.Core.Tests.TestSchema.Create();
            var current = database;
            var browser = new ObjectBrowser(() => current);
            new Window { Content = browser, Width = 300, Height = 500 }.Show();
            browser.Refresh();
            var all = browser.Shown.Count;
            Assert.True(all > 4);
            Assert.Equal(browser.Shown.OrderBy(o => o.QualifiedName, StringComparer.OrdinalIgnoreCase).Select(o => o.QualifiedName), browser.Shown.Select(o => o.QualifiedName));

            browser.Filter = "custom";
            Assert.Equal(new[] { "dbo.ActiveCustomers", "dbo.Customers" }, browser.Shown.Where(o => o.Kind != SqlSense.Core.Schema.DbObjectKind.Trigger).Select(o => o.QualifiedName));
            browser.Select(1);
            Assert.Equal("dbo.Customers", browser.Selected.QualifiedName);
            Assert.Contains("CustomerID (int, not null, identity)", browser.Details);

            string inserted = null;
            browser.InsertName += name => inserted = name;
            browser.Insert();
            Assert.Equal("dbo.Customers", inserted);

            // Another database (the tab in front changed, or a load finished) replaces the list.
            current = null;
            browser.Refresh();
            Assert.Empty(browser.Shown);
            Assert.Empty(browser.Details);
        }

        [AvaloniaFact]
        public void The_window_opens_with_the_object_list_and_hides_it()
        {
            var missing = Path.Combine(Path.GetTempPath(), "sqlsense-app-tests-" + Guid.NewGuid().ToString("N"), "none.json");
            var window = new MainWindow(AppState.Load(missing, missing), Array.Empty<string>());
            window.Show();
            Assert.True(window.ObjectsVisible);
            window.ShowObjects(false);
            Assert.False(window.ObjectsVisible);

            // An object listed from the database a USE switched to is opened with that USE.
            Assert.Equal("USE Sales\nGO\nSELECT 1", MainWindow.InDatabase("SELECT 1", "Sales", window.Active));
            Assert.Equal("SELECT 1", MainWindow.InDatabase("SELECT 1", null, window.Active));

            // No connection: nothing to colour, and it says so instead of writing a rule for nothing.
            window.SetColor(false, 0xFFE81123, false);
            Assert.Null(window.StatusBackground);
            Assert.False(Directory.Exists(Path.GetDirectoryName(missing)));
            window.CloseWithoutAsking();
        }
    }

    public class ResultTests
    {
        private static ResultSet Sample()
        {
            var set = new ResultSet { Columns = new[] { "Id", "Name", "Placed" }, RightAlign = new[] { true, false, false }, Types = new[] { "int", "nvarchar", "datetime" } };
            set.Rows.Add(new object[] { 2, "b,\"x\"", new DateTime(2026, 3, 4, 5, 6, 7) });
            set.Rows.Add(new object[] { 10, DBNull.Value, DBNull.Value });
            set.Rows.Add(new object[] { 1, "O'Brien", new DateTime(2026, 1, 2) });
            set.Total = 3;
            return set;
        }

        [Fact]
        public void Rows_sort_by_value_with_nulls_first()
        {
            var set = Sample();
            Assert.Equal(new object[] { 1, 2, 10 }, ResultExport.Sort(set.Rows, 0, false).Select(r => r[0]));
            Assert.Equal(new object[] { 10, 2, 1 }, ResultExport.Sort(set.Rows, 0, true).Select(r => r[0]));
            Assert.Equal(new object[] { 10, 2, 1 }, ResultExport.Sort(set.Rows, 1, false).Select(r => r[0]));
            Assert.Equal(new object[] { 10, 1, 2 }, ResultExport.Sort(set.Rows, 2, false).Select(r => r[0]));
            // Binary values of different lengths (a sid column) order byte by byte, the shorter first on a tie.
            var binary = new List<object[]> { new object[] { new byte[] { 1, 2 } }, new object[] { new byte[] { 1 } }, new object[] { new byte[] { 0, 9, 9 } } };
            Assert.Equal(new[] { 3, 1, 2 }, ResultExport.Sort(binary, 0, false).Select(r => ((byte[])r[0]).Length));
            // Values of different types in one column (sql_variant) still order, by their text.
            var mixed = new List<object[]> { new object[] { "b" }, new object[] { 1 }, new object[] { 2.5 } };
            Assert.Equal(new object[] { 1, 2.5, "b" }, ResultExport.Sort(mixed, 0, false).Select(r => r[0]));
        }

        [AvaloniaFact]
        public void A_header_click_sorts_then_reverses_then_restores()
        {
            var results = new ResultsView();
            var window = new Window { Content = results, Width = 600, Height = 300 };
            window.Show();
            var set = Sample();
            results.AddResult(set);
            Dispatcher.UIThread.RunJobs();
            var view = results.ViewAt(0);

            // A real click on the header, through the grid's own sorting event.
            var header = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(view.Grid)
                .OfType<Avalonia.Controls.DataGridColumnHeader>().First(h => (h.Content as string) == "Id");
            var point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), window).Value;
            void Click()
            {
                window.MouseDown(point, Avalonia.Input.MouseButton.Left);
                window.MouseUp(point, Avalonia.Input.MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            Click();
            Assert.Equal(new object[] { 1, 2, 10 }, view.Rows.Select(r => r[0]));
            Assert.Equal("Id  ▲", view.Grid.Columns[0].Header);
            Assert.Same(view.Rows, view.Grid.ItemsSource);
            Click();
            Assert.Equal(new object[] { 10, 2, 1 }, view.Rows.Select(r => r[0]));
            Assert.Equal("Id  ▼", view.Grid.Columns[0].Header);
            Click();
            Assert.Same(set.Rows, view.Rows);
            Assert.Equal("Id", view.Grid.Columns[0].Header);

            view.SortBy(1);
            view.SortBy(0);
            Assert.Equal("Name", view.Grid.Columns[1].Header);
            Assert.Equal(new object[] { 1, 2, 10 }, view.Rows.Select(r => r[0]));
        }

        [Fact]
        public void Results_export_as_csv_insert_script_and_excel()
        {
            var set = Sample();
            Assert.Equal("Id,Name,Placed\r\n2,\"b,\"\"x\"\"\",2026-03-04 05:06:07\r\n10,,\r\n1,O'Brien,2026-01-02\r\n", ResultExport.Csv(set, set.Rows));

            // A file keeps every digit of the seconds; a cell shows milliseconds.
            var precise = new ResultSet { Columns = new[] { "At" }, RightAlign = new[] { false } };
            precise.Rows.Add(new object[] { new DateTime(2026, 1, 1, 10, 0, 0).AddTicks(4567) });
            precise.Rows.Add(new object[] { new DateTime(2026, 1, 1, 10, 0, 0) });
            Assert.Equal("At\r\n2026-01-01 10:00:00.0004567\r\n2026-01-01 10:00:00\r\n", ResultExport.Csv(precise, precise.Rows));

            var script = ResultExport.InsertScript(set, set.Rows.Skip(1).ToList(), "SELECT 1;\nSELECT * FROM sales.Orders o WHERE o.Id > 0", 1);
            Assert.Contains("INSERT INTO [sales].[Orders] ([Id], [Name], [Placed])", script);
            Assert.Contains("(10, NULL, NULL)", script);
            Assert.Contains("(1, N'O''Brien', '2026-01-02T00:00:00.000')", script);

            var path = Path.Combine(Path.GetTempPath(), "sqlsense-app-tests-" + Guid.NewGuid().ToString("N") + ".xlsx");
            try
            {
                ResultExport.SaveXlsx(path, set, set.Rows);
                using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
                using (var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml").Open()))
                {
                    var sheet = reader.ReadToEnd();
                    Assert.Contains("O'Brien", sheet);
                    Assert.Contains("<v>10</v>", sheet);
                }
                ResultExport.SaveCsv(path, set, set.Rows);
                Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(path).Take(3));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Values_read_as_in_ssms()
        {
            Assert.Equal("NULL", ValueText.Format(DBNull.Value));
            Assert.Equal("2026-03-04", ValueText.Format(new DateTime(2026, 3, 4)));
            Assert.Equal("2026-03-04 05:06:07", ValueText.Format(new DateTime(2026, 3, 4, 5, 6, 7)));
            Assert.Equal("1.50", ValueText.Format(1.50m));
            Assert.Equal("1", ValueText.Format(true));
            Assert.Equal("0x0AFF", ValueText.Format(new byte[] { 10, 255 }));
            Assert.Equal("a b", ValueText.ForCell("a\r\nb"));
            Assert.Equal(301, ValueText.ForCell(new string('x', 5000)).Length);
        }

        [Fact]
        public void Copied_rows_paste_into_a_spreadsheet()
        {
            var set = new ResultSet { Columns = new[] { "Id", "Note" }, RightAlign = new[] { true, false } };
            set.Rows.Add(new object[] { 1, "a\tb\nc" });
            set.Rows.Add(new object[] { 2, DBNull.Value });
            Assert.Equal("Id\tNote\n1\ta b c\n2\t\n", ResultsView.CopyText(set, set.Rows, headers: true));
            Assert.Equal("2\t\n", ResultsView.CopyText(set, set.Rows.Skip(1), headers: false));
        }

        [Fact]
        public void A_run_without_a_connection_says_so_instead_of_throwing()
        {
            using (var session = new QuerySession())
            {
                var messages = new List<string>();
                var outcome = session.Run("SELECT 1", 10, _ => { }, (m, error) => messages.Add(m));
                Assert.True(outcome.Failed);
                Assert.Contains("connection", Assert.Single(messages));
            }
        }
    }

    public class AppStateTests
    {
        [Fact]
        public void Settings_and_connections_load_from_their_files()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sqlsense-app-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "c.json"), "{ \"default\": \"dev\", \"connections\": { \"dev\": \"Server=s1;Database=Shop;User Id=a;Password=b\" } }");
                File.WriteAllText(Path.Combine(dir, "s.json"), "{ // comments are fine\n \"app\": { \"maxRows\": 5 }, \"sqlSense\": { \"general\": { \"folding\": false } } }");
                var state = AppState.Load(Path.Combine(dir, "c.json"), Path.Combine(dir, "s.json"));
                Assert.Null(state.LoadWarning);
                Assert.Equal(5, state.MaxRows);
                Assert.False(SqlSense.Settings.SqlSenseSettings.Current.Folding);
                Assert.Equal("dev", state.DefaultConnectionName);
                Assert.Equal("Other", state.Resolve("dev", "Other").Database);

                // A password saved in the file by an earlier version moves to the keyring (in the background, once
                // the window is up; here by hand).
                Assert.True(state.HasPasswordsInFile);
                Assert.Contains("Moved 1 password", AppState.MovePasswordsToKeyring(Path.Combine(dir, "c.json")));
                Assert.True(state.ReloadConnections());
                Assert.False(state.HasPasswordsInFile);
                Assert.DoesNotContain("Password=b", File.ReadAllText(Path.Combine(dir, "c.json")));
                Assert.Contains("${keyring:dev}", File.ReadAllText(Path.Combine(dir, "c.json")));
                Assert.Equal("b", FakeKeyring.Instance.Secrets["dev"]);
                Assert.Equal("b", new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(state.Resolve("dev").ConnectionString).Password);

                // Without a keyring it stays in the file, still works, and the user is told.
                File.WriteAllText(Path.Combine(dir, "c.json"), "{ \"connections\": { \"qa\": \"Server=s2;User Id=a;Password=c\" } }");
                FakeKeyring.Instance.Broken = "no keyring service is running";
                state = AppState.Load(Path.Combine(dir, "c.json"), Path.Combine(dir, "s.json"));
                Assert.Contains("no keyring service is running", AppState.MovePasswordsToKeyring(Path.Combine(dir, "c.json")));
                Assert.Contains("Password=c", File.ReadAllText(Path.Combine(dir, "c.json")));
                Assert.Equal("c", new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(state.Resolve("qa").ConnectionString).Password);
                FakeKeyring.Instance.Broken = null;
                Assert.Null(state.Resolve("nope"));

                // One change is applied to the file as it is now: a connection added elsewhere meanwhile is kept.
                File.WriteAllText(Path.Combine(dir, "c.json"), "{ \"connections\": { \"qa\": \"Server=s2;Integrated Security=true\", \"elsewhere\": \"Server=s3;Integrated Security=true\" } }");
                state.UpdateConnections(store => store.Connections["mine"] = "Server=s4;Integrated Security=true");
                Assert.Equal(new[] { "elsewhere", "mine", "qa" }, state.ConnectionNames);

                // Colours by server and database, kept in a file next to the connections.
                Assert.Null(state.ColorFor("s2", "Shop"));
                state.SetColor("s2", null, 0xFFE81123);
                state.SetColor("s2", "Shop", 0xFF16C60C);
                Assert.Equal(0xFFE81123, state.ColorFor("S2", "Other"));
                Assert.Equal(0xFF16C60C, state.ColorFor("s2", "shop"));
                Assert.Null(state.ColorFor("s3", "Shop"));
                Assert.Contains("s2 = Red", File.ReadAllText(state.ColorsPath));
                state.SetColor("s2", "Shop", null);
                Assert.Null(state.ColorFor("s2", "Shop"));
                state.SetColor("s2", "Shop", null, remove: true);
                Assert.Equal(0xFFE81123, AppState.Load(Path.Combine(dir, "c.json"), Path.Combine(dir, "s.json")).ColorFor("s2", "Shop"));
                Assert.StartsWith("#", File.ReadAllText(state.ColorsPath));

                // Settings of the wrong shape are ignored, not a crash at start-up.
                File.WriteAllText(Path.Combine(dir, "s.json"), "{ \"app\": 5, \"sqlSense\": \"x\" }");
                state = AppState.Load(Path.Combine(dir, "c.json"), Path.Combine(dir, "s.json"));
                Assert.Equal(100_000, state.MaxRows);
                File.WriteAllText(Path.Combine(dir, "s.json"), "[]");
                Assert.NotNull(AppState.Load(Path.Combine(dir, "c.json"), Path.Combine(dir, "s.json")).LoadWarning);

                File.WriteAllText(Path.Combine(dir, "c.json"), "{ broken");
                state = AppState.Load(Path.Combine(dir, "c.json"), Path.Combine(dir, "s.json"));
                Assert.NotNull(state.LoadWarning);
                Assert.Empty(state.ConnectionNames);
            }
            finally
            {
                Directory.Delete(dir, true);
                FakeKeyring.Instance.Broken = null;
                SqlSense.Settings.SqlSenseSettings.Update(null);
            }
        }
    }
}
