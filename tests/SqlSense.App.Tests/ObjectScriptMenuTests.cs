using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SqlSense.App.Views;
using SqlSense.Core.Schema;
using Xunit;

namespace SqlSense.App.Tests
{
    public class ObjectScriptMenuTests
    {
        private static readonly string[] Headers =
        {
            "Insert name", "Copy name", "SELECT TOP 100", "INSERT template", "UPDATE template", "DELETE template",
            "EXECUTE template", "SELECT from function", "Script as CREATE", "Script as ALTER", "Script as DROP",
        };

        private sealed class Shown
        {
            public Window Window;
            public ObjectBrowser Browser;
            public readonly List<string> Scripts = new List<string>();
            public readonly List<string> Created = new List<string>();
            public readonly List<string> Altered = new List<string>();
            public readonly List<string> Copied = new List<string>();

            public void Pick(string qualifiedName)
            {
                var index = Browser.Shown.ToList().FindIndex(o => o.QualifiedName == qualifiedName);
                Assert.True(index >= 0, qualifiedName);
                Browser.Select(index);
                Browser.UpdateMenu();
            }

            public string[] Enabled => Browser.MenuItems.Where(i => i.IsEnabled).Select(i => (string)i.Header).ToArray();

            public void Click(string header) =>
                Browser.MenuItems.Single(i => (string)i.Header == header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        private static Shown Show()
        {
            var schema = SqlSense.Core.Tests.TestSchema.Create();
            schema.Add(new DbObject("dbo", "OrderLines", DbObjectKind.TableType));
            schema.Add(new DbObject("dbo", "Clients", DbObjectKind.Synonym));
            var shown = new Shown { Browser = new ObjectBrowser(() => schema) };
            shown.Browser.OpenScript += shown.Scripts.Add;
            shown.Browser.ScriptObject += o => shown.Altered.Add(o.QualifiedName);
            shown.Browser.ScriptObjectAsCreate += o => shown.Created.Add(o.QualifiedName);
            shown.Browser.CopyText = shown.Copied.Add;
            shown.Window = new Window { Content = shown.Browser, Width = 300, Height = 500 };
            shown.Window.Show();
            shown.Browser.Refresh();
            return shown;
        }

        [AvaloniaFact]
        public void The_menu_offers_each_kind_its_scripts()
        {
            var shown = Show();
            Assert.Equal(Headers, shown.Browser.MenuItems.Select(i => (string)i.Header));

            // Nothing picked: nothing to act on.
            shown.Browser.UpdateMenu();
            Assert.Empty(shown.Enabled);

            var common = new[] { "Insert name", "Copy name" };
            string[] With(params string[] more) => Headers.Where(h => common.Contains(h) || more.Contains(h)).ToArray();

            shown.Pick("dbo.Customers");
            Assert.Equal(With("SELECT TOP 100", "INSERT template", "UPDATE template", "DELETE template", "Script as CREATE", "Script as DROP"), shown.Enabled);
            shown.Pick("dbo.ActiveCustomers");
            Assert.Equal(With("SELECT TOP 100", "Script as CREATE", "Script as ALTER", "Script as DROP"), shown.Enabled);
            shown.Pick("dbo.usp_GetOrders");
            Assert.Equal(With("EXECUTE template", "Script as CREATE", "Script as ALTER", "Script as DROP"), shown.Enabled);
            foreach (var function in new[] { "dbo.fn_Tax", "dbo.fn_OrdersOf" })
            {
                shown.Pick(function);
                Assert.Equal(With("SELECT from function", "Script as CREATE", "Script as ALTER", "Script as DROP"), shown.Enabled);
            }
            shown.Pick("dbo.trg_Customers_Audit");
            Assert.Equal(With("Script as CREATE", "Script as ALTER", "Script as DROP"), shown.Enabled);
            foreach (var other in new[] { "dbo.OrderLines", "dbo.Clients" })
            {
                shown.Pick(other);
                Assert.Equal(With("Script as DROP"), shown.Enabled);
            }
            shown.Window.Close();
        }

        [AvaloniaFact]
        public void Table_items_open_the_scripts_for_the_table_picked()
        {
            var shown = Show();
            shown.Pick("dbo.Customers");
            foreach (var header in new[] { "SELECT TOP 100", "INSERT template", "UPDATE template", "DELETE template", "Script as CREATE", "Script as DROP" })
                shown.Click(header);
            Assert.Equal(6, shown.Scripts.Count);
            Assert.Equal("SELECT TOP (100) *\nFROM dbo.Customers;\n", shown.Scripts[0]);
            Assert.StartsWith("INSERT INTO dbo.Customers (Name, Email)\nVALUES (", shown.Scripts[1]);
            Assert.StartsWith("UPDATE dbo.Customers\nSET Name = NULL,", shown.Scripts[2]);
            Assert.EndsWith("WHERE CustomerID = NULL; -- int\n", shown.Scripts[2]);
            Assert.Equal("DELETE FROM dbo.Customers\nWHERE CustomerID = NULL; -- int\n", shown.Scripts[3]);
            Assert.StartsWith("-- [dbo].[Customers] from the metadata", shown.Scripts[4]);
            Assert.Contains("CREATE TABLE [dbo].[Customers]\n(\n    [CustomerID] int IDENTITY(1, 1) NOT NULL,", shown.Scripts[4]);
            Assert.Equal("DROP TABLE IF EXISTS dbo.Customers;\n", shown.Scripts[5]);

            // The table's foreign key comes from the database listed.
            shown.Pick("sales.SalesOrderHeader");
            shown.Click("Script as CREATE");
            Assert.Contains("ADD CONSTRAINT [FK_Orders_Customers] FOREIGN KEY ([CustomerID])", shown.Scripts[6]);
            // A table is written from the metadata: no definition is asked of the server.
            Assert.Empty(shown.Created);
            Assert.Empty(shown.Altered);
            shown.Window.Close();
        }

        [AvaloniaFact]
        public void Module_items_open_templates_and_ask_for_the_definition()
        {
            var shown = Show();
            shown.Pick("dbo.usp_GetOrders");
            shown.Click("EXECUTE template");
            Assert.Equal("EXEC dbo.usp_GetOrders\n    @CustomerID = NULL, -- int\n    @From = NULL; -- date, optional\n", shown.Scripts.Single());
            shown.Click("Script as CREATE");
            shown.Click("Script as ALTER");
            shown.Click("Script as DROP");
            Assert.Equal(new[] { "dbo.usp_GetOrders" }, shown.Created);
            Assert.Equal(new[] { "dbo.usp_GetOrders" }, shown.Altered);
            Assert.Equal("DROP PROCEDURE IF EXISTS dbo.usp_GetOrders;\n", shown.Scripts.Last());

            // An item that doesn't apply does nothing, even if it is reached while disabled.
            var before = shown.Scripts.Count;
            shown.Click("INSERT template");
            shown.Click("SELECT from function");
            Assert.Equal(before, shown.Scripts.Count);

            shown.Pick("dbo.fn_OrdersOf");
            shown.Click("SELECT from function");
            Assert.Equal("SELECT *\nFROM dbo.fn_OrdersOf();\n", shown.Scripts.Last());
            shown.Pick("dbo.fn_Tax");
            shown.Click("SELECT from function");
            Assert.Equal("SELECT dbo.fn_Tax();\n", shown.Scripts.Last());
            shown.Pick("dbo.trg_Customers_Audit");
            shown.Click("Script as DROP");
            Assert.Equal("DROP TRIGGER IF EXISTS dbo.trg_Customers_Audit;\n", shown.Scripts.Last());
            shown.Window.Close();
        }

        [AvaloniaFact]
        public void Ctrl_C_copies_the_name_and_Enter_inserts_it()
        {
            var shown = Show();
            string inserted = null;
            shown.Browser.InsertName += name => inserted = name;

            // Nothing picked: nothing copied.
            shown.Browser.CopyName();
            Assert.Empty(shown.Copied);

            shown.Pick("sales.SalesOrderHeader");
            shown.Browser.FocusList();
            Assert.IsType<ListBoxItem>(shown.Window.FocusManager?.GetFocusedElement());
            shown.Window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "sales.SalesOrderHeader" }, shown.Copied);
            Assert.Null(inserted);

