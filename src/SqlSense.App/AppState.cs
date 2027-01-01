using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using SqlSense.Core.Completion;
using SqlSense.Core.Connections;
using SqlSense.Data.Connections;
using SqlSense.Diagnostics;
using SqlSense.Schema;
using SqlSense.Settings;

namespace SqlSense.App
{
    /// <summary>
    /// What the windows share: the saved connections, the settings, the
    /// snippets and the list of recently picked suggestions.
    /// </summary>
    internal sealed class AppState
    {
        private AppState(string connectionsPath, string settingsPath, string statePath)
        {
            ConnectionsPath = connectionsPath;
            SettingsPath = settingsPath;
            StatePath = statePath;
        }

        public string ConnectionsPath { get; }
        public string SettingsPath { get; }

        /// <summary>Where <see cref="Ui"/> is kept; null when it is not kept (a test that names its own files and no state file).</summary>
        public string StatePath { get; }

        /// <summary>What the window remembers between sessions.</summary>
        public UiState Ui { get; private set; } = new UiState();
        public ConnectionStore Connections { get; private set; }
        public CompletionHistory History { get; } = new CompletionHistory();
        public SnippetLibrary Snippets { get; private set; } = new SnippetLibrary();

        /// <summary>Most rows kept per result set; the rest are counted but not held in memory.</summary>
        public int MaxRows { get; private set; } = DefaultMaxRows;

        public const int DefaultMaxRows = 100_000;

        /// <summary>Set when a file could not be read at start-up, to show once.</summary>
        public string LoadWarning { get; private set; }

        /// <summary>~/.config/sqlsense/settings.json: the same "sqlSense" options as the other hosts, plus "app".</summary>
        public static string DefaultSettingsPath =>
            Path.Combine(Path.GetDirectoryName(ConnectionStore.DefaultPath), "settings.json");

