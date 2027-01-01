using System;
using System.Linq;
using System.Text.Json.Nodes;
using SqlSense.LanguageServer.Documents;
using SqlSense.Schema;
using SqlSense.Settings;
using Xunit;

namespace SqlSense.LanguageServer.Tests
{
    // The server keeps settings and log sinks in statics, as the SSMS extension does: one server at a time.
    [Collection("server")]
    public class ServerTests
    {
        private static JsonArray Items(JsonNode completion) => (JsonArray)completion["items"];

        private static string[] Labels(JsonNode completion) => Items(completion).Select(i => (string)i["label"]).ToArray();

        private static JsonNode Item(JsonNode completion, string label) => Items(completion).First(i => (string)i["label"] == label);

        private static JsonObject At(string text, int offset) => new JsonObject
        {
            ["textDocument"] = new JsonObject { ["uri"] = TestClient.Uri },
            ["position"] = TestText.Position(text, offset),
        };

        [Fact]
        public void Initialize_announces_the_features()
        {
            using (var c = new TestClient())
            {
                var caps = c.InitializeResult["capabilities"];
                Assert.Equal(2, (int)caps["textDocumentSync"]["change"]);
                Assert.Contains(".", ((JsonArray)caps["completionProvider"]["triggerCharacters"]).Select(x => (string)x));
                Assert.True((bool)caps["hoverProvider"]);
                Assert.True((bool)caps["documentFormattingProvider"]);
                Assert.True((bool)caps["documentRangeFormattingProvider"]);
                Assert.True((bool)caps["foldingRangeProvider"]);
                Assert.True((bool)caps["documentHighlightProvider"]);
                Assert.Equal("SqlSense", (string)c.InitializeResult["serverInfo"]["name"]);
            }
        }

        [Fact]
        public void Shutdown_then_exit_ends_with_code_0()
        {
            var c = new TestClient();
            c.Shutdown();
            Assert.Equal(0, c.ExitCode);
        }

        [Fact]
        public void Unknown_requests_get_an_error_and_the_server_carries_on()
        {
            using (var c = new TestClient())
            {
                var error = c.WaitForError(c.Post("textDocument/definition", new JsonObject()));
                Assert.Equal(-32601, (int)error["code"]);
                Assert.Contains("SELECT", Labels(c.Complete("SEL|")));
            }
        }

        [Fact]
        public void Keywords_without_a_connection()
        {
            using (var c = new TestClient(withSchema: false))
            {
                var r = c.Complete("SEL|");
                Assert.True((bool)r["isIncomplete"]);
                var select = Items(r)[0];
                Assert.Equal("SELECT", (string)select["label"]);
                Assert.Equal(14, (int)select["kind"]);
                Assert.Equal("SELECT", (string)select["textEdit"]["newText"]);
                Assert.Equal(0, (int)select["textEdit"]["range"]["start"]["character"]);
                Assert.Equal(3, (int)select["textEdit"]["range"]["end"]["character"]);
            }
        }

        [Fact]
        public void Tables_replace_the_typed_prefix_and_keep_server_order()
        {
            using (var c = new TestClient())
            {
                var r = c.Complete("SELECT *\nFROM Cus|");
                var first = Items(r)[0];
                Assert.Equal("dbo.Customers", (string)first["label"]);
                Assert.Equal("dbo.Customers", (string)first["textEdit"]["newText"]);
                Assert.Equal(22, (int)first["kind"]);
                Assert.Equal(1, (int)first["textEdit"]["range"]["start"]["line"]);
                Assert.Equal(5, (int)first["textEdit"]["range"]["start"]["character"]);
                Assert.Equal(8, (int)first["textEdit"]["range"]["end"]["character"]);
                // The client filters with what was typed: every item must pass, and sort in the order sent.
                Assert.All(Items(r), i => Assert.StartsWith("Cus", (string)i["filterText"]));
                Assert.Equal(Items(r).Select(i => (string)i["sortText"]).OrderBy(s => s, StringComparer.Ordinal), Items(r).Select(i => (string)i["sortText"]));
                Assert.True((bool)first["preselect"]);
            }
        }

        [Fact]
        public void Initials_match_like_in_ssms()
        {
            using (var c = new TestClient())
                Assert.Equal("sales.SalesOrderHeader", Labels(c.Complete("SELECT * FROM soh|"))[0]);
        }