            // A plain C is not a copy.
            shown.Window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(shown.Copied);

            shown.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("sales.SalesOrderHeader", inserted);

            shown.Click("Copy name");
            Assert.Equal(2, shown.Copied.Count);
            shown.Window.Close();
        }

        [AvaloniaFact]
        public void Copy_follows_the_platform_gesture()
        {
            var shown = Show();
            var gestures = ObjectBrowser.CopyGestures();
            Assert.NotEmpty(gestures);
            var platform = Avalonia.Application.Current.PlatformSettings.HotkeyConfiguration.Copy;
            Assert.Equal(platform.Select(g => g.ToString()), gestures.Select(g => g.ToString()));
            // The menu shows the first of them.
            Assert.Equal(gestures[0], shown.Browser.MenuItems.Single(i => (string)i.Header == "Copy name").InputGesture);
            shown.Window.Close();
        }

        [AvaloniaFact]
        public void Names_that_are_keywords_are_bracketed_everywhere_the_list_writes_them()
        {
            var schema = new DatabaseSchema("User");
            schema.Add(new DbObject("dbo", "User", DbObjectKind.Table)).Columns.Add(new DbColumn("Plan", "int", false, false, false, 1));
            var browser = new ObjectBrowser(() => schema);
            var scripts = new List<string>();
            var copied = new List<string>();
            string inserted = null;
            browser.OpenScript += scripts.Add;
            browser.InsertName += name => inserted = name;
            browser.CopyText = copied.Add;
            var window = new Window { Content = browser, Width = 300, Height = 500 };
            window.Show();
            browser.Refresh();
            browser.Select(0);
            browser.Insert();
            browser.CopyName();
            Assert.Equal("dbo.[User]", inserted);
            Assert.Equal(new[] { "dbo.[User]" }, copied);
            foreach (var header in new[] { "SELECT TOP 100", "INSERT template" })
                browser.MenuItems.Single(i => (string)i.Header == header).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("SELECT TOP (100) *\nFROM dbo.[User];\n", scripts[0]);
            Assert.StartsWith("INSERT INTO dbo.[User] ([Plan])\n", scripts[1]);
            Assert.Equal("USE [User]\nGO\nSELECT 1", MainWindow.InDatabase("SELECT 1", browser.Database, null));
            window.Close();
        }

