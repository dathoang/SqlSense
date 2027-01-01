using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        private static readonly string Missing = Path.Combine(Path.GetTempPath(), "sqlsense-app-tests-no-such-file.json");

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

    public class ResultTests
    {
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
