using SqlSense.Data.Connections;
using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.SqlClient;
using SqlSense.Schema;

namespace SqlSense.LanguageServer.Connections
{
    /// <summary>
    /// "sqlsense-ls connection …": the connection manager for editors that have none. Adds, lists, tests and removes
    /// the saved connections the language server offers to SQL files.
    /// </summary>
    internal sealed class ConnectionCli
    {
        private readonly TextReader _in;
        private readonly TextWriter _out;
        private readonly string _path;
        private readonly bool _interactive;

        public ConnectionCli(TextReader input, TextWriter output, string path, bool interactive)
        {
            _in = input;
            _out = output;
            _path = path;
            _interactive = interactive;
        }

        /// <summary>Tests replace this to avoid the network: returns a description of the server, or throws.</summary>
        internal Func<SsmsConnectionInfo, string> Probe { get; set; } = ProbeServer;

        public const string Usage = @"Saved connections for the SqlSense language server.

  sqlsense-ls connection list                    show the saved connections
  sqlsense-ls connection add [name]              add or replace one (asks for server, database, login)
  sqlsense-ls connection add <name> --connection-string ""Server=…;Database=…;User Id=…;Password=…""
  sqlsense-ls connection test [name]             connect and report (default connection when no name)
  sqlsense-ls connection default <name>          the connection SQL files use unless they name another
  sqlsense-ls connection remove <name>
  sqlsense-ls connection keyring                 check the keyring; move passwords still in the file into it
  sqlsense-ls connection path                    where they are stored

Options for add: --no-test (save without connecting), --default (make it the default),
--plain-password (keep the password in the file; otherwise it goes to the desktop keyring).
A SQL file picks a connection with a comment in its first lines:  -- sqlsense: <name>";

