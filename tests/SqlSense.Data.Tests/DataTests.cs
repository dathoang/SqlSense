using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using SqlSense.Data.Connections;
using SqlSense.Schema;
using SqlSense.Settings;
using Xunit;

namespace SqlSense.Data.Tests
{
    /// <summary>A scratch folder per test class instance, removed afterwards.</summary>
    public abstract class WithFolder : IDisposable
    {
        protected readonly string Folder = Path.Combine(Path.GetTempPath(), "sqlsense-data-tests-" + Guid.NewGuid().ToString("N"));
        protected string StorePath => Path.Combine(Folder, "connections.json");

        protected WithFolder() => Directory.CreateDirectory(Folder);

        public void Dispose()
        {
            FakeKeyring.Instance.Broken = null;
            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
        }
    }

    [Collection("keyring")]
    public class ConnectionStoreTests : WithFolder
    {
        private const string Dev = "Server=dev1;Database=Shop;User Id=app;Password=${env:NOPE};TrustServerCertificate=true";

        [Fact]
        public void Connections_and_the_default_survive_a_save()
        {
            var store = new ConnectionStore(StorePath);
            store.Connections["dev"] = Dev;
            store.Connections["prod"] = "Server=prod1;Integrated Security=true";
            store.Default = "DEV";
            store.Save();

            var loaded = ConnectionStore.Load(StorePath);
            Assert.Equal(new[] { "dev", "prod" }, loaded.Connections.Keys);
            Assert.Equal(Dev, loaded.Connections["Dev"]);   // names ignore case
            Assert.Equal("dev", loaded.Default);

            loaded.Default = "gone";
            loaded.Save();
            Assert.Null(ConnectionStore.Load(StorePath).Default);
        }

        [Fact]
        public void A_missing_file_is_an_empty_store()
        {
            var store = ConnectionStore.Load(Path.Combine(Folder, "nothing", "connections.json"));
            Assert.Empty(store.Connections);
            store.Connections["a"] = Dev;
            store.Save();   // creates the folder
            Assert.Single(ConnectionStore.Load(store.FilePath).Connections);
        }

        [Fact]
        public void The_file_is_private_to_its_owner()
        {
            var store = new ConnectionStore(StorePath);
            store.Connections["dev"] = Dev;
            store.Save();
            if (OperatingSystem.IsWindows()) return;
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(StorePath));
        }

        [Theory]
        [InlineData("{ not json", "not valid JSON")]
        [InlineData("[]", "not a JSON object")]
        [InlineData("5", "not a JSON object")]
        public void A_damaged_file_is_reported_not_read_as_empty(string content, string expected)
        {
            File.WriteAllText(StorePath, content);
            Assert.Contains(expected, Assert.Throws<InvalidDataException>(() => ConnectionStore.Load(StorePath)).Message);
            Assert.Equal(content, File.ReadAllText(StorePath));
        }

