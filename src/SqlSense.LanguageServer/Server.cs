using SqlSense.Data.Connections;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SqlSense.Core.Analysis;
using SqlSense.Core.Completion;
using SqlSense.Core.Schema;
using SqlSense.Diagnostics;
using SqlSense.LanguageServer.Connections;
using SqlSense.LanguageServer.Documents;
using SqlSense.LanguageServer.Rpc;
using SqlSense.Schema;
using SqlSense.Settings;

namespace SqlSense.LanguageServer
{
    /// <summary>
    /// The language server: what SqlSense.Vsix does for SSMS, for any editor that speaks the Language Server Protocol.
    /// All language logic is SqlSense.Core's; this class translates between the protocol and Core, keeps the open
    /// documents, and knows each document's connection. As in SSMS, no request waits on the database: metadata
    /// loads in the background (SchemaService) and every feature works without it.
    /// </summary>
    internal sealed partial class Server
    {
        /// <summary>Attached to every suggestion, so the server hears which one was picked (recently-used ranking, ALTER scripting).</summary>
        public const string AcceptedCommand = "sqlsense.completionAccepted";

        public const string RefreshCommand = "sqlsense.refreshSuggestions";

        internal static readonly Regex ConnectionDirective = new Regex(@"^[ \t]*--[ \t]*sqlsense:[ \t]*(?<name>[^\s]+)",
            RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

        private readonly JsonRpcConnection _rpc;
        private readonly DocumentStore _documents = new DocumentStore();
        private readonly CompletionHistory _history = new CompletionHistory();

        /// <summary>Connections a client pushed with sqlsense/connection, by document URI ("" = every other document).</summary>
        private readonly ConcurrentDictionary<string, SsmsConnectionInfo> _pushed = new ConcurrentDictionary<string, SsmsConnectionInfo>(StringComparer.Ordinal);

        /// <summary>Connections from settings, by connection string.</summary>
        private readonly ConcurrentDictionary<string, SsmsConnectionInfo> _configured = new ConcurrentDictionary<string, SsmsConnectionInfo>(StringComparer.Ordinal);

        private readonly ConcurrentDictionary<string, bool> _reported = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, string> _progress = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        private readonly ConnectionStoreWatcher _store;
        private SnippetLibrary _snippets;
        private SqlSenseSettings _snippetsFor;
        private bool _clientShowsProgress;
        private bool _clientAppliesEdits;
        private bool _clientSnippets;
        private bool _shutdownRequested;

        public Server(Stream input, Stream output, string connectionsPath = null)
        {
            _store = new ConnectionStoreWatcher(connectionsPath ?? ConnectionStore.DefaultPath);
            _rpc = new JsonRpcConnection(input, output)
            {
                OnRequest = HandleRequest,
                OnNotification = HandleNotification,
                OnError = (what, ex) => Log.Error(what, ex),
            };
        }

        /// <summary>Tests supply the schema here instead of a database.</summary>
        internal Func<Document, int, DatabaseSchema> SchemaOverride { get; set; }

        /// <summary>Runs until the client disconnects. Exit code as the protocol defines it: 0 only after shutdown.</summary>
        public int Run()
        {
            Log.Sink = (type, message) => _rpc.Notify("window/logMessage", new JsonObject { ["type"] = type, ["message"] = message });
            SchemaStatus.Sink = OnSchemaStatus;
            try
            {
                _rpc.Run();
            }
            finally
            {
                Log.Sink = null;
                SchemaStatus.Sink = null;
            }
            return _shutdownRequested ? 0 : 1;
        }

        // ------------------------------------------------------------------ dispatch

        private JsonNode HandleRequest(string method, JsonNode p)
        {
            switch (method)
            {
                case "initialize": return Initialize(p);
                case "shutdown":
                    _shutdownRequested = true;
                    return null;
                case "textDocument/completion": return Completion(p);
                case "textDocument/hover": return Hover(p);
                case "textDocument/formatting": return Format(p, wholeDocument: true);
                case "textDocument/rangeFormatting": return Format(p, wholeDocument: false);
                case "textDocument/foldingRange": return FoldingRanges(p);
                case "textDocument/documentHighlight": return DocumentHighlights(p);
                case "textDocument/codeAction": return CodeActions(p);
                case "workspace/executeCommand": return ExecuteCommand(p);
                case "sqlsense/expandWildcard": return ExpandWildcard(p);
                default: throw new RpcException(RpcException.MethodNotFound, "Unsupported request: " + method);
            }
        }

        private void HandleNotification(string method, JsonNode p)
        {
            switch (method)
            {
                case "exit":
                    _rpc.Stop();
                    break;
                case "textDocument/didOpen":
                {
                    var td = p?["textDocument"];
                    var uri = (string)td?["uri"];
                    if (uri == null) break;
                    var doc = new Document(uri, (int?)td["version"] ?? 0, (string)td["text"]);
                    _documents.Set(doc);
                    Preload(doc);
                    break;
                }
                case "textDocument/didChange":
                    DidChange(p);
                    break;
                case "textDocument/didClose":
                {
                    var uri = (string)p?["textDocument"]?["uri"];
                    if (uri == null) break;
                    _documents.Remove(uri);
                    _pushed.TryRemove(uri, out _);
                    break;
                }
                case "textDocument/didSave":
                    RefreshAfterDdl(DocumentOf(p));
                    break;
                case "workspace/didChangeConfiguration":
                    // Clients send either the whole configuration or just our section.
                    ApplySettings(p?["settings"]?["sqlSense"] ?? p?["settings"]?["sqlsense"] ?? p?["settings"]);
                    break;
                case "sqlsense/connection":
                    SetConnection(p);
                    break;
            }
        }

        private JsonNode Initialize(JsonNode p)
        {
            var capabilities = p?["capabilities"];
            _clientShowsProgress = (bool?)capabilities?["window"]?["workDoneProgress"] == true;
            _clientAppliesEdits = (bool?)capabilities?["workspace"]?["applyEdit"] == true;
            _clientSnippets = (bool?)capabilities?["textDocument"]?["completion"]?["completionItem"]?["snippetSupport"] == true;

            var options = p?["initializationOptions"];
            Log.TraceEnabled = (bool?)options?["trace"] == true;
            ApplySettings(options?["sqlSense"] ?? options?["sqlsense"] ?? options?["settings"] ?? options);
            Log.Info($"SqlSense language server {Program.Version} for {(string)p?["clientInfo"]?["name"] ?? "an unnamed client"}.");

            return new JsonObject
            {
                ["capabilities"] = new JsonObject
                {
                    ["textDocumentSync"] = new JsonObject { ["openClose"] = true, ["change"] = 2, ["save"] = true },
                    ["completionProvider"] = new JsonObject
                    {
                        ["triggerCharacters"] = new JsonArray(CompletionTrigger.Characters.Select(c => (JsonNode)c).ToArray()),
                        ["resolveProvider"] = false,
                    },
                    ["hoverProvider"] = true,
                    ["documentFormattingProvider"] = true,
                    ["documentRangeFormattingProvider"] = true,
                    ["foldingRangeProvider"] = true,
                    ["documentHighlightProvider"] = true,
                    ["codeActionProvider"] = new JsonObject { ["codeActionKinds"] = new JsonArray("refactor.rewrite") },
                    ["executeCommandProvider"] = new JsonObject { ["commands"] = new JsonArray(AcceptedCommand, RefreshCommand) },
                },
                ["serverInfo"] = new JsonObject { ["name"] = "SqlSense", ["version"] = Program.Version },
            };
        }

        private void ApplySettings(JsonNode sqlSense)
        {
            if (!(sqlSense is JsonObject)) return;
            SqlSenseSettings.Update(SqlSenseSettings.FromJson(sqlSense));
            _configured.Clear();
            _reported.Clear();
        }

        private void DidChange(JsonNode p)
        {
            var uri = (string)p?["textDocument"]?["uri"];
            var doc = _documents.Get(uri);
            if (doc == null || !(p["contentChanges"] is JsonArray changes)) return;
            var version = (int?)p["textDocument"]["version"] ?? doc.Version + 1;
            foreach (var change in changes)
            {
                var text = (string)change?["text"] ?? string.Empty;
                if (change?["range"] is JsonObject range)
                    doc = doc.Replace(Offset(doc, range["start"]), Offset(doc, range["end"]), text, version);
                else
                    doc = new Document(uri, version, text);
            }
            _documents.Set(doc);
        }

        // ------------------------------------------------------------------ connections and schema

        /// <summary>
        /// Connections by name: the saved ones ("sqlsense-ls connection add"), then the settings' ("sqlSense.connections"),
        /// which win on the same name. The default is the settings', else the store's, else the only connection.
        /// </summary>
        internal Dictionary<string, string> KnownConnections(out string defaultName)
        {
            var settings = SqlSenseSettings.Current;
            var store = _store.Current;
            var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in store.Connections) all[pair.Key] = pair.Value;
            foreach (var pair in settings.Connections) all[pair.Key] = pair.Value;
            defaultName = !string.IsNullOrWhiteSpace(settings.DefaultConnection) ? settings.DefaultConnection
                : !string.IsNullOrWhiteSpace(store.Default) ? store.Default
                : all.Count == 1 ? all.Keys.First()
                : null;
            if (_store.Error != null && _reported.TryAdd("store:" + _store.Error, true)) Log.Info("Saved connections not read: " + _store.Error);
            return all;
        }