        [Fact]
        public void Columns_after_an_alias_dot()
        {
            using (var c = new TestClient())
            {
                var r = c.Complete("SELECT c.| FROM dbo.Customers c", triggerCharacter: ".");
                Assert.Contains("CustomerID", Labels(r));
                Assert.Contains("Email", Labels(r));
                Assert.Equal(5, (int)Item(r, "Email")["kind"]);
                Assert.Contains("varchar(200)", (string)Item(r, "Email")["detail"]);
            }
        }

        [Theory]
        [InlineData("SELECT * FROM |", " ", true)]
        [InlineData("SELECT * FROM dbo.Customers c WHERE |", " ", true)]
        [InlineData("SELECT * |", " ", false)]
        [InlineData("SELECT 1 |", " ", false)]
        [InlineData("SELECT CAST(1 AS |", " ", true)]
        [InlineData("CREATE VIEW dbo.v AS |", " ", false)]
        [InlineData("SELECT @|", "@", true)]
        public void A_typed_character_opens_the_list_only_where_it_helps(string sql, string typed, bool opens)
        {
            using (var c = new TestClient())
                Assert.Equal(opens, Items(c.Complete(sql, typed)).Count > 0);
        }

        [Fact]
        public void Nothing_inside_strings_and_comments()
        {
            using (var c = new TestClient())
            {
                Assert.Empty(Items(c.Complete("SELECT 'abc|'")));
                Assert.Empty(Items(c.Complete("-- FROM |")));
            }
        }

        [Fact]
        public void A_caret_inside_the_inserted_text_becomes_a_snippet_stop()
        {
            using (var c = new TestClient())
            {
                var be = Item(c.Complete("be|"), "be");
                Assert.Equal(15, (int)be["kind"]);
                Assert.Equal(2, (int)be["insertTextFormat"]);
                Assert.Equal("BEGIN\n    $0\nEND", (string)be["textEdit"]["newText"]);
                Assert.Equal(1, (int)be["insertTextMode"]);
            }
        }

        [Fact]
        public void Plain_text_for_clients_without_snippets()
        {
            using (var c = new TestClient(capabilities: new JsonObject()))
            {
                var be = Item(c.Complete("be|"), "be");
                Assert.Equal(1, (int)be["insertTextFormat"]);
                Assert.Equal("BEGIN\n    \nEND", (string)be["textEdit"]["newText"]);
            }
        }