        [Fact]
        public void Entries_of_the_wrong_type_are_skipped()
        {
            File.WriteAllText(StorePath, "{ // comment\n \"default\": 5, \"connections\": { \"a\": \"Server=s\", \"b\": 1, \"c\": null }, }");
            var store = ConnectionStore.Load(StorePath);
            Assert.Equal(new[] { "a" }, store.Connections.Keys);
            Assert.Null(store.Default);
        }
    }

    [Collection("keyring")]
    public class ConnectionInfoTests : WithFolder
    {
        [Fact]
        public void A_connection_string_becomes_server_database_and_login()
        {
            var info = SsmsConnectionInfo.FromConnectionString("Server=sql01,1433;Database=Shop;User Id=app;Password=p", null);
            Assert.Null(info.Unsupported);
            Assert.Equal("sql01,1433", info.Server);
            Assert.Equal("Shop", info.Database);
            Assert.Equal("app", info.User);
            Assert.Contains("Application Name=SqlSense", info.ConnectionString);

            var other = SsmsConnectionInfo.FromConnectionString("Server=sql01,1433;Database=Shop;User Id=app;Password=p", "Other");
            Assert.Equal("Other", other.Database);
            Assert.Equal("Other", new SqlConnectionStringBuilder(other.ConnectionString).InitialCatalog);
            Assert.False(info.SameAs(other));
            Assert.True(info.SameAs(SsmsConnectionInfo.FromConnectionString("Server=sql01,1433;Database=Shop;User Id=app;Password=p", null)));
        }

        [Fact]
        public void What_cannot_be_used_says_why()
        {
            Assert.Contains("could not be read", SsmsConnectionInfo.FromConnectionString("Nonsense=1", null).Unsupported);
            Assert.Contains("no server", SsmsConnectionInfo.FromConnectionString("Database=x;User Id=a;Password=b", null).Unsupported);
            Assert.Contains("Entra", SsmsConnectionInfo.FromConnectionString("Server=a;Authentication=Active Directory Interactive", null).Unsupported);
            Assert.Contains("Entra", SsmsConnectionInfo.FromConnectionString("Server=a", null).Unsupported);
            Assert.Null(SsmsConnectionInfo.FromConnectionString("Server=a;Integrated Security=true", null).Unsupported);
        }

        [Fact]
        public void Environment_variables_keep_passwords_out_of_files()
        {
            Environment.SetEnvironmentVariable("SQLSENSE_TEST_PW", "a;b'c");
            Environment.SetEnvironmentVariable("SQLSENSE_TEST_HOST", "db7");
            var info = SsmsConnectionInfo.FromConnectionString("Server=${env:SQLSENSE_TEST_HOST};User Id=app;Password=${env:SQLSENSE_TEST_PW}", null);
            Assert.Equal("db7", info.Server);
            // Expanded after parsing: a ';' or quote in the value can't break the string apart.
            Assert.Equal("a;b'c", new SqlConnectionStringBuilder(info.ConnectionString).Password);
            Assert.Equal("", SsmsConnectionInfo.ExpandEnvironment("${env:SQLSENSE_TEST_UNSET}"));
            Assert.Equal("x${env:9bad}", SsmsConnectionInfo.ExpandEnvironment("x${env:9bad}"));
        }
    }

    [Collection("keyring")]
    public class KeyringTests : WithFolder
    {
        private static string Password(string connectionString) => new SqlConnectionStringBuilder(connectionString).Password;

        [Fact]
        public void A_password_moves_to_the_keyring_and_comes_back_when_the_connection_is_used()
        {
            var secured = SecretStore.Protect("kr1", "Server=s1;User Id=app;Password=\"s3;cret'x\"");
            Assert.Equal("${keyring:kr1}", Password(secured));
            Assert.DoesNotContain("s3;cret", secured);
            Assert.Equal("s3;cret'x", FakeKeyring.Instance.Secrets["kr1"]);

            var info = SsmsConnectionInfo.FromConnectionString(secured, null);
            Assert.Null(info.Unsupported);
            Assert.Equal("s3;cret'x", Password(info.ConnectionString));
            // Nothing to move the second time.
            Assert.Equal(secured, SecretStore.Protect("kr1", secured));
        }

        [Fact]
        public void A_password_changed_in_the_keyring_is_used_without_a_restart()
        {
            var secured = SecretStore.Protect("kr2", "Server=s1;User Id=app;Password=one");
            var info = SsmsConnectionInfo.FromConnectionString(secured, null);
            Assert.Equal("one", Password(info.ConnectionString));
            FakeKeyring.Instance.Secrets["kr2"] = "two";
            Assert.Equal("two", Password(info.ConnectionString));
            // The same connection with a new password is still the same connection to the metadata cache.
            Assert.True(info.SameAs(SsmsConnectionInfo.FromConnectionString(secured, null)));
        }

        [Fact]
        public void A_keyring_that_cannot_answer_fails_where_the_string_is_used_with_the_reason()
        {
            var secured = SecretStore.Protect("kr3", "Server=s1;User Id=app;Password=pw");
            FakeKeyring.Instance.Broken = "no keyring service is running";
            // Describing the connection needs no keyring; using it does, and never with an empty password instead.
            var info = SsmsConnectionInfo.FromConnectionString(secured, null);
            Assert.Null(info.Unsupported);
            Assert.Equal("s1", info.Server);
            Assert.Contains("no keyring service is running", Assert.Throws<InvalidOperationException>(() => info.ConnectionString).Message);
            Assert.Throws<SecretStoreException>(() => SecretStore.Protect("kr3b", "Server=s1;User Id=app;Password=pw"));
            FakeKeyring.Instance.Broken = null;

            var gone = SsmsConnectionInfo.FromConnectionString("Server=s1;User Id=app;Password=${keyring:gone}", null);
            Assert.Contains("no password for 'gone'", Assert.Throws<InvalidOperationException>(() => gone.ConnectionString).Message);
        }

        [Fact]
        public void Only_written_out_passwords_count_as_plain()
        {
            Assert.True(SecretStore.IsPlain("pw"));
            Assert.True(SecretStore.IsPlain("Xy${7Qp"));   // merely contains "${"
            Assert.False(SecretStore.IsPlain("${env:SHOP_PW}"));
            Assert.False(SecretStore.IsPlain("${keyring:dev}"));
            Assert.False(SecretStore.IsPlain(""));
            Assert.False(SecretStore.IsPlain(null));
            Assert.Equal("dev", SecretStore.NameIn("${keyring:dev}"));
            Assert.Null(SecretStore.NameIn("x${keyring:dev}"));

            Assert.Equal("${keyring:kr4}", Password(SecretStore.Protect("kr4", "Server=s1;User Id=app;Password=Xy${7Qp")));
            Assert.Equal("${env:X}", Password(SecretStore.Protect("kr5", "Server=s1;User Id=app;Password=${env:X}")));
            Assert.False(FakeKeyring.Instance.Secrets.ContainsKey("kr5"));
            Assert.Equal("Server=s1;Integrated Security=true", SecretStore.Protect("kr6", "Server=s1;Integrated Security=true"));
        }

        [Fact]
        public void A_rename_moves_the_entry_and_nothing_else_does()
        {
            var old = SecretStore.Protect("kr7", "Server=s1;User Id=app;Password=pw");
            var renamed = SecretStore.Protect("kr8", old, renamedFrom: "kr7");
            Assert.Equal("${keyring:kr8}", Password(renamed));
            Assert.Equal("pw", FakeKeyring.Instance.Secrets["kr8"]);
            Assert.False(FakeKeyring.Instance.Secrets.ContainsKey("kr7"));

            // A second connection that points at another's entry shares it: neither moved nor copied.
            var shared = "Server=s2;User Id=app;Password=${keyring:kr8}";
            Assert.Equal(shared, SecretStore.Protect("kr9", shared));
            Assert.Equal(shared, SecretStore.Protect("kr9", shared, renamedFrom: "other"));
            Assert.Equal("pw", FakeKeyring.Instance.Secrets["kr8"]);
            Assert.False(FakeKeyring.Instance.Secrets.ContainsKey("kr9"));
        }

        [Fact]
        public void An_entry_leaves_the_keyring_with_its_last_user()
        {
            var store = new ConnectionStore(StorePath);
            var first = store.Connections["kr10"] = SecretStore.Protect("kr10", "Server=s1;User Id=app;Password=pw");
            var second = store.Connections["kr11"] = "Server=s2;User Id=app;Password=${keyring:kr10}";

            // Still referenced by the new string, or by another connection: kept.
            SecretStore.ForgetIfDropped(first, first, store);
            store.Connections.Remove("kr10");
            SecretStore.ForgetIfDropped(first, null, store);
            Assert.True(FakeKeyring.Instance.Secrets.ContainsKey("kr10"));

            // The connection switches to Windows sign-in: nobody uses the entry any more.
            store.Connections["kr11"] = "Server=s2;Integrated Security=true";
            SecretStore.ForgetIfDropped(second, store.Connections["kr11"], store);
            Assert.False(FakeKeyring.Instance.Secrets.ContainsKey("kr10"));

            // Nothing to do, and never a throw, for strings without a reference or a keyring that is away.
            SecretStore.ForgetIfDropped(null, null, store);
            SecretStore.ForgetIfDropped("Server=s;User Id=a;Password=plain", null, store);
            FakeKeyring.Instance.Broken = "away";
            SecretStore.ForgetIfDropped("Server=s;User Id=a;Password=${keyring:kr12}", null, store);
        }

        [Fact]
        public void Passwords_left_in_the_file_are_found_and_moved_together()
        {
            var store = new ConnectionStore(StorePath);
            store.Connections["kr13"] = "Server=s1;User Id=app;Password=old";
            store.Connections["kr14"] = "Server=s1;User Id=app;Password=${env:X}";
            store.Connections["kr15"] = "Server=s1;Integrated Security=true";
            store.Connections["kr16"] = "not a connection string";
            Assert.True(SecretStore.AnyPlain(store));
            Assert.Equal(1, SecretStore.ProtectAll(store));
            Assert.False(SecretStore.AnyPlain(store));
            Assert.Equal("${keyring:kr13}", Password(store.Connections["kr13"]));
            Assert.Equal("${env:X}", Password(store.Connections["kr14"]));
            Assert.Equal("old", FakeKeyring.Instance.Secrets["kr13"]);
            Assert.Equal(0, SecretStore.ProtectAll(store));
        }

        [Fact]
        public void The_check_reports_a_working_keyring_and_a_broken_one()
        {
            Assert.Null(SecretStore.Check());
            Assert.False(FakeKeyring.Instance.Secrets.ContainsKey("sqlsense-keyring-check"));
            FakeKeyring.Instance.Broken = "no keyring service is running";
            Assert.Equal("no keyring service is running", SecretStore.Check());
        }
    }

    public class ScriptTests : WithFolder
    {
        [Fact]
        public void Batches_split_on_go_lines_with_their_line_numbers()
        {
            var batches = ScriptBatches.Split("SELECT 1;\nGO\n\nSELECT 'GO';\n  go 3 -- again\nPRINT 'x'\nGO\n");
            Assert.Equal(3, batches.Count);
            Assert.Equal("SELECT 1;\n", batches[0].Text);
            Assert.Equal(1, batches[0].FirstLine);
            Assert.Equal(3, batches[1].FirstLine);
            Assert.Equal(3, batches[1].Count);
            Assert.Contains("'GO'", batches[1].Text);
            Assert.Equal(6, batches[2].FirstLine);
            Assert.Single(ScriptBatches.Split("SELECT category FROM goods\r\nGO\r\n"));
            Assert.Empty(ScriptBatches.Split("\nGO\n  \nGO"));
            // A count too large for a number runs the batch once instead of throwing.
            Assert.Equal(1, Assert.Single(ScriptBatches.Split("SELECT 1\nGO 99999999999\n")).Count);
        }

        [Fact]
        public void A_go_line_inside_a_comment_or_a_string_is_not_a_separator()
        {
            // Splitting here would send "DELETE FROM dbo.Orders" to the server as a live statement.
            var commented = "SELECT 1\n/*\nUPDATE t SET a = 1\nGO\nDELETE FROM dbo.Orders\n*/\nSELECT 2\nGO\nSELECT 3";
            var batches = ScriptBatches.Split(commented);
            Assert.Equal(2, batches.Count);
            Assert.Equal("SELECT 1\n/*\nUPDATE t SET a = 1\nGO\nDELETE FROM dbo.Orders\n*/\nSELECT 2\n", batches[0].Text);
            Assert.Equal("SELECT 3", batches[1].Text);
            Assert.Equal(9, batches[1].FirstLine);

            // Nested comments, and a comment that closes on the GO line's own line.
            Assert.Single(ScriptBatches.Split("/* a /* b */\nGO\n*/ SELECT 1"));
            Assert.Single(ScriptBatches.Split("/*\nGO */ SELECT 1"));
            // A comment that opens and closes on one line changes nothing; one that opens after code does.
            Assert.Equal(2, ScriptBatches.Split("SELECT 1 /* x */\nGO\nSELECT 2").Count);
            Assert.Single(ScriptBatches.Split("SELECT 1 /* x\nGO\n*/"));
            // "/*" in a line comment or a string opens nothing.
            Assert.Equal(2, ScriptBatches.Split("SELECT 1 -- /* not one\nGO\nSELECT 2").Count);
            Assert.Equal(2, ScriptBatches.Split("SELECT '/*'\nGO\nSELECT 2").Count);
            // A string over several lines.
            Assert.Single(ScriptBatches.Split("SELECT 'a\nGO\nb'"));
            Assert.Equal(2, ScriptBatches.Split("SELECT 'it''s'\nGO\nSELECT 2").Count);
            // Windows line ends.
            Assert.Single(ScriptBatches.Split("/*\r\nGO\r\n*/\r\nSELECT 1\r\n"));
            Assert.Equal(2, ScriptBatches.Split("SELECT 1\r\n/* x */\r\nGO\r\nSELECT 2").Count);
            // A comment never closed: the rest is one batch, and the server says what is wrong with it.
            Assert.Single(ScriptBatches.Split("SELECT 1\n/*\nGO\nSELECT 2"));

            // Two GO lines in one comment: the old splitter sent the DELETE between them as a batch of its own.
            var two = ScriptBatches.Split("/*\nSELECT 1\nGO\nDELETE FROM dbo.Orders\nGO\nSELECT 2\n*/\nSELECT 3");
            Assert.Contains("SELECT 3", Assert.Single(two).Text);

            // Delimited names and double-quoted strings run over lines too (the server reads them so), and an
            // apostrophe inside one opens no string: the GO lines after it still separate.
            Assert.Single(ScriptBatches.Split("SELECT \"a\nGO\nb\""));
            Assert.Single(ScriptBatches.Split("SELECT [a\nGO\nb]"));
            Assert.Single(ScriptBatches.Split("SELECT [a]]\nGO\nb]"));
            Assert.Equal(3, ScriptBatches.Split("SELECT 1 AS [it\n's]\nGO\nSELECT 2\nGO\nSELECT 3").Count);
            Assert.Equal(3, ScriptBatches.Split("PRINT \"\nDon't run this twice\n\"\nGO\nDROP TABLE x\nGO\nSELECT 1").Count);
            Assert.Equal(2, ScriptBatches.Split("SELECT [a'b], \"c'd\", 'e\"f[g'\nGO\nSELECT 2").Count);
            Assert.Single(ScriptBatches.Split("SELECT N'a\nGO\nb'"));

            // Counts and line numbers next to comments and strings.
            var counted = ScriptBatches.Split("/* a\nGO 9\n*/ SELECT 'x\ny'\nGO 3\nSELECT 2");
            Assert.Equal(2, counted.Count);
            Assert.Equal(3, counted[0].Count);
            Assert.Equal(1, counted[0].FirstLine);
            Assert.Equal(6, counted[1].FirstLine);

            // A carriage return alone is a line end, as the editor shows it: nothing after a GO line is lost.
            var cr = ScriptBatches.Split("SELECT 1\rGO -- x\rSELECT 2");
            Assert.Equal(2, cr.Count);
            Assert.Equal("SELECT 2", cr[1].Text);
            Assert.Equal(3, cr[1].FirstLine);
        }

        [Fact]
        public void Scripts_keep_their_encoding()
        {
            var path = Path.Combine(Folder, "a.sql");
            void RoundTrip(byte[] bytes, string expectedText)
            {
                File.WriteAllBytes(path, bytes);
                var text = TextFile.Read(path, out var encoding);
                Assert.Equal(expectedText, text);
                TextFile.Write(path, text, encoding);
                Assert.Equal(bytes, File.ReadAllBytes(path));
            }
            RoundTrip(Encoding.UTF8.GetBytes("SELECT N'Hà Nội'"), "SELECT N'Hà Nội'");
            RoundTrip(new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("SELECT N'Hà'")).ToArray(), "SELECT N'Hà'");
            RoundTrip(new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("SELECT N'Hà'")).ToArray(), "SELECT N'Hà'");
            RoundTrip(new byte[] { 0xFE, 0xFF }.Concat(Encoding.BigEndianUnicode.GetBytes("SELECT 1")).ToArray(), "SELECT 1");
            // Windows-1252 (not valid UTF-8): é is one byte, and every byte survives a save.
            RoundTrip(new byte[] { (byte)'\'', 0xE9, 0x81, (byte)'\'' }, "'é\u0081'");
            RoundTrip(Array.Empty<byte>(), "");

            // A new file (no encoding known) is UTF-8 without a byte order mark.
            TextFile.Write(path, "é", null);
            Assert.Equal(new byte[] { 0xC3, 0xA9 }, File.ReadAllBytes(path));
        }
    }

    public class SettingsTests
    {
        [Fact]
        public void Options_are_read_by_the_names_of_the_ssms_settings()
        {
            var settings = SqlSenseSettings.FromJson(JsonNode.Parse(@"{
                ""general"": { ""folding"": false, ""schemaCacheMinutes"": 0 },
                ""suggestions"": { ""addTableAlias"": true, ""uppercaseKeywords"": false },
                ""formatting"": { ""indentSize"": 2, ""keywordCase"": ""lower"", ""leadingCommas"": true, ""collapse"": { ""caseShorterThan"": 40 } }
            }"));
            Assert.False(settings.Folding);
            Assert.True(settings.QuickInfo);
            Assert.Equal(1, settings.SchemaCacheMinutes);
            Assert.True(settings.Completion.AutoAlias);
            Assert.False(settings.Completion.UppercaseKeywords);
            Assert.Equal(2, settings.Format.IndentSize);
            Assert.Equal(SqlSense.Core.Formatting.KeywordCasing.Lower, settings.Format.KeywordCase);
            Assert.True(settings.Format.LeadingCommas);
            Assert.Equal(40, settings.Format.CollapseCaseShorterThan);
        }

        [Fact]
        public void Anything_missing_or_of_the_wrong_type_keeps_its_default()
        {
            var defaults = SqlSenseSettings.FromJson(new JsonObject());
            Assert.True(defaults.Enabled);
            Assert.Equal(4, defaults.Format.IndentSize);

            var odd = SqlSenseSettings.FromJson(JsonNode.Parse("{ \"formatting\": \"upper\", \"general\": 5, \"suggestions\": [], \"connections\": 1 }"));
            Assert.True(odd.Enabled);
            Assert.Equal(4, odd.Format.IndentSize);
            Assert.True(SqlSenseSettings.FromJson(JsonNode.Parse("[1, 2]")).Enabled);
            Assert.True(SqlSenseSettings.FromJson(null).Enabled);

            var wrong = SqlSenseSettings.FromJson(JsonNode.Parse("{ \"general\": { \"folding\": \"no\" }, \"formatting\": { \"indentSize\": \"wide\", \"keywordCase\": \"shouting\" } }"));
            Assert.True(wrong.Folding);
            Assert.Equal(4, wrong.Format.IndentSize);
            Assert.Equal(SqlSense.Core.Formatting.KeywordCasing.Upper, wrong.Format.KeywordCase);
        }
    }
}
