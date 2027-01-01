using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SqlSense.App.Data;
using SqlSense.App.Views;
using SqlSense.Core.Schema;
using Xunit;

namespace SqlSense.App.Tests
{
    /// <summary>
    /// A script made for a query opens on that query's connection, whichever query is in front when it arrives, and
    /// which connection a new query starts on. The connections here sign in with Entra, which the app does not
    /// support: a tab on one has a server and a database to tell it by, and never reaches for a server.
    /// </summary>
    public class ScriptOriginTests
    {
        private const string Connections =
            "{ \"default\": \"dev\", \"connections\": { " +
            "\"dev\": \"Server=devbox;Database=DevDb;Authentication=Active Directory Interactive\", " +
            "\"prod\": \"Server=prodbox;Database=ProdDb;Authentication=Active Directory Interactive\" } }";

        private static MainWindow Window(TempFiles files)
        {
            File.WriteAllText(files.Connections, Connections);
            var window = new MainWindow(files.Load(), Array.Empty<string>());
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Offline(window.Active, "dev", "devbox");
            return window;
        }

        /// <summary>The tab is on that connection, and it is one that is never connected to.</summary>
        private static void Offline(QueryTab tab, string name, string server)
        {
            Assert.Equal(name, tab.ConnectionName);
            Assert.Equal(server, tab.Connection.Server);
            Assert.NotNull(tab.Connection.Unsupported);
        }

        private static QueryTab On(MainWindow window, string name, string server)
        {
            var tab = window.NewTab();
            tab.UseConnection(name);
            Offline(tab, name, server);
            return tab;
        }

        private static readonly DbObject Procedure = new DbObject("dbo", "usp_Report", DbObjectKind.Procedure);

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task A_definition_that_arrives_late_opens_on_the_connection_it_was_asked_from()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var dev = window.Active;
            dev.UseDatabase("Sales");
            dev.Editor.Text = "SELECT 1";
            var prod = On(window, "prod", "prodbox");
            prod.Editor.Text = "SELECT 2";
            window.Select(dev);

            var definition = new TaskCompletionSource<string>();
            dev.DefinitionSource = (obj, database) => definition.Task;
            window.Objects.Refresh();
            var scripting = window.ScriptObjectAsync(Procedure);
            // The production query is in front when the definition comes back.
            window.Select(prod);
            definition.SetResult("CREATE PROCEDURE dbo.usp_Report AS SELECT 1");
            await scripting;

            Assert.Equal(3, window.TabCount);
            var opened = window.Active;
            Assert.NotSame(dev, opened);
            Assert.NotSame(prod, opened);
            Assert.Equal("ALTER PROCEDURE dbo.usp_Report AS SELECT 1", opened.Editor.Text);
            Offline(opened, "dev", "devbox");
            Assert.Equal("Sales", opened.Database);
            Assert.Equal("SELECT 2", prod.Editor.Text);
            window.CloseWithoutAsking();
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task A_script_whose_query_was_closed_meanwhile_opens_without_a_connection_and_says_so()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var dev = window.Active;
            dev.UseDatabase("Sales");
            var prod = On(window, "prod", "prodbox");
            prod.Editor.Text = "SELECT 2";
            window.Select(dev);

            var definition = new TaskCompletionSource<string>();
            dev.DefinitionSource = (obj, database) => definition.Task;
            window.Objects.Refresh();
            var scripting = window.ScriptObjectAsync(Procedure, alter: false);
            window.KeyPressQwerty(Avalonia.Input.PhysicalKey.W, Avalonia.Input.RawInputModifiers.Control);
            window.KeyReleaseQwerty(Avalonia.Input.PhysicalKey.W, Avalonia.Input.RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, window.TabCount);
            Assert.Same(prod, window.Active);
            definition.SetResult("CREATE PROCEDURE dbo.usp_Report AS SELECT 1");
            await scripting;

            Assert.Equal(2, window.TabCount);
            var opened = window.Active;
            Assert.NotSame(prod, opened);
            Assert.Null(opened.ConnectionName);
            Assert.Null(opened.Connection);
            // It names the database it was read from, since no query does any more.
            Assert.Equal("USE Sales\nGO\nCREATE PROCEDURE dbo.usp_Report AS SELECT 1", opened.Editor.Text);
            Assert.Contains(MainWindow.NoConnectionForScript, window.StatusText);
            Assert.Equal("SELECT 2", prod.Editor.Text);
            window.CloseWithoutAsking();
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task A_script_whose_query_moved_to_another_connection_meanwhile_opens_without_one()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var tab = window.Active;
            tab.Editor.Text = "SELECT 1";
            var definition = new TaskCompletionSource<string>();
            tab.DefinitionSource = (obj, database) => definition.Task;
            window.Objects.Refresh();
            var scripting = window.ScriptObjectAsync(Procedure);
            tab.UseConnection("prod");
            definition.SetResult("CREATE PROCEDURE dbo.usp_Report AS SELECT 1");
            await scripting;