        [Fact]
        public void Snippet_syntax_in_generated_text_is_escaped()
        {
            Assert.Equal("a\\$b\\}c\\\\d", (string)typeof(Server)
                .GetMethod("EscapeSnippet", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .Invoke(null, new object[] { "a$b}c\\d" }));
        }

        [Fact]
        public void An_auto_closed_bracket_is_replaced_with_the_name()
        {
            using (var c = new TestClient())
            {
                var r = c.Complete("SELECT * FROM [Cu|]");
                var edit = Items(r)[0]["textEdit"];
                Assert.Equal(14, (int)edit["range"]["start"]["character"]);
                Assert.Equal(18, (int)edit["range"]["end"]["character"]);
            }
        }

        [Fact]
        public void Punctuation_commits_only_once_something_is_typed()
        {
            using (var c = new TestClient())
            {
                Assert.Null(Items(c.Complete("SELECT * FROM |"))[0]["commitCharacters"]);

                var typed = c.Complete("SELECT * FROM sal|");
                var schema = Item(typed, "sales");
                Assert.Contains(".", ((JsonArray)schema["commitCharacters"]).Select(x => (string)x));
                var table = Item(typed, "sales.SalesOrderHeader");
                Assert.DoesNotContain(".", ((JsonArray)table["commitCharacters"]).Select(x => (string)x));
                Assert.Contains(",", ((JsonArray)table["commitCharacters"]).Select(x => (string)x));
            }
        }

        [Fact]
        public void Picked_items_rank_first_next_time()
        {
            using (var c = new TestClient())
            {
                var before = Labels(c.Complete("SELECT * FROM |"));
                var last = Items(c.Complete("SELECT * FROM |")).Last(i => (int)i["kind"] == 22);
                Assert.NotEqual(before[0], (string)last["label"]);
                c.Request("workspace/executeCommand", new JsonObject
                {
                    ["command"] = (string)last["command"]["command"],
                    ["arguments"] = last["command"]["arguments"].DeepClone(),
                });
                var tables = Items(c.Complete("SELECT * FROM |")).Where(i => (int)i["kind"] == 22).Select(i => (string)i["label"]).ToArray();
                Assert.Equal((string)last["label"], tables[0]);
            }
        }

        [Fact]
        public void Alter_carries_what_to_script()
        {
            using (var c = new TestClient())
            {
                var item = Item(c.Complete("SELECT 1;\nGO\nALTER PROCEDURE usp|"), "dbo.usp_GetOrders");
                var script = item["command"]["arguments"][0]["script"];
                Assert.Equal("dbo", (string)script["schema"]);
                Assert.Equal("usp_GetOrders", (string)script["name"]);
                Assert.Equal("ALTER", (string)script["verb"]);
                Assert.Equal("ALTER PROCEDURE dbo.usp_GetOrders", (string)script["expected"]);
                Assert.Equal("SELECT 1;\nGO\n".Length, (int)script["start"]);

                Assert.Null(Item(c.Complete("DROP PROCEDURE usp|"), "dbo.usp_GetOrders")["command"]["arguments"][0]["script"]);
            }
        }

        [Fact]
        public void Incremental_changes_are_applied_in_order()
        {
            using (var c = new TestClient())
            {
                c.Open("SELECT *\r\nFROM dbo.Customers c\r\nWHERE ");
                c.Change(2, 6, 2, 6, "c.");
                c.Change(0, 7, 0, 8, "c.Name");
                var text = "SELECT c.Name\r\nFROM dbo.Customers c\r\nWHERE c.";
                var r = c.Request("textDocument/completion", At(text, text.Length));
                Assert.Contains("Email", Labels(r));

                var hover = c.Request("textDocument/hover", At(text, text.IndexOf("Name", StringComparison.Ordinal) + 1));
                Assert.Contains("nvarchar(100)", (string)hover["contents"]["value"]);
            }
        }

        [Fact]
        public void Hover_describes_a_table()
        {
            using (var c = new TestClient())
            {
                var text = "SELECT * FROM dbo.Customers";
                c.Open(text);
                var hover = c.Request("textDocument/hover", At(text, text.Length - 2));
                Assert.Equal("markdown", (string)hover["contents"]["kind"]);
                var value = (string)hover["contents"]["value"];
                Assert.Contains("dbo.Customers", value);
                Assert.Contains("CustomerID", value);
                Assert.Equal(18, (int)hover["range"]["start"]["character"]);
                Assert.Equal(27, (int)hover["range"]["end"]["character"]);

                Assert.Null(c.Request("textDocument/hover", At(text, 7)));
            }
        }

        [Theory]
        [InlineData("\n")]
        [InlineData("\r\n")]
        public void Formatting_returns_one_edit_in_the_documents_line_endings(string newLine)
        {
            using (var c = new TestClient())
            {
                var text = "select c.name, c.email" + newLine + "from dbo.customers c where c.customerid = 1";
                c.Open(text);
                var edits = c.Request("textDocument/formatting", new JsonObject
                {
                    ["textDocument"] = new JsonObject { ["uri"] = TestClient.Uri },
                    ["options"] = new JsonObject { ["tabSize"] = 4, ["insertSpaces"] = true },
                });
                var formatted = TestText.Apply(text, edits);
                Assert.StartsWith("SELECT", formatted);
                Assert.Contains(newLine + "FROM dbo.customers c", formatted);
                Assert.Equal(newLine == "\n", !formatted.Contains("\r"));

                // Idempotent: formatting the result changes nothing.
                c.Open(formatted);
                Assert.Empty((JsonArray)c.Request("textDocument/formatting", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = TestClient.Uri } }));
            }
        }

        [Fact]
        public void Range_formatting_touches_whole_lines_of_the_selection_only()
        {
            using (var c = new TestClient())
            {
                var text = "select 1\n    select a,b from t\nselect 3";
                c.Open(text);
                var edits = (JsonArray)c.Request("textDocument/rangeFormatting", new JsonObject
                {
                    ["textDocument"] = new JsonObject { ["uri"] = TestClient.Uri },
                    ["range"] = TestText.Range(1, 6, 2, 0),
                });
                var edit = Assert.Single(edits);
                Assert.Equal(1, (int)edit["range"]["start"]["line"]);
                Assert.Equal(0, (int)edit["range"]["start"]["character"]);
                Assert.Equal(1, (int)edit["range"]["end"]["line"]);
                var formatted = TestText.Apply(text, edits);
                Assert.StartsWith("select 1\n    SELECT", formatted);
                Assert.EndsWith("\nselect 3", formatted);
            }
        }

