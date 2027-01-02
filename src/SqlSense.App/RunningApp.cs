using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SqlSense.Diagnostics;

namespace SqlSense.App
{
    /// <summary>
    /// How a file opened from the file manager gets to the window that is already open, as a tab, instead of to a
    /// window of its own. Every running app listens on a socket of its own in one directory of the user's;
    /// a program started with files offers them to those, the one used last first, and ends when one took them.
    /// The request is the full paths, a NUL after each; the answer is one byte, sent once the files are open.
    /// </summary>
    internal sealed class RunningApp : IDisposable
    {
        private const string Extension = ".sock";
        private const int MaxRequest = 1024 * 1024;
        private const byte Accepted = 1;

        /// <summary>How long to wait for a window that is there but does not answer, before opening one here.</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

        private readonly Socket _socket;
        private readonly string _path;
        private readonly Func<string[], Task<bool>> _open;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();

        private RunningApp(Socket socket, string path, Func<string[], Task<bool>> open)
        {
            _socket = socket;
            _path = path;
            _open = open;
        }

        /// <summary>The session's own directory where there is one (Linux), else one next to the log.</summary>
        public static string DefaultDirectory =>
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is string runtime && runtime.Length > 0
                ? Path.Combine(runtime, "sqlsense")
                : Path.Combine(Path.GetDirectoryName(AppLog.DefaultFilePath), "run");

        /// <summary>
        /// Takes files from programs started later. <paramref name="open"/> is called on a background thread and says
        /// whether the files were taken. Null when it can't listen: files then open in windows of their own.
        /// </summary>
        public static RunningApp Listen(string directory, Func<string[], Task<bool>> open, string name = null)
        {
            Socket socket = null;
            try
            {
                // Only this user may connect: it is the directory that keeps others out.
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
                else
                {
                    const UnixFileMode mine = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                    Directory.CreateDirectory(directory, mine);
                    File.SetUnixFileMode(directory, mine);
                }
                var path = Path.Combine(directory, (name ?? Environment.ProcessId.ToString()) + Extension);
                // Left by a process that had the same number and did not end in an orderly way.
                File.Delete(path);
                socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                socket.Bind(new UnixDomainSocketEndPoint(path));
                socket.Listen(16);
                var app = new RunningApp(socket, path, open);
                _ = Task.Run(app.AcceptAsync);
                return app;
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                socket?.Dispose();
                Log.Info("Files opened from outside will open in a new window: " + ex.Message);
                return null;
            }
        }

        /// <summary>The window was used just now: it is the one that files go to.</summary>
        public void Touch()
        {
            try
            {
                File.SetLastWriteTimeUtc(_path, DateTime.UtcNow);
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                // Only the choice between several windows depends on it.
            }
        }

        /// <summary>Offers the files to the apps that are running; true when one has opened them.</summary>
        public static bool Send(string directory, IReadOnlyCollection<string> files, TimeSpan timeout)
        {
            if (files.Count == 0) return false;
            string[] sockets;
            byte[] request;
            try
            {
                if (!Directory.Exists(directory)) return false;
                sockets = Directory.GetFiles(directory, "*" + Extension).OrderByDescending(File.GetLastWriteTimeUtc).ToArray();
                // The other program has a current directory of its own.
                request = Encoding.UTF8.GetBytes(string.Concat(files.Select(f => Path.GetFullPath(f) + "\0")));
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                return false;
            }
            return request.Length <= MaxRequest && sockets.Any(s => Offer(s, request, timeout));
        }

        private static bool Offer(string path, byte[] request, TimeSpan timeout)
        {
            try
            {
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                socket.SendTimeout = socket.ReceiveTimeout = (int)timeout.TotalMilliseconds;
                socket.Connect(new UnixDomainSocketEndPoint(path));
                for (var sent = 0; sent < request.Length;) sent += socket.Send(request, sent, request.Length - sent, SocketFlags.None);
                socket.Shutdown(SocketShutdown.Send);
                var answer = new byte[1];
                return socket.Receive(answer) == 1 && answer[0] == Accepted;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                // No one listens there any more: the app was ended without closing.
                Delete(path);
                return false;
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                return false;
            }
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    using var client = await _socket.AcceptAsync(_stop.Token);
                    await AnswerAsync(client);
                }
                catch (Exception ex) when (ex is OperationCanceledException || IsExpected(ex))
                {
                    // This request failed, or the app is closing; a pause, so that a broken socket can't spin.
                    if (!_stop.IsCancellationRequested) await Task.Delay(100);
                }
                catch (Exception ex)
                {
                    Log.Error("Opening files from outside", ex);
                }
            }
        }

        private async Task AnswerAsync(Socket client)
        {
            // A program that connects and then says nothing must not keep the next one waiting.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(DefaultTimeout);
            using var request = new MemoryStream();
            var buffer = new byte[4096];
            int read;
            while ((read = await client.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, limit.Token)) > 0)
            {
                request.Write(buffer, 0, read);
                if (request.Length > MaxRequest) return;
            }
            var text = Encoding.UTF8.GetString(request.GetBuffer(), 0, (int)request.Length);
            // Without its last NUL the request was cut short.
            if (!text.EndsWith('\0')) return;
            var files = text.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (files.Length == 0 || !await _open(files)) return;
            await client.SendAsync(new[] { Accepted }.AsMemory(), SocketFlags.None, _stop.Token);
        }

        public void Dispose()
        {
            if (_stop.IsCancellationRequested) return;
            _stop.Cancel();
            _socket.Dispose();
            Delete(_path);
        }

        private static void Delete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                // Found refused and removed the next time.
            }
        }

        /// <summary>ArgumentException: a directory too long for a socket's address; ObjectDisposedException: closing.</summary>
        private static bool IsExpected(Exception ex) =>
            ex is IOException || ex is UnauthorizedAccessException || ex is SocketException || ex is ArgumentException
            || ex is ObjectDisposedException || ex is PlatformNotSupportedException;
    }
}
