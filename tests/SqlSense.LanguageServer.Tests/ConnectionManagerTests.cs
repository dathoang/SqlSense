using SqlSense.Data.Connections;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using SqlSense.LanguageServer.Connections;
using Xunit;

namespace SqlSense.LanguageServer.Tests
{
    [Collection("server")]
    public class ConnectionManagerTests : IDisposable
    {
        private const string Dev = "Server=dev1;Database=Shop;User Id=app;Password=p;TrustServerCertificate=true";
        private const string Prod = "Server=prod1;Database=Shop;User Id=reader;Password=${env:NOPE}";

        private readonly string _path = Path.Combine(Path.GetTempPath(), "sqlsense-tests-" + Guid.NewGuid().ToString("N"), "connections.json");

        public void Dispose()
        {
            var dir = Path.GetDirectoryName(_path);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        private (int Code, string Output) Cli(string input, params string[] args)
        {
            var output = new StringWriter();
            var cli = new ConnectionCli(new StringReader(input ?? ""), output, _path, interactive: input != null)
            {
                Probe = info => info.Server == "down" ? throw new InvalidOperationException("no route to host") : "fake server",
            };
            return (cli.Run(args), output.ToString());
        }

        [Fact]
        public void Add_list_default_remove()
        {
            Assert.Equal(0, Cli(null, "add", "dev", "--connection-string", Dev).Code);
            Assert.Equal(0, Cli(null, "add", "prod", "-c", Prod).Code);

            var list = Cli(null, "list").Output;
            Assert.Contains("* dev ", list);       // the first one saved is the default
            Assert.Contains("  prod", list);
            Assert.Contains("prod1  database Shop  login reader", list);
            Assert.DoesNotContain("Password", list);
            Assert.DoesNotContain("=p;", list);

            Assert.Equal(0, Cli(null, "default", "prod").Code);
            Assert.Contains("* prod", Cli(null, "list").Output);
            Assert.Equal(0, Cli(null, "remove", "prod").Code);
            Assert.Equal(1, Cli(null, "remove", "prod").Code);
            var store = ConnectionStore.Load(_path);
            Assert.Equal(new[] { "dev" }, store.Connections.Keys);
            Assert.Null(store.Default);
        }

        [Fact]
        public void Passwords_go_to_the_keyring_not_the_file()
        {
            Assert.Equal(0, Cli(null, "add", "kr1", "-c", "Server=s1;User Id=app;Password=\"s3;cret'x\"").Code);
            var saved = ConnectionStore.Load(_path).Connections["kr1"];
            Assert.DoesNotContain("s3;cret", File.ReadAllText(_path));
            Assert.Contains("${keyring:kr1}", saved);
            Assert.Equal("s3;cret'x", FakeKeyring.Instance.Secrets["kr1"]);
            // Whoever uses the connection gets the real password back.
            var info = Schema.SsmsConnectionInfo.FromConnectionString(saved, null);
            Assert.Null(info.Unsupported);
            Assert.Equal("s3;cret'x", new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(info.ConnectionString).Password);

            Assert.Equal(0, Cli(null, "remove", "kr1").Code);
            Assert.False(FakeKeyring.Instance.Secrets.ContainsKey("kr1"));
        }

        [Fact]
        public void Without_a_keyring_the_file_is_used_only_when_asked()
        {
            FakeKeyring.Instance.Broken = "no keyring service is running";
            try
            {
                var (code, output) = Cli(null, "add", "kr2", "-c", "Server=s1;User Id=app;Password=pw", "--no-test");
                Assert.Equal(1, code);
                Assert.Contains("no keyring service is running", output);
                Assert.Contains("--plain-password", output);
                Assert.False(File.Exists(_path));

                Assert.Equal(0, Cli(null, "add", "kr2", "-c", "Server=s1;User Id=app;Password=pw", "--no-test", "--plain-password").Code);
                Assert.Contains("Password=pw", ConnectionStore.Load(_path).Connections["kr2"]);

                // A reference whose password can't be fetched fails where the string is used (a background thread),
                // with the reason; it is never sent to the server as an empty password. Describing the connection
                // (lists, hover) needs no keyring at all.
                var info = Schema.SsmsConnectionInfo.FromConnectionString("Server=s1;User Id=app;Password=${keyring:kr2}", null);
                Assert.Null(info.Unsupported);
                Assert.Equal("s1", info.Server);
                Assert.Contains("no keyring service is running", Assert.Throws<InvalidOperationException>(() => info.ConnectionString).Message);
            }
            finally
            {
                FakeKeyring.Instance.Broken = null;
            }
            var gone = Schema.SsmsConnectionInfo.FromConnectionString("Server=s1;User Id=app;Password=${keyring:gone}", null);
            Assert.Contains("no password for 'gone'", Assert.Throws<InvalidOperationException>(() => gone.ConnectionString).Message);
        }

        [Fact]
        public void A_password_changed_in_the_keyring_is_used_without_a_restart()
        {
            Cli(null, "add", "kr5", "-c", "Server=s1;User Id=app;Password=one", "--no-test");
            var info = Schema.SsmsConnectionInfo.FromConnectionString(ConnectionStore.Load(_path).Connections["kr5"], null);
            Assert.Contains("Password=one", info.ConnectionString);
            FakeKeyring.Instance.Secrets["kr5"] = "two";
            Assert.Contains("Password=two", info.ConnectionString);
            // The same connection with a new password is still the same connection to the metadata cache.
            Assert.True(info.SameAs(Schema.SsmsConnectionInfo.FromConnectionString(ConnectionStore.Load(_path).Connections["kr5"], null)));
        }

        [Fact]
        public void One_keyring_entry_may_serve_two_connections()
        {
            Cli(null, "add", "kr6", "-c", "Server=s1;User Id=app;Password=shared", "--no-test");
            // A second connection that points at the first one's entry neither moves nor copies it.
            Assert.Equal(0, Cli(null, "add", "kr7", "-c", "Server=s2;User Id=app;Password=${keyring:kr6}", "--no-test").Code);
            Assert.Equal("shared", FakeKeyring.Instance.Secrets["kr6"]);
            Assert.False(FakeKeyring.Instance.Secrets.ContainsKey("kr7"));
            Assert.Equal(0, Cli(null, "keyring").Code);
            Assert.Equal("shared", FakeKeyring.Instance.Secrets["kr6"]);

            // Removing one keeps the entry the other still uses; removing the last one removes it.
            Cli(null, "remove", "kr6");
            Assert.Equal("shared", FakeKeyring.Instance.Secrets["kr6"]);
            Cli(null, "remove", "kr7");
            Assert.False(FakeKeyring.Instance.Secrets.ContainsKey("kr6"));
        }

        [Fact]
        public void A_password_the_connection_stops_using_leaves_the_keyring()
        {
            Cli(null, "add", "kr8", "-c", "Server=s1;User Id=app;Password=old", "--no-test");
            Assert.True(FakeKeyring.Instance.Secrets.ContainsKey("kr8"));
            Cli(null, "add", "kr8", "-c", "Server=s1;Integrated Security=true", "--no-test");
            Assert.False(FakeKeyring.Instance.Secrets.ContainsKey("kr8"));
        }

        [Fact]
        public void A_password_that_only_looks_like_a_reference_is_still_protected()
        {
            Assert.True(SecretStore.IsPlain("Xy${7Qp"));
            Assert.False(SecretStore.IsPlain("${env:SHOP_PW}"));
            Assert.False(SecretStore.IsPlain("${keyring:dev}"));
            Assert.False(SecretStore.IsPlain(""));
            Cli(null, "add", "kr9", "-c", "Server=s1;User Id=app;Password=Xy${7Qp", "--no-test");
            Assert.DoesNotContain("Xy${7Qp", File.ReadAllText(_path));
            Assert.Equal("Xy${7Qp", FakeKeyring.Instance.Secrets["kr9"]);
        }

        [Theory]
        [InlineData("[]")]
        [InlineData("5")]
        [InlineData("\"text\"")]
        public void Json_of_the_wrong_shape_is_reported_like_broken_json(string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            File.WriteAllText(_path, content);
            var (code, output) = Cli(null, "list");
            Assert.Equal(1, code);
            Assert.Contains("not a JSON object", output);
            Assert.Equal(1, Cli(null, "add", "dev", "-c", Dev, "--no-test").Code);
            Assert.Equal(content, File.ReadAllText(_path));
        }

        [Fact]
        public void Settings_sections_of_the_wrong_type_count_as_missing()
        {
            var settings = SqlSense.Settings.SqlSenseSettings.FromJson(JsonNode.Parse("{ \"formatting\": \"upper\", \"general\": 5, \"suggestions\": [], \"connections\": 1 }"));
            Assert.True(settings.Enabled);
            Assert.Equal(4, settings.Format.IndentSize);
            Assert.Empty(settings.Connections);
            Assert.True(SqlSense.Settings.SqlSenseSettings.FromJson(JsonNode.Parse("[1, 2]")).Enabled);
        }

        [Fact]
        public void The_keyring_command_moves_passwords_left_in_the_file()
        {
            Cli(null, "add", "kr3", "-c", "Server=s1;User Id=app;Password=old", "--no-test", "--plain-password");
            Cli(null, "add", "kr4", "-c", "Server=s1;User Id=app;Password=${env:X}", "--no-test");
            var (code, output) = Cli(null, "keyring");
            Assert.Equal(0, code);
            Assert.Contains("Moved 1 password", output);
            var store = ConnectionStore.Load(_path);
            Assert.Contains("${keyring:kr3}", store.Connections["kr3"]);
            Assert.Contains("${env:X}", store.Connections["kr4"]);
            Assert.Equal("old", FakeKeyring.Instance.Secrets["kr3"]);
        }

        [Fact]
        public void The_file_is_private_to_its_owner()
        {
            Cli(null, "add", "dev", "-c", Dev);
            if (OperatingSystem.IsWindows()) return;
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_path));
        }