        public int Run(string[] args)
        {
            var command = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
            var rest = args.Skip(1).ToArray();
            try
            {
                switch (command)
                {
                    case "list":
                    case "ls": return List();
                    case "add":
                    case "set": return Add(rest);
                    case "test": return Test(rest.FirstOrDefault());
                    case "default": return SetDefault(rest.FirstOrDefault());
                    case "remove":
                    case "rm": return Remove(rest.FirstOrDefault());
                    case "keyring": return Keyring();
                    case "path":
                        _out.WriteLine(_path);
                        return 0;
                    case "help":
                    case "--help":
                    case "-h":
                        _out.WriteLine(Usage);
                        return 0;
                    default:
                        _out.WriteLine("Unknown command: " + command);
                        _out.WriteLine(Usage);
                        return 2;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            {
                _out.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }

        private int List()
        {
            var store = ConnectionStore.Load(_path);
            if (store.Connections.Count == 0)
            {
                _out.WriteLine("No saved connections. Add one with: sqlsense-ls connection add");
                return 0;
            }
            var width = store.Connections.Keys.Max(k => k.Length);
            foreach (var pair in store.Connections)
            {
                var info = SsmsConnectionInfo.FromConnectionString(pair.Value, null);
                var isDefault = IsDefault(store, pair.Key);
                _out.WriteLine($"{(isDefault ? "*" : " ")} {pair.Key.PadRight(width)}  {Describe(info)}");
            }
            _out.WriteLine();
            _out.WriteLine("* = default. Use another in a file with a first-line comment:  -- sqlsense: <name>");
            return 0;
        }

        private static bool IsDefault(ConnectionStore store, string name) =>
            string.Equals(store.Default, name, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(store.Default) && store.Connections.Count == 1;

        /// <summary>Server, database and login; never the password.</summary>
        internal static string Describe(SsmsConnectionInfo info)
        {
            var text = $"{info.Server}  database {(string.IsNullOrEmpty(info.Database) ? "(login default)" : info.Database)}";
            if (!string.IsNullOrEmpty(info.User)) text += $"  login {info.User}";
            return info.Unsupported == null ? text : text + $"  [unusable: {info.Unsupported}]";
        }

        private int Add(string[] args)
        {
            string name = null, connectionString = null;
            bool test = true, makeDefault = false, plain = false;
            for (var i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--connection-string":
                    case "-c":
                        if (++i >= args.Length) return Fail("--connection-string needs a value.");
                        connectionString = args[i];
                        break;
                    case "--no-test": test = false; break;
                    case "--default": makeDefault = true; break;
                    case "--plain-password": plain = true; break;
                    default:
                        if (args[i].StartsWith("-", StringComparison.Ordinal)) return Fail("Unknown option: " + args[i]);
                        if (name != null) return Fail("Only one name, please: " + args[i]);
                        name = args[i];
                        break;
                }
            }

            var store = ConnectionStore.Load(_path);
            if (name == null)
            {
                if (!_interactive) return Fail("Give the connection a name: sqlsense-ls connection add <name> --connection-string \"…\"");
                name = Ask("Name for this connection (for example dev)", null);
            }
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsWhiteSpace)) return Fail("A connection name is one word without spaces.");

            if (connectionString == null)
            {
                if (!_interactive) return Fail("Nothing to ask on this input; pass --connection-string \"…\".");
                connectionString = AskForConnection();
                if (connectionString == null) return 1;
            }

            var info = SsmsConnectionInfo.FromConnectionString(connectionString, null);
            if (info.Unsupported != null) return Fail("This connection can't be used: " + info.Unsupported + ".");

            if (test && !TryProbe(info))
            {
                if (!_interactive || !Confirm("Save it anyway?", false))
                {
                    _out.WriteLine("Not saved.");
                    return 1;
                }
            }

            // The password goes to the desktop keyring; the file keeps a reference to it.
            if (!plain)
            {
                try
                {
                    connectionString = SecretStore.Protect(name, connectionString);
                }
                catch (SecretStoreException ex)
                {
                    _out.WriteLine("The password can't go into the keyring: " + ex.Message + ".");
                    if (!_interactive) return Fail("Not saved. Pass --plain-password to keep it in the file instead (readable by your account only).");
                    if (!Confirm("Keep it in the connections file instead (readable by your account only)?", false))
                    {
                        _out.WriteLine("Not saved.");
                        return 1;
                    }
                }
            }

            var replaced = store.Connections.TryGetValue(name, out var previous);
            store.Connections[name] = connectionString;
            SecretStore.ForgetIfDropped(previous, connectionString, store);
            if (makeDefault || store.Connections.Count == 1
                || _interactive && !IsDefault(store, name) && Confirm($"Make '{name}' the default connection?", false))
                store.Default = name;
            store.Save();
            _out.WriteLine($"{(replaced ? "Updated" : "Saved")} '{name}'{(IsDefault(store, name) ? " (default)" : "")} in {_path}");
            if (!IsDefault(store, name)) _out.WriteLine($"Use it in a SQL file with a first-line comment:  -- sqlsense: {name}");
            return 0;
        }

        private string AskForConnection()
        {
            var b = new SqlConnectionStringBuilder();
            b.DataSource = Ask("Server (host, host,port or host\\instance)", "localhost");
            b.InitialCatalog = Ask("Database", "master");
            if (Confirm("Sign in with a SQL login? (No = Windows/Kerberos sign-in)", true))
            {
                b.UserID = Ask("Login", "sa");
                var password = AskSecret("Password (empty = read it from an environment variable)");
                if (string.IsNullOrEmpty(password))
                {
                    var variable = Ask("Environment variable that holds the password", "SQLSENSE_PASSWORD");
                    password = "${env:" + variable + "}";
                }
                b.Password = password;
            }
            else b.IntegratedSecurity = true;
            // Development servers usually have a self-signed certificate, which a strict connection refuses.
            b.TrustServerCertificate = Confirm("Trust the server's certificate without checking it? (needed for self-signed certificates)", true);
            return b.ConnectionString;
        }

        private int Test(string name)
        {
            var store = ConnectionStore.Load(_path);
            name = name ?? (!string.IsNullOrWhiteSpace(store.Default) ? store.Default : store.Connections.Count == 1 ? store.Connections.Keys.First() : null);
            if (name == null) return Fail(store.Connections.Count == 0 ? "No saved connections." : "Which one? " + string.Join(", ", store.Connections.Keys));
            if (!store.Connections.TryGetValue(name, out var connectionString)) return Fail($"No connection named '{name}'.");
            var info = SsmsConnectionInfo.FromConnectionString(connectionString, null);
            if (info.Unsupported != null) return Fail($"'{name}' can't be used: {info.Unsupported}.");
            return TryProbe(info) ? 0 : 1;
        }

        private bool TryProbe(SsmsConnectionInfo info)
        {
            _out.Write($"Connecting to {info.Server}… ");
            _out.Flush();
            try
            {
                _out.WriteLine("OK: " + Probe(info));
                return true;
            }
            catch (Exception ex) when (ex is SqlException || ex is InvalidOperationException || ex is IOException || ex is TimeoutException)
            {
                _out.WriteLine("failed.");
                _out.WriteLine("  " + ex.Message.Replace("\n", "\n  "));
                return false;
            }
        }

        private static string ProbeServer(SsmsConnectionInfo info)
        {
            var b = new SqlConnectionStringBuilder(info.ConnectionString);
            if (b.ConnectTimeout > 10) b.ConnectTimeout = 10;
            using (var cn = new SqlConnection(b.ConnectionString))
            using (var cmd = new SqlCommand(
                "SELECT @@SERVERNAME, DB_NAME(), SUSER_SNAME(), CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(50)), " +
                "(SELECT COUNT(*) FROM sys.objects WHERE is_ms_shipped = 0 AND type IN ('U', 'V', 'P', 'FN', 'IF', 'TF'));", cn) { CommandTimeout = 15 })
            {
                cn.Open();
                using (var r = cmd.ExecuteReader())
                {
                    r.Read();
                    return $"{(r.IsDBNull(0) ? info.Server : r.GetString(0))} (SQL Server {r.GetString(3)}), database {r.GetString(1)}, " +
                           $"signed in as {r.GetString(2)}, {r.GetInt32(4):N0} tables, views and routines.";
                }
            }
        }

        private int SetDefault(string name)
        {
            var store = ConnectionStore.Load(_path);
            if (name == null) return Fail("Which one? " + string.Join(", ", store.Connections.Keys));
            if (!store.Connections.ContainsKey(name)) return Fail($"No connection named '{name}'.");
            store.Default = name;
            store.Save();
            _out.WriteLine($"'{name}' is now the default connection.");
            return 0;
        }

        /// <summary>Reports whether the keyring works and moves passwords still written in the file into it.</summary>
        private int Keyring()
        {
            var problem = SecretStore.Check();
            if (problem != null) return Fail("The keyring can't be used: " + problem + ".");
            _out.WriteLine("The keyring works.");
            var store = ConnectionStore.Load(_path);
            if (!SecretStore.AnyPlain(store)) return 0;
            try
            {
                var moved = SecretStore.ProtectAll(store);
                store.Save();
                _out.WriteLine($"Moved {moved} password{(moved == 1 ? "" : "s")} from {_path} into the keyring.");
                return 0;
            }
            catch (SecretStoreException ex)
            {
                store.Save();
                return Fail("Stopped: " + ex.Message + ".");
            }
        }

        private int Remove(string name)
        {
            var store = ConnectionStore.Load(_path);
            if (name == null) return Fail("Which one? " + string.Join(", ", store.Connections.Keys));
            if (!store.Connections.TryGetValue(name, out var removed)) return Fail($"No connection named '{name}'.");
            store.Connections.Remove(name);
            SecretStore.ForgetIfDropped(removed, null, store);
            if (string.Equals(store.Default, name, StringComparison.OrdinalIgnoreCase)) store.Default = null;
            store.Save();
            _out.WriteLine($"Removed '{name}'.");
            return 0;
        }

        private int Fail(string message)
        {
            _out.WriteLine(message);
            return 1;
        }

        private string Ask(string question, string fallback)
        {
            _out.Write(fallback == null ? question + ": " : $"{question} [{fallback}]: ");
            _out.Flush();
            var answer = _in.ReadLine()?.Trim();
            return string.IsNullOrEmpty(answer) ? fallback : answer;
        }

        private bool Confirm(string question, bool fallback)
        {
            var answer = Ask(question + (fallback ? " (Y/n)" : " (y/N)"), null);
            if (string.IsNullOrEmpty(answer)) return fallback;
            return answer.StartsWith("y", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Reads without echo on a real terminal.</summary>
        private string AskSecret(string question)
        {
            _out.Write(question + ": ");
            _out.Flush();
            if (!ReferenceEquals(_in, Console.In) || Console.IsInputRedirected) return _in.ReadLine();
            var sb = new StringBuilder();
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter) break;
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (sb.Length > 0) sb.Length--;
                }
                else if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
            }
            _out.WriteLine();
            return sb.ToString();
        }
    }
}
