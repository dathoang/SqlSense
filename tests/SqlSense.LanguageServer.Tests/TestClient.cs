using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using SqlSense.Core.Tests;
using SqlSense.Settings;

namespace SqlSense.LanguageServer.Tests
{
    /// <summary>A minimal LSP client talking to a <see cref="Server"/> over in-memory pipes.</summary>
    internal sealed class TestClient : IDisposable
    {
        public const string Uri = "file:///test.sql";

        private readonly Pipe _toServer = new Pipe();
        private readonly Pipe _fromServer = new Pipe();
        private readonly Stream _write;
        private readonly Stream _read;
        private readonly Thread _thread;
        private int _nextId;
        private int _version;

        public TestClient(bool withSchema = true, JsonObject settings = null, JsonObject capabilities = null, string connectionsPath = null)
        {
            SqlSenseSettings.Update(new SqlSenseSettings());
            // Never the developer's own saved connections.
            Server = new Server(_toServer.Reader.AsStream(), _fromServer.Writer.AsStream(),
                connectionsPath ?? Path.Combine(Path.GetTempPath(), "sqlsense-tests-no-such-file.json"));
            if (withSchema)
            {
                var schema = TestSchema.Create();
                Server.SchemaOverride = (doc, offset) => schema;
            }
            else Server.SchemaOverride = (doc, offset) => null;
            _write = _toServer.Writer.AsStream();
            _read = _fromServer.Reader.AsStream();
            _thread = new Thread(() => ExitCode = Server.Run()) { IsBackground = true };
            _thread.Start();

            InitializeResult = Request("initialize", new JsonObject
            {
                ["clientInfo"] = new JsonObject { ["name"] = "tests" },
                ["capabilities"] = capabilities ?? new JsonObject
                {
                    ["workspace"] = new JsonObject { ["applyEdit"] = true },
                    ["textDocument"] = new JsonObject
                    {
                        ["completion"] = new JsonObject { ["completionItem"] = new JsonObject { ["snippetSupport"] = true } },
                    },
                },
                ["initializationOptions"] = settings,
            });
            Notify("initialized", new JsonObject());
        }

        public Server Server { get; }
        public JsonNode InitializeResult { get; }
        public int? ExitCode { get; private set; }

        /// <summary>Notifications and requests the server sent, in order.</summary>
        public List<JsonObject> Received { get; } = new List<JsonObject>();