        [Fact]
        public void Answers_build_the_connection_string()
        {
            // name, server, database, SQL login?, login, password, trust certificate?
            var (code, output) = Cli("dev\nsql01,1433\nShop\ny\napp\ns3;cret\ny\n", "add");
            Assert.Equal(0, code);
            Assert.Contains("OK: fake server", output);
            Assert.DoesNotContain("s3;cret", output);
            var saved = ConnectionStore.Load(_path).Connections["dev"];
            var info = Schema.SsmsConnectionInfo.FromConnectionString(saved, null);
            Assert.Equal("sql01,1433", info.Server);
            Assert.Equal("Shop", info.Database);
            Assert.Equal("app", info.User);
            Assert.Contains("s3;cret", info.ConnectionString);
        }

        [Fact]
        public void An_empty_password_becomes_an_environment_reference()
        {
            Cli("\n\n\n\n\nSHOP_PW\n\n", "add", "dev", "--no-test");
            Assert.Contains("Password=${env:SHOP_PW}", ConnectionStore.Load(_path).Connections["dev"]);
            Environment.SetEnvironmentVariable("SHOP_PW", "a;b'c");
            var info = Schema.SsmsConnectionInfo.FromConnectionString(ConnectionStore.Load(_path).Connections["dev"], null);
            Assert.Equal("a;b'c", new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(info.ConnectionString).Password);
        }