        /// <summary>The "-- sqlsense: name" line in the document's first lines, if any.</summary>
        internal static Match DirectiveOf(Document doc) => DirectiveIn(doc.Text);

        /// <summary>The same for any script text: the editor and "sqlsense-ls run" must agree on a file's connection.</summary>
        internal static Match DirectiveIn(string text) =>
            ConnectionDirective.Match(text.Length > 2000 ? text.Substring(0, 2000) : text);

        /// <summary>The name of the connection the document uses (its directive, else the default); null without any.</summary>
        internal string ConnectionNameFor(Document doc, Dictionary<string, string> all, string defaultName)
        {
            var directive = DirectiveOf(doc);
            return directive.Success ? directive.Groups["name"].Value : defaultName;
        }

        /// <summary>
        /// The document's connection: what the client pushed for it, else the one its "-- sqlsense: name" line picks
        /// from the known connections, else the default. Null without any.
        /// </summary>
        private SsmsConnectionInfo ConnectionFor(Document doc)
        {
            if (_pushed.TryGetValue(doc.Uri, out var pushed)) return pushed;

            var all = KnownConnections(out var defaultName);
            if (all.Count > 0)
            {
                var name = ConnectionNameFor(doc, all, defaultName);
                if (name != null)
                {
                    if (all.TryGetValue(name, out var connectionString))
                        return _configured.GetOrAdd(connectionString, cs => SsmsConnectionInfo.FromConnectionString(cs, null));
                    if (_reported.TryAdd("name:" + name, true))
                        Log.Info($"No connection named '{name}' ({string.Join(", ", all.Keys)}).");
                }
            }
            return _pushed.TryGetValue(string.Empty, out var fallback) ? fallback : null;
        }