        /// <summary>
        /// <paramref name="statePath"/> null: the user's own state file when the other two are the user's own as well,
        /// otherwise none, so that a caller with its own files never reads or writes the user's.
        /// </summary>
        public static AppState Load(string connectionsPath = null, string settingsPath = null, string statePath = null)
        {
            if (statePath == null && connectionsPath == null && settingsPath == null) statePath = UiState.DefaultPath;
            var state = new AppState(connectionsPath ?? ConnectionStore.DefaultPath, settingsPath ?? DefaultSettingsPath, statePath);
            state.Ui = UiState.Load(statePath);
            try
            {
                state.Connections = ConnectionStore.Load(state.ConnectionsPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            {
                // Keep the damaged file: nothing is saved over it until the user adds a connection.
                state.Connections = new ConnectionStore(state.ConnectionsPath);
                state.LoadWarning = ex.Message;
            }
            state.ReloadSettings();
            state.ReloadColors();
            return state;
        }

        /// <summary>True when a saved connection still has its password written in the file (saved by an earlier version).</summary>
        public bool HasPasswordsInFile => SecretStore.AnyPlain(Connections);

        /// <summary>
        /// Moves passwords still written in connections.json into the keyring. Talks to the keyring, so it belongs on a
        /// background thread; it works on its own copy of the file, and the caller then calls
        /// <see cref="ReloadConnections"/> on the UI thread. Returns what to tell the user, or null when nothing moved.
        /// </summary>
        public static string MovePasswordsToKeyring(string connectionsPath)
        {
            ConnectionStore store;
            try
            {
                store = ConnectionStore.Load(connectionsPath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            {
                return null;
            }
            if (!SecretStore.AnyPlain(store)) return null;
            string result;
            try
            {
                var moved = SecretStore.ProtectAll(store);
                result = $"Moved {moved} password{(moved == 1 ? "" : "s")} from the connections file into the keyring.";
            }
            catch (SecretStoreException ex)
            {
                // They stay where they are, and still work. Any that did move before the failure are saved below.
                result = "Passwords are still in the connections file: " + ex.Message + ".";
            }
            try
            {
                store.Save();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                result = "Could not rewrite " + connectionsPath + ": " + ex.Message;
            }
            Log.Info(result);
            return result;
        }

        /// <summary>Reads connections.json again: another program may have changed it. False when it can't be read.</summary>
        public bool ReloadConnections()
        {
            try
            {
                Connections = ConnectionStore.Load(ConnectionsPath);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
            {
                Log.Info("Connections not reloaded: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Applies one change to the file as it is now, not as it was when the app started, so connections added
        /// elsewhere in the meantime are kept.
        /// </summary>
        /// <exception cref="IOException">Also for a file that can't be read back (nothing is written then).</exception>
        public void UpdateConnections(Action<ConnectionStore> change)
        {
            ConnectionStore store;
            try
            {
                store = ConnectionStore.Load(ConnectionsPath);
            }
            catch (InvalidDataException ex)
            {
                throw new IOException(ex.Message, ex);
            }
            change(store);
            store.Save();
            Connections = store;
        }

        public void ReloadSettings()
        {
            JsonNode root = null;
            try
            {
                // A name written twice is refused here, as a mistake in the file: read leniently, it would only
                // fail later, wherever the object is first looked into.
                if (File.Exists(SettingsPath))
                    root = JsonNode.Parse(File.ReadAllText(SettingsPath), null,
                        new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException)
            {
                LoadWarning = $"{SettingsPath}: {ex.Message}";
            }
            // Anything but an object (an array, a number) counts as no settings.
            var file = root as JsonObject;
            if (root != null && file == null) LoadWarning = $"{SettingsPath}: expected a JSON object.";
            var settings = SqlSenseSettings.FromJson(file?["sqlSense"] as JsonObject ?? file ?? new JsonObject());
            SqlSenseSettings.Update(settings);
            // The folder is read once per folder, not again on every change of another setting.
            if (!string.Equals(_snippetsFolder, settings.SnippetsFolder, StringComparison.Ordinal))
            {
                Snippets = settings.LoadSnippets();
                _snippetsFolder = settings.SnippetsFolder;
            }
            // From the defaults each time: a value taken out of the file is no longer in effect.
            var app = file?["app"] as JsonObject;
            MaxRows = MaxRowsIn(app);
            ObjectsSetting = app?["objects"] is JsonValue o && o.TryGetValue(out bool objects) ? objects : (bool?)null;
        }

        private string _snippetsFolder;

        /// <summary>"maxRows" of the file's "app" object, or the default.</summary>
        public static int MaxRowsIn(JsonObject app) =>
            app?["maxRows"] is JsonValue v && v.TryGetValue(out int rows) && rows > 0 ? rows : DefaultMaxRows;

        /// <summary>One of the app's own files (settings, colour rules), which a query tab can hold as plain text.</summary>
        public bool IsAppFile(string path) => SamePath(path, SettingsPath) || SamePath(path, ColorsPath);

        public static bool SamePath(string a, string b)
        {
            try
            {
                return a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.Ordinal);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException)
            {
                return false;
            }
        }

        // ------------------------------------------------------------------ connection colours

        /// <summary>Next to connections.json: <c>server[/database] = colour</c> lines, the format SSMS's SqlSense uses.</summary>
        public string ColorsPath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ConnectionsPath)) ?? ".", "connection-colors.txt");

        public ConnectionColorRules Colors { get; private set; } = ConnectionColorRules.Empty;

        /// <summary>"app": { "objects": … } as the settings file has it; null when it doesn't say.</summary>
        public bool? ObjectsSetting { get; private set; }

        /// <summary>
        /// Whether the object list is shown at start-up: what the settings file says, when it says; otherwise as the
        /// window was left; shown when neither is known.
        /// </summary>
        public bool ShowObjects => ObjectsSetting ?? Ui.ObjectsShown ?? true;

        private const string ColorsHeader =
            "# SqlSense Studio connection colours: the tab and the status bar of a query are painted by server and database.\n" +
            "#\n" +
            "#   server[/database] = colour\n" +
            "#\n" +
            "# * and ? are wildcards; matching ignores case. A rule that names a database wins over a server-only rule;\n" +
            "# otherwise the first matching line wins. Colours: #RRGGBB, a name (Red, Orange, Green, ...) or none.\n";

        public void ReloadColors()
        {
            try
            {
                Colors = File.Exists(ColorsPath) ? ConnectionColorRules.Parse(File.ReadAllText(ColorsPath)) : ConnectionColorRules.Empty;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Colors = ConnectionColorRules.Empty;
                Log.Info("Connection colours not read: " + ex.Message);
            }
        }

        /// <summary>The colour (ARGB) of a query on this server and database; null for none.</summary>
        public uint? ColorFor(string server, string database) =>
            string.IsNullOrEmpty(server) ? null : Colors.Find(server, database ?? "")?.Argb;

        /// <summary>
        /// Writes the colour of exactly this server (<paramref name="database"/> null) or server/database into the
        /// file as it is now. <paramref name="argb"/> null writes "none"; <paramref name="remove"/> takes the line out.
        /// </summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        public void SetColor(string server, string database, uint? argb, bool remove = false)
        {
            var text = File.Exists(ColorsPath) ? File.ReadAllText(ColorsPath) : ColorsHeader;
            text = remove ? ConnectionColorRules.RemoveRule(text, server, database) : BeforeWildcards(ConnectionColorRules.SetRule(text, server, database, argb), server, database);
            Directory.CreateDirectory(Path.GetDirectoryName(ColorsPath));
            File.WriteAllText(ColorsPath, text);
            Colors = ConnectionColorRules.Parse(text);
        }

        /// <summary>
        /// The first matching line wins, so a rule for exactly this server (or this database) written after a rule
        /// with wildcards that also matches it would do nothing: its line moves up to just before that rule.
        /// </summary>
        private static string BeforeWildcards(string text, string server, string database)
        {
            if (string.IsNullOrEmpty(database)) database = null;
            var rules = ConnectionColorRules.Parse(text);
            var own = rules.FindExact(server, database);
            var first = rules.Rules.FirstOrDefault(r => (r.DatabasePattern == null) == (database == null) && r.Matches(server, database));
            if (own == null || first == null || first.Line >= own.Line) return text;
            var lines = text.Split('\n').ToList();
            var line = lines[own.Line - 1];
            lines.RemoveAt(own.Line - 1);
            lines.Insert(first.Line - 1, line);
            return string.Join("\n", lines);
        }

        /// <summary>
        /// "No colour" for a server: its own rule goes, and when a rule with wildcards still paints it, a rule saying
        /// "none" for exactly this server is written, so the choice does what it says.
        /// </summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        public void ClearServerColor(string server)
        {
            SetColor(server, null, null, remove: true);
            if (Colors.Rules.FirstOrDefault(r => r.DatabasePattern == null && r.Matches(server, null))?.Argb != null)
                SetColor(server, null, null);
        }

        /// <summary>
        /// "Same as the server" for a database: its own rule goes, and when a rule naming databases with wildcards
        /// still paints it, a rule for exactly this database is written before that one, carrying the colour the
        /// server has now ("none" when it has none), so the choice does what it says.
        /// </summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        public void UseServerColor(string server, string database)
        {
            SetColor(server, database, null, remove: true);
            if (Colors.Find(server, database ?? "")?.DatabasePattern == null) return;
            SetColor(server, database, Colors.Rules.FirstOrDefault(r => r.DatabasePattern == null && r.Matches(server, null))?.Argb);
        }

        /// <summary>The colours file, created with its explanation when there is none, for editing by hand.</summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        public string EnsureColorsFile()
        {
            if (!File.Exists(ColorsPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(ColorsPath));
                File.WriteAllText(ColorsPath, ColorsHeader);
            }
            return ColorsPath;
        }

        /// <summary>The settings file, created empty when there is none, for editing by hand.</summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        public string EnsureSettingsFile()
        {
            if (!File.Exists(SettingsPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(SettingsPath)));
                File.WriteAllText(SettingsPath, "{}" + Environment.NewLine);
            }
            return SettingsPath;
        }

        /// <summary>Writes <see cref="Ui"/>; a failure is logged, never raised (this runs while the window closes).</summary>
        public void SaveUi()
        {
            if (StatePath == null) return;
            try
            {
                // Another window of the app may have saved since this one started: the files it opened are kept.
                Ui.MergeRecent(UiState.Load(StatePath));
                Ui.Save(StatePath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Info("State not saved: " + ex.Message);
            }
        }

        public IEnumerable<string> ConnectionNames => Connections.Connections.Keys;

        /// <summary>
        /// The connection a first query starts on: the default the connections file names, when it names one; else
        /// the one last used, if it is still there; else the first.
        /// </summary>
        public string StartConnectionName =>
            !string.IsNullOrWhiteSpace(Connections.Default) && Connections.Connections.ContainsKey(Connections.Default) ? Connections.Default
            : Ui.LastConnection != null && Connections.Connections.Keys.FirstOrDefault(n => string.Equals(n, Ui.LastConnection, StringComparison.OrdinalIgnoreCase)) is string last ? last
            : DefaultConnectionName;

        public string DefaultConnectionName =>
            !string.IsNullOrWhiteSpace(Connections.Default) && Connections.Connections.ContainsKey(Connections.Default) ? Connections.Default
            : Connections.Connections.Keys.FirstOrDefault();

        /// <summary>The usable form of a saved connection, switched to <paramref name="database"/> when given; null if unknown.</summary>
        public SsmsConnectionInfo Resolve(string name, string database = null) =>
            name != null && Connections.Connections.TryGetValue(name, out var connectionString)
                ? SsmsConnectionInfo.FromConnectionString(connectionString, database)
                : null;
    }
}
