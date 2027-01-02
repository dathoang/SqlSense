using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using SqlSense.App.Views;
using Xunit;

namespace SqlSense.App.Tests
{
    /// <summary>A file opened while the app is running goes to the open window, as a tab.</summary>
    public class RunningAppTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

        private static string SocketDirectory(TempFiles files) => Path.Combine(files.Root, "run");

        private static string Script(TempFiles files, string name)
        {
            var path = Path.Combine(files.Root, name);
            File.WriteAllText(path, "SELECT 1");
            return path;
        }

        [AvaloniaFact(Timeout = TestLimits.Async)]
        public async Task A_file_opened_from_outside_is_a_tab_of_the_open_window()
        {
            using var files = new TempFiles();
            var directory = SocketDirectory(files);
            string a = Script(files, "a.sql"), b = Script(files, "b c.sql"), c = Script(files, "\u0111\u01a1n.sql");
            var window = new MainWindow(files.Load(), new[] { a });
            window.TakeFilesFromOutside(directory);
            window.Show();

            Assert.True(await Task.Run(() => RunningApp.Send(directory, new[] { Path.GetRelativePath(Directory.GetCurrentDirectory(), b), c }, Wait)));
            Assert.Equal(3, window.TabCount);
            Assert.Equal(c, window.Active.FilePath);

            // Open already: its tab comes to the front.
            Assert.True(await Task.Run(() => RunningApp.Send(directory, new[] { a }, Wait)));
            Assert.Equal(3, window.TabCount);
            Assert.Equal(a, window.Active.FilePath);

            window.CloseWithoutAsking();
            Assert.Empty(Directory.GetFiles(directory));
            Assert.False(await Task.Run(() => RunningApp.Send(directory, new[] { a }, Wait)));
        }

        [Fact]
        public void With_nothing_running_or_nothing_to_open_nothing_is_sent()
        {
            using var files = new TempFiles();
            var directory = SocketDirectory(files);
            Assert.False(RunningApp.Send(directory, new[] { "a.sql" }, Wait));
            using var app = RunningApp.Listen(directory, f => Task.FromResult(true));
            Assert.NotNull(app);
            Assert.False(RunningApp.Send(directory, Array.Empty<string>(), Wait));
        }

        [Fact]
        public void The_window_used_last_is_asked_first_and_the_next_one_when_it_refuses()
        {
            using var files = new TempFiles();
            var directory = SocketDirectory(files);
            var asked = new List<string>();
            var refuses = false;
            using var one = RunningApp.Listen(directory, f => { lock (asked) asked.Add("one"); return Task.FromResult(!refuses); }, "1");
            using var two = RunningApp.Listen(directory, f => { lock (asked) asked.Add("two"); return Task.FromResult(true); }, "2");
            File.SetLastWriteTimeUtc(Path.Combine(directory, "2.sock"), DateTime.UtcNow.AddMinutes(-1));
            one.Touch();
            Assert.True(RunningApp.Send(directory, new[] { "a.sql" }, Wait));
            Assert.Equal(new[] { "one" }, asked);
            refuses = true;
            Assert.True(RunningApp.Send(directory, new[] { "a.sql" }, Wait));
            Assert.Equal(new[] { "one", "one", "two" }, asked);
        }

        [Fact]
        public void A_window_that_does_not_answer_or_is_gone_does_not_keep_the_file()
        {
            using var files = new TempFiles();
            var directory = SocketDirectory(files);
            var never = new TaskCompletionSource<bool>();
            using (RunningApp.Listen(directory, f => never.Task, "hung"))
                Assert.False(RunningApp.Send(directory, new[] { "a.sql" }, TimeSpan.FromMilliseconds(200)));
            never.SetResult(false);

            // What a killed process leaves: a socket no one listens on. It is cleared away.
            var left = Path.Combine(directory, "gone.sock");
            using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                socket.Bind(new UnixDomainSocketEndPoint(left));
                Assert.False(RunningApp.Send(directory, new[] { "a.sql" }, Wait));
            }
            Assert.False(File.Exists(left));
        }
    }
}