        /// <summary>"${env:NAME}" → the environment variable.</summary>
        internal static string ExpandEnvironment(string text) => SsmsConnectionInfo.ExpandEnvironment(text);

        /// <summary>The cached schema for the document at this offset (USE statements switch database); null while it loads.</summary>
        private DatabaseSchema SchemaFor(Document doc, int offset, out SsmsConnectionInfo connection)
        {
            connection = ConnectionFor(doc);
            if (SchemaOverride != null) return SchemaOverride(doc, offset);
            return SchemaService.Get(connection, ScriptText.DatabaseFromUse(doc.Text, offset));
        }

        private DatabaseSchema SchemaFor(Document doc, int offset) => SchemaFor(doc, offset, out _);

        /// <summary>Starts loading the document's metadata as soon as it is known, so it is there for the first keystroke.</summary>
        private void Preload(Document doc)
        {
            if (SqlSenseSettings.Current.Enabled && SchemaOverride == null) SchemaService.Get(ConnectionFor(doc), null);
        }

        /// <summary>
        /// The server can't see a script being run, so saving stands in for it: a saved script that creates, alters or
        /// drops objects reloads the metadata of the databases it touches (suggestions keep the old one meanwhile).
        /// </summary>
        private void RefreshAfterDdl(Document doc)
        {
            var settings = SqlSenseSettings.Current;
            if (doc == null || !settings.Enabled || !settings.RefreshAfterDdl || SchemaOverride != null) return;
            var connection = ConnectionFor(doc);
            if (connection == null || connection.Unsupported != null) return;
            var databases = DdlDetector.ChangedDatabases(doc.Text, connection.Database);
            if (databases.Count == 0) return;
            Log.Info("Saved script changes objects; refreshing metadata for " + string.Join(", ", databases) + ".");
            foreach (var database in databases) SchemaService.Refresh(connection, database);
        }

