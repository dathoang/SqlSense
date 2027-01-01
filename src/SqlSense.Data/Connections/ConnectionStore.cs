using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SqlSense.Data.Connections
{
    /// <summary>
    /// The user's saved connections: a JSON file in the user's configuration folder, written by
    /// "sqlsense-ls connection …" and read by the server. It can hold passwords, so it is created readable by its
    /// owner only; a password can instead be left in an environment variable and referenced as ${env:NAME}.
    /// </summary>
    internal sealed class ConnectionStore
    {
        private static readonly JsonSerializerOptions Indented = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public ConnectionStore(string path)
        {
            FilePath = path;
        }

        /// <summary>SQLSENSE_CONNECTIONS, else ~/.config/sqlsense/connections.json (%APPDATA%\sqlsense on Windows).</summary>
        public static string DefaultPath
        {
            get
            {
                var overridden = Environment.GetEnvironmentVariable("SQLSENSE_CONNECTIONS");
                return !string.IsNullOrWhiteSpace(overridden)
                    ? overridden
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "sqlsense", "connections.json");
            }
        }

        public string FilePath { get; }

        /// <summary>Connection strings by name.</summary>
        public SortedDictionary<string, string> Connections { get; } = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The connection files use when they don't name one.</summary>
        public string Default { get; set; }

        /// <summary>Reads the file; a missing file is an empty store. A damaged one throws <see cref="InvalidDataException"/>.</summary>
        public static ConnectionStore Load(string path)
        {
            var store = new ConnectionStore(path);
            if (!File.Exists(path)) return store;
            JsonNode root;
            try
            {
                root = JsonNode.Parse(File.ReadAllText(path), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{path} is not valid JSON: {ex.Message}", ex);
            }
            // Valid JSON of another shape (an array, a number) is as unusable as broken JSON, and must not be saved over.
            if (!(root is JsonObject file)) throw new InvalidDataException($"{path} is not a JSON object with \"connections\".");
            if (file["connections"] is JsonObject connections)
                foreach (var pair in connections)
                    if (pair.Value is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                        store.Connections[pair.Key] = v.GetValue<string>();
            if (file["default"] is JsonValue d && d.GetValueKind() == JsonValueKind.String) store.Default = d.GetValue<string>();
            return store;
        }

        public void Save()
        {
            var connections = new JsonObject();
            foreach (var pair in Connections) connections[pair.Key] = pair.Value;
            var root = new JsonObject();
            if (!string.IsNullOrWhiteSpace(Default) && Connections.ContainsKey(Default)) root["default"] = Connections.Keys.First(k => Connections.Comparer.Compare(k, Default) == 0);
            root["connections"] = connections;

            var directory = Path.GetDirectoryName(Path.GetFullPath(FilePath));
            Directory.CreateDirectory(directory);
            // Written beside the file and moved over it, so a reader never sees half a file; private from the start.
            var temp = FilePath + ".tmp";
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var writer = new StreamWriter(temp, options))
                writer.Write(root.ToJsonString(Indented) + Environment.NewLine);
            File.Move(temp, FilePath, overwrite: true);
        }
    }

    /// <summary>The store as the server sees it: re-read when the file changes, checked at most every two seconds.</summary>
    internal sealed class ConnectionStoreWatcher
    {
        private readonly string _path;
        private readonly object _lock = new object();
        private ConnectionStore _store;
        private DateTime _stamp;
        private DateTime _checkedUtc;

        public ConnectionStoreWatcher(string path)
        {
            _path = path;
            _store = new ConnectionStore(path);
        }

        public string FilePath => _path;

        /// <summary>Set when the file could not be read; the previous contents stay in use.</summary>
        public string Error { get; private set; }

        public ConnectionStore Current
        {
            get
            {
                lock (_lock)
                {
                    var now = DateTime.UtcNow;
                    if (now - _checkedUtc < TimeSpan.FromSeconds(2)) return _store;
                    _checkedUtc = now;
                    try
                    {
                        var stamp = File.Exists(_path) ? File.GetLastWriteTimeUtc(_path) : DateTime.MinValue;
                        if (stamp == _stamp) return _store;
                        _store = ConnectionStore.Load(_path);
                        _stamp = stamp;
                        Error = null;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
                    {
                        Error = ex.Message;
                    }
                    return _store;
                }
            }
        }
    }
}