        public void Open(string text, string uri = Uri)
        {
            _version = 1;
            Notify("textDocument/didOpen", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri, ["languageId"] = "sql", ["version"] = 1, ["text"] = text },
            });
        }

        public void Change(int startLine, int startCharacter, int endLine, int endCharacter, string text, string uri = Uri)
        {
            Notify("textDocument/didChange", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = ++_version },
                ["contentChanges"] = new JsonArray(new JsonObject
                {
                    ["range"] = TestText.Range(startLine, startCharacter, endLine, endCharacter),
                    ["text"] = text,
                }),
            });
        }

        /// <summary>Opens the text ("|" marks the caret) and asks for suggestions there.</summary>
        public JsonNode Complete(string textWithCaret, string triggerCharacter = null)
        {
            var caret = textWithCaret.IndexOf('|');
            var text = textWithCaret.Remove(caret, 1);
            Open(text);
            return Request("textDocument/completion", new JsonObject
            {
                ["textDocument"] = new JsonObject { ["uri"] = Uri },
                ["position"] = TestText.Position(text, caret),
                ["context"] = triggerCharacter == null
                    ? new JsonObject { ["triggerKind"] = 1 }
                    : new JsonObject { ["triggerKind"] = 2, ["triggerCharacter"] = triggerCharacter },
            });
        }

        public JsonNode Request(string method, JsonNode parameters)
        {
            var id = Interlocked.Increment(ref _nextId);
            Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
            return WaitFor(id);
        }

        /// <summary>Sends a request without waiting; pair with <see cref="WaitFor"/>.</summary>
        public int Post(string method, JsonNode parameters)
        {
            var id = Interlocked.Increment(ref _nextId);
            Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
            return id;
        }

        public JsonNode WaitFor(int id)
        {
            while (true)
            {
                var message = Read() ?? throw new EndOfStreamException("The server closed the connection.");
                if (message["method"] == null && (int?)message["id"] == id)
                {
                    if (message["error"] != null) throw new InvalidOperationException(message["error"].ToJsonString());
                    return message["result"];
                }
                Handle(message);
            }
        }

        public JsonObject WaitForError(int id)
        {
            while (true)
            {
                var message = Read() ?? throw new EndOfStreamException("The server closed the connection.");
                if (message["method"] == null && (int?)message["id"] == id) return message["error"] as JsonObject;
                Handle(message);
            }
        }

        /// <summary>Reads until the server sends this method (a notification or a request, which is answered).</summary>
        public JsonObject WaitForMethod(string method)
        {
            var seen = Received.LastOrDefault(m => (string)m["method"] == method);
            while (seen == null)
            {
                var message = Read() ?? throw new EndOfStreamException("The server closed the connection.");
                Handle(message);
                if ((string)message["method"] == method) seen = message;
            }
            return seen;
        }

        private void Handle(JsonObject message)
        {
            if (message["method"] == null) return;
            Received.Add(message);
            if (message["id"] == null) return;
            // A request from the server: edits are applied, anything else acknowledged.
            var result = (string)message["method"] == "workspace/applyEdit" ? new JsonObject { ["applied"] = true } : null;
            Send(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = message["id"].DeepClone(), ["result"] = result });
        }

        public void Notify(string method, JsonNode parameters) =>
            Send(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });

        private void Send(JsonObject message)
        {
            var body = Encoding.UTF8.GetBytes(message.ToJsonString());
            var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
            _write.Write(header, 0, header.Length);
            _write.Write(body, 0, body.Length);
            _write.Flush();
        }

        private JsonObject Read()
        {
            var length = -1;
            var line = new StringBuilder();
            while (true)
            {
                var b = _read.ReadByte();
                if (b < 0) return null;
                if (b == '\r') continue;
                if (b != '\n')
                {
                    line.Append((char)b);
                    continue;
                }
                if (line.Length == 0) break;
                var header = line.ToString();
                if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(header.Substring(15).Trim());
                line.Clear();
            }
            var body = new byte[length];
            var read = 0;
            while (read < length)
            {
                var n = _read.Read(body, read, length - read);
                if (n <= 0) return null;
                read += n;
            }
            return (JsonObject)JsonNode.Parse(body);
        }

        public void Shutdown()
        {
            Request("shutdown", null);
            Notify("exit", null);
            _thread.Join(TimeSpan.FromSeconds(5));
        }

        public void Dispose()
        {
            _toServer.Writer.Complete();
            _thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    internal static class TestText
    {
        public static JsonObject Position(string text, int offset)
        {
            var line = 0;
            var lineStart = 0;
            for (var i = 0; i < offset; i++)
            {
                if (text[i] != '\n') continue;
                line++;
                lineStart = i + 1;
            }
            return new JsonObject { ["line"] = line, ["character"] = offset - lineStart };
        }

        public static JsonObject Range(int startLine, int startCharacter, int endLine, int endCharacter) => new JsonObject
        {
            ["start"] = new JsonObject { ["line"] = startLine, ["character"] = startCharacter },
            ["end"] = new JsonObject { ["line"] = endLine, ["character"] = endCharacter },
        };

        /// <summary>Applies text edits as an editor would (ranges refer to the original text).</summary>
        public static string Apply(string text, JsonNode edits)
        {
            var doc = new Documents.Document("x", 0, text);
            foreach (var e in ((JsonArray)edits).OrderByDescending(e => (int)e["range"]["start"]["line"]).ThenByDescending(e => (int)e["range"]["start"]["character"]))
            {
                var start = doc.OffsetAt((int)e["range"]["start"]["line"], (int)e["range"]["start"]["character"]);
                var end = doc.OffsetAt((int)e["range"]["end"]["line"], (int)e["range"]["end"]["character"]);
                text = text.Substring(0, start) + (string)e["newText"] + text.Substring(end);
            }
            return text;
        }
    }
}