        /// <summary>sqlsense/connection { uri?, connectionString?, database? }: a client that knows its documents' connections tells us.</summary>
        private void SetConnection(JsonNode p)
        {
            var uri = (string)p?["uri"] ?? string.Empty;
            var connectionString = (string)p?["connectionString"];
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                _pushed.TryRemove(uri, out _);
                return;
            }
            var info = SsmsConnectionInfo.FromConnectionString(connectionString, (string)p["database"]);
            if (_pushed.TryGetValue(uri, out var current) && current.SameAs(info)) return;
            _pushed[uri] = info;
            if (SqlSenseSettings.Current.Enabled && SchemaOverride == null) SchemaService.Get(info, null);
        }

        private void OnSchemaStatus(string state, string label, string message)
        {
            if (state == SchemaStatus.Loading)
            {
                if (!_clientShowsProgress) return;
                var token = "sqlsense-" + Guid.NewGuid().ToString("N");
                _progress[label] = token;
                _rpc.Request("window/workDoneProgress/create", new JsonObject { ["token"] = token });
                _rpc.Notify("$/progress", new JsonObject
                {
                    ["token"] = token,
                    ["value"] = new JsonObject { ["kind"] = "begin", ["title"] = "SqlSense", ["message"] = message, ["cancellable"] = false },
                });
                return;
            }
            if (_progress.TryRemove(label, out var started))
                _rpc.Notify("$/progress", new JsonObject { ["token"] = started, ["value"] = new JsonObject { ["kind"] = "end", ["message"] = message } });
            // SchemaService retries a failed load every minute while the document is used: say so once, then only log.
            if (state == SchemaStatus.Failed && _reported.TryAdd("failed:" + label, true)) ShowMessage(2, message);
            else if (state == SchemaStatus.Ready) _reported.TryRemove("failed:" + label, out _);
        }

        /// <summary>window/showMessage: 1 error, 2 warning, 3 info.</summary>
        private void ShowMessage(int type, string message) =>
            _rpc.Notify("window/showMessage", new JsonObject { ["type"] = type, ["message"] = "SqlSense: " + message });

        private SnippetLibrary Snippets(SqlSenseSettings settings)
        {
            if (_snippets == null || !ReferenceEquals(_snippetsFor, settings))
            {
                _snippets = settings.LoadSnippets();
                _snippetsFor = settings;
            }
            return _snippets;
        }

        // ------------------------------------------------------------------ protocol helpers

        private Document DocumentOf(JsonNode p) => _documents.Get((string)p?["textDocument"]?["uri"]);

        private static int Offset(Document doc, JsonNode position) =>
            doc.OffsetAt((int?)position?["line"] ?? 0, (int?)position?["character"] ?? 0);

        private static JsonObject Position(Document doc, int offset)
        {
            var (line, character) = doc.PositionAt(offset);
            return new JsonObject { ["line"] = line, ["character"] = character };
        }

        private static JsonObject Range(Document doc, int start, int end) =>
            new JsonObject { ["start"] = Position(doc, start), ["end"] = Position(doc, end) };

        private static JsonObject Edit(Document doc, int start, int end, string newText) =>
            new JsonObject { ["range"] = Range(doc, start, end), ["newText"] = newText };
    }
}
