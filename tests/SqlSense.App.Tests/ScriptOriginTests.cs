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

        [AvaloniaFact]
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

        [AvaloniaFact]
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

        [AvaloniaFact]
        public async Task A_script_whose_query_moved_to_another_connection_meanwhile_opens_without_one()
        {
            using var files = new TempFiles();
            var window = Window(files);
            var tab = window.Active;
            tab.Editor.Text = "SELECT 1";
            var definition = new TaskCompletionSource<string>();
            tab.DefinitionSource = (obj, database) => definition.Task;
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

        [AvaloniaFact]
        public async Task An_insert_script_of_results_opens_on_the_connection_of_those_results()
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
            var item = dev.Results.ViewAt(0).Grid.ContextMenu.Items.OfType<MenuItem>().Single(i => (string)i.Header == "INSERT script in a new query");
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            // The script is written in the background; production is in front when it is ready.
            window.Select(prod);
            for (var i = 0; i < 200 && window.TabCount < 3; i++)
            {
                await Task.Delay(25);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal(3, window.TabCount);
            Assert.Contains("INSERT INTO", window.Active.Editor.Text);
            Offline(window.Active, "dev", "devbox");
            Assert.Equal("SELECT 2", prod.Editor.Text);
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
    }
}
