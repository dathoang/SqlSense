using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace SqlSense.LanguageServer.Rpc
{
    /// <summary>An error reply to a request (JSON-RPC error object).</summary>
    internal sealed class RpcException : Exception
    {
        public const int MethodNotFound = -32601;
        public const int InternalError = -32603;
        public const int RequestCancelled = -32800;

        public RpcException(int code, string message) : base(message)
        {
            Code = code;
        }

        public int Code { get; }
    }

    /// <summary>
    /// JSON-RPC 2.0 over Content-Length framed streams, as the Language Server Protocol uses it. One thread reads;
    /// the caller's handles requests and notifications in the order they arrived, so a request always sees the document
    /// changes sent before it. A request cancelled while it waits in the queue is answered without running.
    /// </summary>
    internal sealed class JsonRpcConnection
    {
        private static readonly JsonSerializerOptions Compact = new JsonSerializerOptions { WriteIndented = false };

        private readonly Stream _input;
        private readonly Stream _output;
        private readonly object _writeLock = new object();
        private readonly BlockingCollection<JsonObject> _queue = new BlockingCollection<JsonObject>();
        private readonly ConcurrentDictionary<string, bool> _waiting = new ConcurrentDictionary<string, bool>();
        private readonly ConcurrentDictionary<string, bool> _cancelled = new ConcurrentDictionary<string, bool>();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonNode>> _pending =
            new ConcurrentDictionary<string, TaskCompletionSource<JsonNode>>();
        private int _nextId;
        private volatile bool _stop;

        public JsonRpcConnection(Stream input, Stream output)
        {
            _input = new BufferedStream(input, 64 * 1024);
            _output = output;
        }

        /// <summary>Handles a request; the return value is the result (null is a valid result).</summary>
        public Func<string, JsonNode, JsonNode> OnRequest { get; set; }

        public Action<string, JsonNode> OnNotification { get; set; }

        /// <summary>Unexpected failures in handlers or in the transport.</summary>
        public Action<string, Exception> OnError { get; set; }

        /// <summary>Handles messages until the input ends or <see cref="Stop"/> is called.</summary>
        public void Run()
        {
            // Reading blocks with no way to interrupt it, so it gets the background thread: after Stop() this
            // method returns at once and a read still waiting ends with the process.
            var reader = new Thread(ReadAll) { IsBackground = true, Name = "SqlSense reader" };
            reader.Start();
            try
            {
                Work();
            }
            finally
            {
                foreach (var p in _pending.Values) p.TrySetCanceled();
            }
        }

        private void ReadAll()
        {
            try
            {
                while (!_stop)
                {
                    var message = Read();
                    if (message == null) break;
                    Route(message);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is JsonException || ex is InvalidOperationException)
            {
                if (!_stop) OnError?.Invoke("Reading from the client", ex);
            }
            finally
            {
                _queue.CompleteAdding();
            }
        }

        /// <summary>Ends <see cref="Run"/> after the message being handled.</summary>
        public void Stop()
        {
            _stop = true;
            _queue.CompleteAdding();
        }

        public void Notify(string method, JsonNode parameters)
        {
            Write(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters });
        }

        /// <summary>Sends a request to the client. Never block the request thread on the returned task.</summary>
        public Task<JsonNode> Request(string method, JsonNode parameters)
        {
            var id = "s" + Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            Write(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = parameters });
            return tcs.Task;
        }

        private void Route(JsonObject message)
        {
            var method = (string)message["method"];
            var id = message["id"];
            if (method == null)
            {
                // A reply to one of our requests: completed here, so a handler awaiting it never waits on the queue.
                if (id != null && _pending.TryRemove(IdKey(id), out var tcs))
                {
                    if (message["error"] is JsonObject error) tcs.TrySetException(new RpcException((int?)error["code"] ?? 0, (string)error["message"] ?? "error"));
                    else tcs.TrySetResult(message["result"]?.DeepClone());
                }
                return;
            }
            if (method == "$/cancelRequest")
            {
                var target = message["params"]?["id"];
                if (target != null && _waiting.ContainsKey(IdKey(target))) _cancelled[IdKey(target)] = true;
                return;
            }
            if (id != null) _waiting[IdKey(id)] = true;
            try
            {
                _queue.Add(message);
            }
            catch (InvalidOperationException)
            {
                // Stopped meanwhile.
            }
        }

        private void Work()
        {
            foreach (var message in _queue.GetConsumingEnumerable())
            {
                var method = (string)message["method"];
                var id = message["id"];
                var parameters = message["params"];
                if (id == null)
                {
                    try
                    {
                        OnNotification?.Invoke(method, parameters);
                    }
                    catch (Exception ex)
                    {
                        OnError?.Invoke("Handling " + method, ex);
                    }
                    continue;
                }

                var key = IdKey(id);
                var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone() };
                try
                {
                    if (_cancelled.ContainsKey(key)) throw new RpcException(RpcException.RequestCancelled, "cancelled");
                    reply["result"] = OnRequest?.Invoke(method, parameters);
                }
                catch (RpcException ex)
                {
                    reply["error"] = new JsonObject { ["code"] = ex.Code, ["message"] = ex.Message };
                }
                catch (Exception ex)
                {
                    OnError?.Invoke("Handling " + method, ex);
                    reply["error"] = new JsonObject { ["code"] = RpcException.InternalError, ["message"] = ex.Message };
                }
                _waiting.TryRemove(key, out _);
                _cancelled.TryRemove(key, out _);
                Write(reply);
            }
        }

        private static string IdKey(JsonNode id) => id.ToJsonString();

        private JsonObject Read()
        {
            var length = -1;
            while (true)
            {
                var line = ReadHeaderLine();
                if (line == null) return null;
                if (line.Length == 0)
                {
                    if (length >= 0) break;
                    continue;
                }
                var colon = line.IndexOf(':');
                if (colon > 0 && line.Substring(0, colon).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line.Substring(colon + 1).Trim());
            }

            var body = new byte[length];
            var read = 0;
            while (read < length)
            {
                var n = _input.Read(body, read, length - read);
                if (n <= 0) return null;
                read += n;
            }
            return JsonNode.Parse(body) as JsonObject ?? new JsonObject();
        }

        private string ReadHeaderLine()
        {
            var sb = new StringBuilder();
            while (true)
            {
                var b = _input.ReadByte();
                if (b < 0) return null;
                if (b == '\n') return sb.ToString();
                if (b != '\r') sb.Append((char)b);
            }
        }

        private void Write(JsonObject message)
        {
            var body = Encoding.UTF8.GetBytes(message.ToJsonString(Compact));
            var header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length + "\r\n\r\n");
            try
            {
                lock (_writeLock)
                {
                    _output.Write(header, 0, header.Length);
                    _output.Write(body, 0, body.Length);
                    _output.Flush();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                // The client went away; Run() ends when the input closes.
            }
        }
    }
}