        [Fact]
        public void Settings_change_the_formatter()
        {
            var settings = new JsonObject { ["sqlSense"] = new JsonObject { ["formatting"] = new JsonObject { ["keywordCase"] = "Lower" } } };
            using (var c = new TestClient(settings: settings))
            {
                var text = "SELECT 1";
                c.Open(text);
                var request = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = TestClient.Uri } };
                Assert.StartsWith("select", TestText.Apply(text, c.Request("textDocument/formatting", request.DeepClone())));

                c.Notify("workspace/didChangeConfiguration", new JsonObject
                {
                    ["settings"] = new JsonObject { ["sqlSense"] = new JsonObject { ["general"] = new JsonObject { ["enabled"] = false } } },
                });
                Assert.Null(c.Request("textDocument/formatting", request.DeepClone()));
                Assert.Null(c.Complete("SEL|"));
            }
        }

        [Fact]
        public void Folding_keeps_the_closing_line_of_a_block_visible()
        {
            using (var c = new TestClient())
            {
                c.Open("IF 1 = 1\nBEGIN\n    SELECT 1;\n    SELECT 2;\nEND\n\nSELECT a,\n       b\nFROM t;\n\n/* one\n   two */\n");
                var ranges = (JsonArray)c.Request("textDocument/foldingRange", new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = TestClient.Uri } });
                var pairs = ranges.Select(r => ((int)r["startLine"], (int)r["endLine"], (string)r["kind"])).ToArray();
                Assert.Contains((1, 3, (string)null), pairs);   // BEGIN … END, END stays
                Assert.Contains((6, 8, (string)null), pairs);   // the SELECT statement
                Assert.Contains((10, 11, "comment"), pairs);
                Assert.Equal(pairs.Select(x => x.Item1).Distinct().Count(), pairs.Length);
            }
        }

        [Fact]
        public void Insert_columns_and_values_highlight_each_other()
        {
            using (var c = new TestClient())
            {
                var text = "INSERT INTO dbo.Customers (Name, Email)\nVALUES (N'a', 'b'), (N'c', 'd');";
                c.Open(text);
                var highlights = (JsonArray)c.Request("textDocument/documentHighlight", At(text, text.IndexOf("Email", StringComparison.Ordinal) + 1));
                Assert.Equal(3, highlights.Count);
                Assert.Equal(new[] { 0, 1, 1 }, highlights.Select(h => (int)h["range"]["start"]["line"]).OrderBy(x => x));

                Assert.Null(c.Request("textDocument/documentHighlight", At(text, 2)));
            }
        }

        [Fact]
        public void Select_star_expands_from_the_lightbulb_and_for_the_tab_key()
        {
            using (var c = new TestClient())
            {
                var text = "SELECT * FROM dbo.Customers";
                c.Open(text);
                var actions = (JsonArray)c.Request("textDocument/codeAction", new JsonObject
                {
                    ["textDocument"] = new JsonObject { ["uri"] = TestClient.Uri },
                    ["range"] = TestText.Range(0, 20, 0, 20),
                    ["context"] = new JsonObject { ["diagnostics"] = new JsonArray() },
                });
                var action = Assert.Single(actions);
                var expanded = TestText.Apply(text, action["edit"]["changes"][TestClient.Uri]);
                Assert.Equal("SELECT CustomerID,\n       Name,\n       Email FROM dbo.Customers", expanded);

                Assert.NotNull(c.Request("sqlsense/expandWildcard", At(text, 8)));
                Assert.Null(c.Request("sqlsense/expandWildcard", At(text, 20)));
            }
        }

        [Fact]
        public void A_request_cancelled_while_it_waits_is_not_run()
        {
            using (var c = new TestClient())
            {
                c.Open("SEL");
                // The server is busy with nothing here, so cancel can only win if it is read before the request runs:
                // send both in one go behind a slow first request.
                var ids = Enumerable.Range(0, 40).Select(_ => c.Post("textDocument/completion", At("SEL", 3))).ToArray();
                foreach (var id in ids) c.Notify("$/cancelRequest", new JsonObject { ["id"] = id });
                var cancelled = ids.Count(id => (int?)c.WaitForError(id)?["code"] == -32800);
                Assert.True(cancelled > 0, "no queued request was cancelled");
                Assert.Contains("SELECT", Labels(c.Complete("SEL|")));
            }
        }
    }

    [Collection("server")]
    public class ConnectionTests
    {
        [Fact]
        public void Sql_logins_are_usable_and_tagged_with_the_application_name()
        {
            var info = SsmsConnectionInfo.FromConnectionString("Server=db1,1433;Database=Shop;User Id=app;Password=p;TrustServerCertificate=true", null);
            Assert.Null(info.Unsupported);
            Assert.Equal("db1,1433", info.Server);
            Assert.Equal("Shop", info.Database);
            Assert.Equal("app", info.User);
            Assert.Contains("Application Name=SqlSense", info.ConnectionString);
        }

        [Fact]
        public void The_editors_database_overrides_the_connection_strings()
        {
            var info = SsmsConnectionInfo.FromConnectionString("Server=db1;Database=master;User Id=app;Password=p", "Shop");
            Assert.Equal("Shop", info.Database);
            Assert.Contains("Initial Catalog=Shop", info.ConnectionString);
        }

        [Theory]
        [InlineData("Server=db1;Database=Shop;Authentication=Active Directory Interactive")]
        [InlineData("Server=db1;Database=Shop")]
        [InlineData("Database=Shop;User Id=a;Password=b")]
        [InlineData("this is not a connection string")]
        public void Anything_else_is_reported_not_tried(string connectionString)
        {
            var info = SsmsConnectionInfo.FromConnectionString(connectionString, null);
            Assert.NotNull(info.Unsupported);
            Assert.Null(info.ConnectionString);
        }

        [Fact]
        public void Environment_variables_keep_passwords_out_of_settings()
        {
            Environment.SetEnvironmentVariable("SQLSENSE_TEST_PW", "s3cret");
            Assert.Equal("Password=s3cret;X=", Server.ExpandEnvironment("Password=${env:SQLSENSE_TEST_PW};X=${env:SQLSENSE_TEST_MISSING}"));
        }

        [Fact]
        public void Settings_read_named_connections_and_ignore_wrong_types()
        {
            var s = SqlSenseSettings.FromJson(JsonNode.Parse(@"{
                ""connection"": ""dev"",
                ""connections"": { ""dev"": ""Server=a;User Id=u;Password=p"", ""bad"": 5 },
                ""general"": { ""schemaCacheMinutes"": 0, ""folding"": ""yes"" },
                ""formatting"": { ""indentSize"": 2, ""keywordCase"": ""lower"", ""dataTypeCase"": ""nonsense"", ""collapse"": { ""caseShorterThan"": 60 } }
            }"));
            Assert.Equal("dev", s.DefaultConnection);
            Assert.Equal(new[] { "dev" }, s.Connections.Keys);
            Assert.Equal(1, s.SchemaCacheMinutes);
            Assert.True(s.Folding);
            Assert.Equal(2, s.Format.IndentSize);
            Assert.Equal(Core.Formatting.KeywordCasing.Lower, s.Format.KeywordCase);
            Assert.Equal(Core.Formatting.KeywordCasing.Lower, s.Format.DataTypeCase);
            Assert.Equal(60, s.Format.CollapseCaseShorterThan);
        }
    }

    public class DocumentTests
    {
        [Fact]
        public void Positions_round_trip_over_mixed_line_breaks()
        {
            var doc = new Document("x", 1, "ab\r\ncd\nef\rgh");
            Assert.Equal(4, doc.LineCount);
            Assert.Equal(4, doc.OffsetAt(1, 0));
            Assert.Equal(8, doc.OffsetAt(2, 1));
            Assert.Equal((3, 1), doc.PositionAt(11));
            Assert.Equal((0, 2), doc.PositionAt(2));
            Assert.Equal(2, doc.LineEnd(0));
            for (var i = 0; i <= doc.Text.Length; i++)
            {
                var (line, character) = doc.PositionAt(i);
                // An offset between \r and \n has no position of its own.
                if (i == 3) continue;
                Assert.Equal(i, doc.OffsetAt(line, character));
            }
        }

        [Fact]
        public void Out_of_range_positions_are_clamped()
        {
            var doc = new Document("x", 1, "ab\ncd");
            Assert.Equal(2, doc.OffsetAt(0, 99));
            Assert.Equal(5, doc.OffsetAt(9, 0));
            Assert.Equal(0, doc.OffsetAt(-1, 3));
        }

        [Theory]
        [InlineData("a\nb", "\n")]
        [InlineData("a\r\nb", "\r\n")]
        public void The_first_line_break_is_the_documents(string text, string expected)
        {
            Assert.Equal(expected, new Document("x", 1, text).NewLine);
        }
    }
}