        [Fact]
        public void A_module_is_opened_as_stored_for_CREATE_and_turned_for_ALTER()
        {
            const string definition = "-- header\r\ncreate procedure dbo.p as\r\nselect 1\r\n";
            Assert.Equal("-- header\ncreate procedure dbo.p as\nselect 1", MainWindow.ModuleText(definition, alter: false));
            Assert.Equal("-- header\nalter procedure dbo.p as\nselect 1", MainWindow.ModuleText(definition, alter: true));
            // CREATE OR ALTER stays what it is when asked as stored.
            Assert.Equal("CREATE OR ALTER VIEW v AS SELECT 1 AS a", MainWindow.ModuleText("CREATE OR ALTER VIEW v AS SELECT 1 AS a", alter: false));
            Assert.Null(MainWindow.ModuleText(null, alter: false));
            Assert.Null(MainWindow.ModuleText("  \r\n", alter: false));
            Assert.Null(MainWindow.ModuleText(null, alter: true));
        }

        [AvaloniaFact]
        public void A_script_from_the_list_opens_as_a_query_in_the_window()
        {
            var missing = Path.Combine(Path.GetTempPath(), "sqlsense-app-tests-" + Guid.NewGuid().ToString("N"), "none.json");
            var window = new MainWindow(AppState.Load(missing, missing), Array.Empty<string>());
            window.Show();
            // No connection, so nothing is listed; the wiring is the browser's event to a query.
            Assert.Equal("", window.Active.Editor.Text);
            var script = SqlSense.Core.Scripting.ObjectScripts.Drop(new DbObject("dbo", "T", DbObjectKind.Table));
            Assert.Equal("USE Sales\nGO\n" + script, MainWindow.InDatabase(script, "Sales", window.Active));
            window.CloseWithoutAsking();
        }
    }
}