            Assert.Equal(2, window.TabCount);
            Assert.Null(window.Active.Connection);
            Assert.StartsWith("USE DevDb\nGO\nALTER PROCEDURE", window.Active.Editor.Text);
            Assert.Contains(MainWindow.NoConnectionForScript, window.StatusText);
            window.CloseWithoutAsking();
        }

        [AvaloniaFact]
        public void An_empty_query_takes_the_script_only_when_it_is_the_one_it_was_made_for()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var dev = window.Active;
            dev.Editor.Text = "SELECT 1";
            var prod = On(window, "prod", "prodbox");

            // Production is in front and empty; the script was made for the development query.
            var opened = window.OpenScript("SELECT 'for dev'", dev);
            Assert.Equal(3, window.TabCount);
            Assert.Same(opened, window.Active);
            Offline(opened, "dev", "devbox");
            Assert.Equal("", prod.Editor.Text);

            // Made for the empty query itself: it goes there, and that query comes to the front.
            window.Select(dev);
            Assert.Same(prod, window.OpenScript("SELECT 'for prod'", prod));
            Assert.Equal(3, window.TabCount);
            Assert.Same(prod, window.Active);
            Assert.Equal("SELECT 'for prod'", prod.Editor.Text);
            window.CloseWithoutAsking();
        }

        /// <summary>
        /// "pool": the text is written on a pool thread, as in the app, and arrives before or after the other query
        /// is picked: both are right. The other two fix the order: "early" within the click, "late" once production
        /// is in front.
        /// </summary>
        [AvaloniaTheory(Timeout = TestLimits.Async)]
        [InlineData("pool")]
        [InlineData("early")]
        [InlineData("late")]
        public async Task An_insert_script_of_results_opens_on_the_connection_of_those_results(string arrives)
        {
            using var files = new TempFiles();
            var window = Window(files);
            var dev = window.Active;
            dev.Editor.Text = "SELECT * FROM dbo.People";
            var prod = On(window, "prod", "prodbox");
            prod.Editor.Text = "SELECT 2";

            var set = new ResultSet { Columns = new[] { "Id", "Name" }, RightAlign = new[] { true, false }, Types = new[] { "int", "nvarchar" }, Total = 1 };
            set.Rows.Add(new object[] { 1, "Ann" });
            window.Select(dev);
            dev.ShowResults(true);
            dev.Results.Script = "SELECT * FROM dbo.People";
            dev.Results.AddResult(set);
            Dispatcher.UIThread.RunJobs();
            var late = new TaskCompletionSource<string>();
            Func<string> write = null;
            if (arrives == "early") dev.Results.ScriptSource = w => Task.FromResult(w());
            else if (arrives == "late")
                dev.Results.ScriptSource = w =>
                {
                    write = w;
                    return late.Task;
                };
            var item = dev.Results.ViewAt(0).Grid.ContextMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "INSERT script in a new query");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(arrives == "early" ? 3 : arrives == "late" ? 2 : window.TabCount, window.TabCount);
            // The script is written in the background; production may well be in front when it is ready.
            window.Select(prod);
            if (arrives == "late") late.SetResult(write());
            for (var i = 0; i < 200 && window.TabCount < 3; i++)
            {
                await Task.Delay(25);
                Dispatcher.UIThread.RunJobs();
            }

            // The new query, whichever one is in front: the script opens in front of what was there when it came.
            var script = Assert.Single(window.Tabs, t => t != dev && t != prod);
            Assert.Contains("INSERT INTO", script.Editor.Text);
            Offline(script, "dev", "devbox");
            if (arrives == "early") Assert.Same(prod, window.Active);
            else if (arrives == "late") Assert.Same(script, window.Active);
            Assert.Equal("SELECT 2", prod.Editor.Text);
            Assert.Equal("SELECT * FROM dbo.People", dev.Editor.Text);
            window.CloseWithoutAsking();
        }

        [AvaloniaFact]
        public void Only_the_query_that_replaces_the_last_one_closed_stays_on_its_connection()
        {
            using var files = new TempFiles();
            var window = Window(files);
            void CloseActive()
            {
                window.KeyPressQwerty(Avalonia.Input.PhysicalKey.W, Avalonia.Input.RawInputModifiers.Control);
                window.KeyReleaseQwerty(Avalonia.Input.PhysicalKey.W, Avalonia.Input.RawInputModifiers.Control);
                Dispatcher.UIThread.RunJobs();
            }

            // The last query closed was on production: the one that takes its place is too.
            window.Active.UseConnection("prod");
            CloseActive();
            Assert.Equal(1, window.TabCount);
            Offline(window.Active, "prod", "prodbox");

            // Closed beside another query, it decides nothing: a query without a connection in front gives the
            // next one the connection a session starts on.
            var first = window.Active;
            first.UseConnection(null);
            On(window, "prod", "prodbox");
            CloseActive();
            Assert.Same(first, window.Active);
            Assert.Null(first.ConnectionName);
            Offline(window.NewTab(), "dev", "devbox");
            CloseActive();
            Assert.Same(first, window.Active);

            // A connection deleted since is not come back to.
            first.UseConnection("prod");
            File.WriteAllText(files.Connections, "{ \"connections\": { \"dev\": \"Server=devbox;Database=DevDb;Authentication=Active Directory Interactive\" } }");
            Assert.True(window.State.ReloadConnections());
            CloseActive();
            Assert.Equal(1, window.TabCount);
            Offline(window.Active, "dev", "devbox");
            window.CloseWithoutAsking();
        }

        [AvaloniaFact]
        public void A_file_that_is_gone_leaves_no_tab_and_the_recent_files()
        {
            using var files = new TempFiles();
            var window = Window(files);
            window.Active.Editor.Text = "SELECT 1";
            var gone = Path.Combine(files.Root, "gone.sql");
            var kept = Path.Combine(files.Root, "kept.sql");
            File.WriteAllText(kept, "SELECT 2");
            var state = window.State;
            state.Ui.AddRecent(gone);
            state.Ui.AddRecent(kept);
            state.SaveUi();
            Assert.Equal(new[] { kept, gone }, UiState.Load(files.State).RecentFiles);

            window.OpenFile(gone);
            Assert.Equal(1, window.TabCount);
            Assert.Equal("SELECT 1", window.Active.Editor.Text);
            Assert.Contains("gone.sql", window.StatusText);
            Assert.Equal(new[] { kept }, state.Ui.RecentFiles);
            // Nor does the copy of the list on disk bring it back when the window closes.
            window.Active.Editor.Text = "";
            window.CloseWithoutAsking();
            Assert.Equal(new[] { kept }, UiState.Load(files.State).RecentFiles);
        }

        // ------------------------------------------------------------------ the editor's ALTER on pick

        private static async Task<string> Pick(QueryTab tab, Action meanwhile)
        {
            tab.Editor.Text = "ALTER PROCEDURE dbo.usp_Report";
            tab.Editor.CaretOffset = tab.Editor.Text.Length;
            var said = "";
            tab.Status += text => said = text;
            var definition = new TaskCompletionSource<string>();
            tab.DefinitionSource = (obj, database) => definition.Task;
            var scripting = tab.Editor.ScriptObjectAsync(new SqlSense.Core.Completion.ObjectScriptRequest(Procedure, "ALTER", 0));
            meanwhile();
            definition.SetResult("CREATE PROCEDURE dbo.usp_Report AS SELECT 'from dev'");
            await scripting;
            return said;
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task A_definition_picked_in_the_editor_is_dropped_when_the_query_moved_meanwhile()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var tab = window.Active;

            // Untouched: the definition takes the statement's place.
            Assert.Contains("Scripted", await Pick(tab, () => { }));
            Assert.Equal("ALTER PROCEDURE dbo.usp_Report AS SELECT 'from dev'", tab.Editor.Text);

            // Another database of the same server.
            var said = await Pick(tab, () => tab.UseDatabase("Other"));
            Assert.Equal("ALTER PROCEDURE dbo.usp_Report", tab.Editor.Text);
            Assert.Contains("connection or database changed", said);

            // Another connection: what was read on the development server is not put into a production query.
            said = await Pick(tab, () => tab.UseConnection("prod"));
            Assert.Equal("ALTER PROCEDURE dbo.usp_Report", tab.Editor.Text);
            Assert.Contains("connection or database changed", said);
            Offline(tab, "prod", "prodbox");
            window.CloseWithoutAsking();
        }

        // ------------------------------------------------------------------ the connection itself, not its name

        [AvaloniaFact]
        public void A_script_goes_to_the_connection_its_query_is_on_not_to_what_the_name_means_now()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var dev = window.Active;
            dev.Editor.Text = "SELECT 1";
            var connection = dev.Connection;

            // "dev" is pointed at another server while the query keeps its session (as a running one does).
            File.WriteAllText(files.Connections, Connections.Replace("Server=devbox", "Server=elsewhere"));
            Assert.True(window.State.ReloadConnections());
            Assert.Equal("elsewhere", window.State.Resolve("dev").Server);
            var opened = window.OpenScript("SELECT 2", dev);
            Assert.Same(connection, opened.Connection);
            Assert.Equal("devbox", opened.Connection.Server);
            Assert.Equal("dev", opened.ConnectionName);

            // The name deleted: still the connection of the query, never a name with nothing behind it.
            File.WriteAllText(files.Connections, "{ \"connections\": { \"prod\": \"Server=prodbox;Database=ProdDb;Authentication=Active Directory Interactive\" } }");
            Assert.True(window.State.ReloadConnections());
            opened = window.OpenScript("SELECT 3", dev);
            Assert.Same(connection, opened.Connection);
            window.CloseWithoutAsking();
        }

        // ------------------------------------------------------------------ the object list

        private static DbObject ListFor(MainWindow window, QueryTab tab, out SqlSense.Core.Schema.DatabaseSchema schema)
        {
            var shop = SqlSense.Core.Tests.TestSchema.Create();
            schema = shop;
            tab.SchemaSource = () => shop;
            window.Select(tab);
            window.Objects.Refresh();
            var index = window.Objects.Shown.ToList().FindIndex(o => o.QualifiedName == "dbo.Customers");
            Assert.True(index >= 0);
            window.Objects.Select(index);
            window.Objects.UpdateMenu();
            return window.Objects.Selected;
        }

        private static void Click(MainWindow window, string header) =>
            window.Objects.MenuItems.Single(i => (string)i.Header == header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        [AvaloniaFact]
        public void What_the_object_list_does_is_for_the_query_it_was_filled_for()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var dev = window.Active;
            dev.Editor.Text = "SELECT 1";
            var prod = On(window, "prod", "prodbox");
            prod.Editor.Text = "SELECT 2";
            ListFor(window, dev, out var schema);

            // Production comes to the front; the list still shows the development objects (it follows a moment later).
            window.Select(prod);
            Click(window, "SELECT TOP 100");
            Assert.Equal(3, window.TabCount);
            Offline(window.Active, "dev", "devbox");
            // The list's database is not the one the query is in: the script says which it means.
            Assert.Equal("USE " + schema.DatabaseName + "\nGO\nSELECT TOP (100) *\nFROM dbo.Customers;\n", window.Active.Editor.Text);

            // A name is written only into the query the list is for, while that one is in front.
            window.Select(prod);
            window.Objects.Insert();
            Assert.Equal("SELECT 2", prod.Editor.Text);
            Assert.Equal("SELECT 1", dev.Editor.Text);
            window.Select(dev);
            dev.Editor.CaretOffset = dev.Editor.Text.Length;
            window.Objects.Insert();
            Assert.Equal("SELECT 1dbo.Customers", dev.Editor.Text);

            // The query moved to another connection since the list was filled: its scripts have no query any more.
            dev.UseConnection("prod");
            Click(window, "Script as DROP");
            Assert.Null(window.Active.Connection);
            Assert.StartsWith("USE " + schema.DatabaseName + "\nGO\n", window.Active.Editor.Text);
            Assert.Equal(MainWindow.NoConnectionForScript, window.StatusText);
            var tabs = window.TabCount;
            window.Select(dev);
            window.Objects.Insert();
            Assert.Equal("SELECT 1dbo.Customers", dev.Editor.Text);
            // And a definition is not even asked for.
            window.Objects.Select(window.Objects.Shown.ToList().FindIndex(o => o.QualifiedName == "dbo.usp_GetOrders"));
            window.Objects.UpdateMenu();
            var asked = false;
            dev.DefinitionSource = (obj, database) =>
            {
                asked = true;
                return Task.FromResult("CREATE PROCEDURE dbo.usp_GetOrders AS SELECT 1");
            };
            Click(window, "Script as ALTER");
            Dispatcher.UIThread.RunJobs();
            Assert.False(asked);
            Assert.Equal(tabs, window.TabCount);
            Assert.Contains("was not scripted", window.StatusText);
            window.CloseWithoutAsking();
        }

        // ------------------------------------------------------------------ results

        /// <summary>
        /// Shows a result in the tab, stamped as a run stamps it (or not at all), and asks for its INSERT script. The
        /// text is held back until the action returned is called, which gives the query it opened in: what a test does
        /// in between happens while the script is being written, whichever thread would have been the faster one.
        /// </summary>
        private static Func<QueryTab> ClickInsertScript(MainWindow window, QueryTab tab, SqlSense.Schema.SsmsConnectionInfo connection = null, string database = null)
        {
            var set = new ResultSet { Columns = new[] { "Id", "Name" }, RightAlign = new[] { true, false }, Types = new[] { "int", "nvarchar" }, Total = 1, Connection = connection, Database = database };
            set.Rows.Add(new object[] { 1, "Ann" });
            tab.ShowResults(true);
            tab.Results.Clear();
            tab.Results.Script = "SELECT * FROM dbo.People";
            tab.Results.AddResult(set);
            Dispatcher.UIThread.RunJobs();
            var text = new TaskCompletionSource<string>();
            Func<string> write = null;
            tab.Results.ScriptSource = w =>
            {
                write = w;
                return text.Task;
            };
            var before = window.Tabs.ToArray();
            tab.Results.ViewAt(0).Grid.ContextMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "INSERT script in a new query")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            tab.Results.ScriptSource = null;
            Assert.NotNull(write);
            Assert.Equal(before, window.Tabs);
            return () =>
            {
                text.SetResult(write());
                Dispatcher.UIThread.RunJobs();
                return Assert.Single(window.Tabs.Except(before));
            };
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task An_insert_script_of_results_whose_query_is_gone_or_moved_names_its_database()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var dev = window.Active;
            var prod = On(window, "prod", "prodbox");
            prod.Editor.Text = "SELECT 2";

            // Closed while the script is written.
            window.Select(dev);
            var arrive = ClickInsertScript(window, dev, dev.Connection, "DevDb");
            await window.CloseAsync(dev);
            Assert.Equal(1, window.TabCount);
            var script = arrive();
            Assert.Equal(2, window.TabCount);
            Assert.Same(script, window.Active);
            Assert.Null(script.Connection);
            Assert.StartsWith("USE DevDb\nGO\nINSERT INTO", script.Editor.Text);
            Assert.Equal(MainWindow.NoConnectionForScript, window.StatusText);

            // Results of a run on development, in a query that has since moved to production.
            var moved = On(window, "dev", "devbox");
            moved.Editor.Text = "SELECT * FROM dbo.People";
            var ranOn = moved.Connection;
            moved.UseConnection("prod");
            script = ClickInsertScript(window, moved, ranOn, "Sales")();
            Assert.Equal(4, window.TabCount);
            Assert.Same(script, window.Active);
            Assert.Null(script.Connection);
            Assert.StartsWith("USE Sales\nGO\nINSERT INTO", script.Editor.Text);

            // Same connection, another database picked since the run: it opens there, and says which database it means.
            var same = On(window, "dev", "devbox");
            same.Editor.Text = "SELECT * FROM dbo.People";
            same.UseDatabase("Other");
            script = ClickInsertScript(window, same, same.Connection, "DevDb")();
            Assert.Equal(6, window.TabCount);
            Assert.Same(same.Connection, script.Connection);
            Assert.StartsWith("USE DevDb\nGO\nINSERT INTO", script.Editor.Text);
            window.CloseWithoutAsking();
        }

        [AvaloniaFact]
        public void An_insert_script_is_for_the_database_its_result_was_read_in()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var tab = window.Active;
            tab.Editor.Text = "USE Sales\nGO\nSELECT * FROM dbo.People";
            // As a run leaves it: the script's USE moved the query from DevDb to Sales, where the result was read.
            tab.UseDatabase("Sales");
            var origin = MainWindow.ResultOrigin(tab, new ResultSet { Connection = tab.Connection, Database = "Sales" });
            Assert.Same(tab.Connection, origin.Connection);
            Assert.Equal("Sales", origin.Database);

            var script = ClickInsertScript(window, tab, tab.Connection, "Sales")();
            Assert.Equal(2, window.TabCount);
            Assert.Same(tab.Connection, script.Connection);
            Assert.Equal("Sales", script.Database);
            // The new query is in that database already: no USE, and certainly not one for where the run started.
            Assert.StartsWith("INSERT INTO", script.Editor.Text);

            // An earlier result of the same run, read before the USE: its script says so.
            window.Select(tab);
            var earlier = ClickInsertScript(window, tab, tab.Connection, "DevDb")();
            Assert.Equal(3, window.TabCount);
            Assert.NotSame(script, earlier);
            Assert.Equal("Sales", earlier.Database);
            Assert.StartsWith("USE DevDb\nGO\nINSERT INTO", earlier.Editor.Text);

            // A result no run stamped is the query's own, as the query is when the script is asked for.
            origin = MainWindow.ResultOrigin(tab, new ResultSet());
            Assert.Same(tab.Connection, origin.Connection);
            Assert.Equal("Sales", origin.Database);
            window.CloseWithoutAsking();
        }

        [AvaloniaFact]
        public void What_an_insert_script_is_for_is_settled_when_it_is_asked_for()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var tab = window.Active;
            tab.Editor.Text = "SELECT * FROM dbo.People";

            // Asked for on development; before the script is written, the query is on production with other results.
            var arrive = ClickInsertScript(window, tab);
            tab.UseConnection("prod");
            tab.Results.Clear();
            var script = arrive();
            Assert.Equal(2, window.TabCount);
            Assert.Same(script, window.Active);
            Assert.Null(script.Connection);
            Assert.StartsWith("USE DevDb\nGO\nINSERT INTO", script.Editor.Text);
            Assert.Equal(MainWindow.NoConnectionForScript, window.StatusText);
            Offline(tab, "prod", "prodbox");
            window.CloseWithoutAsking();
        }

        // ------------------------------------------------------------------ the Connections dialog

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task Closing_the_connections_dialog_attaches_only_a_connection_saved_in_it()
        {
            using var files = new TempFiles();
            var window = Window(files);
            window.Active.Editor.Text = "SELECT 1";
            // A script opened without a connection, on purpose.
            var script = window.OpenScript("DROP TABLE dbo.People", (QueryTab)null);
            Assert.Null(script.ConnectionName);

            await window.ConnectionsChangedAsync(null);
            Assert.Null(script.ConnectionName);
            Assert.Null(script.Connection);

            await window.ConnectionsChangedAsync("prod");
            Offline(script, "prod", "prodbox");

            // A saved connection pointed at another server: a query with something in it that moves says so.
            var first = window.Tabs.First();
            Offline(first, "dev", "devbox");
            File.WriteAllText(files.Connections, Connections.Replace("Server=devbox", "Server=elsewhere"));
            Assert.True(window.State.ReloadConnections());
            await window.ConnectionsChangedAsync(null);
            Assert.Equal("elsewhere", first.Connection.Server);
            Assert.Contains(first.Title + " is now on elsewhere", window.StatusText);
            window.CloseWithoutAsking();
        }

        // ------------------------------------------------------------------ files

        [AvaloniaFact]
        public void A_file_on_a_drive_that_is_not_there_today_stays_in_the_recent_files()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var away = Path.Combine(files.Root, "not-mounted", "q.sql");
            window.State.Ui.AddRecent(away);
            window.OpenFile(away);
            Assert.Equal(1, window.TabCount);
            Assert.Contains("q.sql", window.StatusText);
            Assert.Equal(new[] { away }, window.State.Ui.RecentFiles);
            window.CloseWithoutAsking();
        }

        [AvaloniaFact]
        public void A_window_always_has_a_query_and_never_opens_what_the_self_check_wrote()
        {
            using var files = new TempFiles();
            var script = Path.Combine(files.Root, "q.sql");
            var shot = Path.Combine(files.Root, "shot.png");
            File.WriteAllText(script, "SELECT 1");
            File.WriteAllText(shot, "png");
            File.WriteAllText(shot + ".txt", "report");
            Assert.Equal(new[] { script }, MainWindow.FilesToOpen(new[] { script, "--screenshot", shot, shot + ".txt", Path.Combine(files.Root, "none.sql") }));
            Assert.Equal(new[] { shot }, MainWindow.FilesToOpen(new[] { shot }));
            Assert.Empty(MainWindow.FilesToOpen(null));

            // A file that is there but can't be read (not for root, who can read anything).
            if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;
            File.SetUnixFileMode(script, UnixFileMode.None);
            var window = new MainWindow(files.Load(), new[] { script });
            window.Show();
            Assert.Equal(1, window.TabCount);
            Assert.NotNull(window.Active);
            Assert.Null(window.Active.FilePath);
            Assert.Contains("q.sql", window.StatusText);
            window.CloseWithoutAsking();
        }
    }
}