        [Fact]
        public void A_connection_that_fails_its_test_is_not_saved_unless_asked()
        {
            var (code, output) = Cli(null, "add", "x", "-c", "Server=down;User Id=a;Password=b");
            Assert.Equal(1, code);
            Assert.Contains("no route to host", output);
            Assert.False(File.Exists(_path));

            Assert.Equal(0, Cli(null, "add", "x", "-c", "Server=down;User Id=a;Password=b", "--no-test").Code);
            Assert.Equal(1, Cli(null, "test", "x").Code);
            Assert.Equal(1, Cli(null, "add", "y", "-c", "Server=a;Authentication=Active Directory Interactive").Code);
        }

        [Fact]
        public void A_damaged_file_is_reported_not_overwritten()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            File.WriteAllText(_path, "{ not json");
            var (code, output) = Cli(null, "add", "dev", "-c", Dev, "--no-test");
            Assert.Equal(1, code);
            Assert.Contains("not valid JSON", output);
            Assert.Equal("{ not json", File.ReadAllText(_path));
        }

        // ---------------------------------------------------------------- in the editor

        private TestClient ClientWithSaved()
        {
            Cli(null, "add", "dev", "-c", Dev, "--no-test");
            Cli(null, "add", "prod", "-c", Prod, "--no-test");
            return new TestClient(connectionsPath: _path);
        }

        [Fact]
        public void Names_complete_after_the_directive()
        {
            using (var c = ClientWithSaved())
            {
                var r = c.Complete("-- sqlsense: |\nSELECT 1", " ");
                var items = ((JsonArray)r["items"]).ToList();
                Assert.Equal(new[] { "dev", "prod" }, items.Select(i => (string)i["label"]));
                Assert.Contains("dev1", (string)items[0]["detail"]);
                Assert.Contains("(default)", (string)items[0]["detail"]);
                Assert.DoesNotContain("Password", items.Select(i => i.ToJsonString()).Aggregate(string.Concat));

                var edit = ((JsonArray)c.Complete("--sqlsense:pr|od\nSELECT 1")["items"])[1]["textEdit"];
                Assert.Equal(11, (int)edit["range"]["start"]["character"]);
                Assert.Equal(15, (int)edit["range"]["end"]["character"]);
            }
        }

        [Fact]
        public void Settings_connections_join_the_saved_ones_and_win()
        {
            Cli(null, "add", "dev", "-c", Dev, "--no-test");
            var settings = new JsonObject
            {
                ["sqlSense"] = new JsonObject
                {
                    ["connections"] = new JsonObject { ["dev"] = "Server=fromsettings;User Id=a;Password=b", ["qa"] = "Server=qa1;User Id=a;Password=b" },
                },
            };
            using (var c = new TestClient(settings: settings, connectionsPath: _path))
            {
                var items = (JsonArray)c.Complete("-- sqlsense: |")["items"];
                Assert.Equal(new[] { "dev", "qa" }, items.Select(i => (string)i["label"]));
                Assert.Contains("fromsettings", (string)items[0]["detail"]);
            }
        }

        [Fact]
        public void An_action_on_the_first_line_switches_the_file()
        {
            using (var c = ClientWithSaved())
            {
                JsonArray Actions(string text, int line)
                {
                    c.Open(text);
                    return (JsonArray)c.Request("textDocument/codeAction", new JsonObject
                    {
                        ["textDocument"] = new JsonObject { ["uri"] = TestClient.Uri },
                        ["range"] = TestText.Range(line, 0, line, 0),
                        ["context"] = new JsonObject { ["diagnostics"] = new JsonArray() },
                    });
                }

                var plain = "SELECT 1\nFROM t";
                var action = Assert.Single(Actions(plain, 0));      // dev is the default already
                Assert.Contains("'prod'", (string)action["title"]);
                Assert.Equal("-- sqlsense: prod\nSELECT 1\nFROM t", TestText.Apply(plain, action["edit"]["changes"][TestClient.Uri]));
                Assert.Empty(Actions(plain, 1));

                var chosen = "SELECT 0;\n-- sqlsense: prod\nSELECT 1";
                action = Assert.Single(Actions(chosen, 1));
                Assert.Equal("SELECT 0;\n-- sqlsense: dev\nSELECT 1", TestText.Apply(chosen, action["edit"]["changes"][TestClient.Uri]));
            }
        }

        [Fact]
        public void Hovering_the_directive_describes_the_connection()
        {
            using (var c = ClientWithSaved())
            {
                var text = "-- sqlsense: prod\nSELECT 1";
                c.Open(text);
                var hover = c.Request("textDocument/hover", new JsonObject
                {
                    ["textDocument"] = new JsonObject { ["uri"] = TestClient.Uri },
                    ["position"] = TestText.Position(text, 14),
                });
                var value = (string)hover["contents"]["value"];
                Assert.Contains("`prod`", value);
                Assert.Contains("prod1  database Shop  login reader", value);
                Assert.Contains("metadata loaded", value);   // the test schema

                c.Open("-- sqlsense: nope\nSELECT 1");
                hover = c.Request("textDocument/hover", new JsonObject
                {
                    ["textDocument"] = new JsonObject { ["uri"] = TestClient.Uri },
                    ["position"] = TestText.Position(text, 14),
                });
                Assert.Contains("not found. Known: dev, prod", (string)hover["contents"]["value"]);
            }
        }
    }

    public class QueryRunnerTests
    {
        [Fact]
        public void Batches_split_on_go_lines_with_their_line_numbers()
        {
            var batches = QueryRunner.SplitBatches("SELECT 1;\nGO\n\nSELECT 'GO';\n  go 3 -- again\nPRINT 'x'\nGO\n");
            Assert.Equal(3, batches.Count);
            Assert.Equal("SELECT 1;\n", batches[0].Text);
            Assert.Equal(1, batches[0].FirstLine);
            Assert.Equal(3, batches[1].FirstLine);
            Assert.Equal(3, batches[1].Count);
            Assert.Contains("'GO'", batches[1].Text);
            Assert.Equal(6, batches[2].FirstLine);
            Assert.Single(QueryRunner.SplitBatches("SELECT category FROM goods\r\nGO\r\n"));
            // A count too large for a number runs the batch once instead of throwing.
            Assert.Equal(1, Assert.Single(QueryRunner.SplitBatches("SELECT 1\nGO 99999999999\n")).Count);
        }

        [Fact]
        public void Tables_align_and_numbers_go_right()
        {
            var output = new StringWriter { NewLine = "\n" };
            QueryRunner.WriteTable(output, new[] { "Id", "Name", "" }, new[] { true, false, false }, new List<string[]>
            {
                new[] { "1", "Ann", "NULL" },
                new[] { "1200", "Bartholomew", "x" },
            });
            Assert.Equal(
                "Id   | Name        | (no name)\n" +
                "-----+-------------+----------\n" +
                "   1 | Ann         | NULL\n" +
                "1200 | Bartholomew | x\n", output.ToString());
        }

        [Fact]
        public void Values_print_on_one_line()
        {
            Assert.Equal("NULL", QueryRunner.FormatValue(null));
            Assert.Equal("a b c", QueryRunner.FormatValue("a\r\nb\tc"));
            Assert.Equal("2026-03-04", QueryRunner.FormatValue(new DateTime(2026, 3, 4)));
            Assert.Equal("2026-03-04 05:06:07", QueryRunner.FormatValue(new DateTime(2026, 3, 4, 5, 6, 7)));
            Assert.Equal("1.50", QueryRunner.FormatValue(1.50m));
            Assert.Equal("1", QueryRunner.FormatValue(true));
            Assert.Equal("0x0AFF", QueryRunner.FormatValue(new byte[] { 10, 255 }));
            Assert.Equal(60, QueryRunner.FormatValue(new string('x', 500)).Length);
        }

        [Fact]
        public void The_connection_line_counts_only_where_the_editor_looks_for_it()
        {
            Assert.Equal("prod", Server.DirectiveIn("-- header\n-- sqlsense: prod\nSELECT 1").Groups["name"].Value);
            Assert.False(Server.DirectiveIn(new string('-', 2100) + "\n-- sqlsense: prod\nSELECT 1").Success);
        }

        [Fact]
        public void Scripts_keep_their_encoding()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sqlsense-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var path = Path.Combine(dir, "a.sql");
                void RoundTrip(byte[] bytes, string expectedText)
                {
                    File.WriteAllBytes(path, bytes);
                    var text = TextFile.Read(path, out var encoding);
                    Assert.Equal(expectedText, text);
                    TextFile.Write(path, text, encoding);
                    Assert.Equal(bytes, File.ReadAllBytes(path));
                }
                RoundTrip(System.Text.Encoding.UTF8.GetBytes("SELECT N'Hà Nội'"), "SELECT N'Hà Nội'");
                RoundTrip(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(System.Text.Encoding.UTF8.GetBytes("SELECT N'Hà'")).ToArray(), "SELECT N'Hà'");
                RoundTrip(new byte[] { 0xFF, 0xFE }.Concat(System.Text.Encoding.Unicode.GetBytes("SELECT N'Hà'")).ToArray(), "SELECT N'Hà'");
                // Windows-1252 (not valid UTF-8): é is one byte, and every byte survives a save.
                RoundTrip(new byte[] { (byte)'\'', 0xE9, 0x81, (byte)'\'' }, "'é\u0081'");
                RoundTrip(Array.Empty<byte>(), "");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void Without_a_connection_it_says_how_to_get_one()
        {
            var output = new StringWriter();
            var missing = Path.Combine(Path.GetTempPath(), "sqlsense-tests-no-such-file.json");
            Assert.Equal(1, new QueryRunner(output, missing).Run(new[] { "--sql", "SELECT 1" }));
            Assert.Contains("sqlsense-ls connection add", output.ToString());
        }
    }
}
