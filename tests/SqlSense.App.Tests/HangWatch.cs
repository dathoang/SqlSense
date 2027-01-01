using System;
using System.Reflection;
using System.Threading;
using Xunit.v3;

// Every test of this assembly is watched: see HangWatch.
[assembly: SqlSense.App.Tests.HangWatch]

namespace SqlSense.App.Tests
{
    /// <summary>How long a test may take before it counts as hung.</summary>
    internal static class TestLimits
    {
        /// <summary>
        /// For <c>[AvaloniaFact(Timeout = TestLimits.Async)]</c> on a test that awaits: xUnit fails the test by
        /// name and the run goes on. xUnit has this for async tests only (on a test that returns nothing the timeout
        /// does nothing), so the others have <see cref="HangWatch"/> alone. Generous: the slowest of them
        /// takes about a second.
        /// </summary>
        public const int Async = 60_000;

        /// <summary>
        /// For any test at all, in seconds. Well above the slowest one (the large script in ColorizerTests: 2 s, and
        /// 40 s was seen on a machine with every core taken several times over), and short enough to speak before an
        /// outer limit on the whole run does (dotnet test notices a stopped test process up to a minute late).
        /// </summary>
        public const int Any = 120;
    }

    /// <summary>
    /// A test that never ends must not leave <c>dotnet test</c> waiting for good with nothing to say which test it was:
    /// the UI thread all of them share is then blocked or waiting, and no later test can run. After
    /// <see cref="TestLimits.Any"/> seconds in one test the run is stopped, with the name of the test on the error
    /// output. (A timeout of xUnit's own cannot do this for a test that blocks: it only stops waiting for it.) The last
    /// test's timer is still set when the run ends, which is well before it is due.
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly)]
    internal sealed class HangWatchAttribute : BeforeAfterTestAttribute
    {
        /// <summary>The exit code of a run stopped for a hung test.</summary>
        public const int ExitCode = 86;

        private static readonly object Gate = new object();
        private static Timer _timer;
        private static string _running;

        public override void Before(MethodInfo methodUnderTest, IXunitTest test) => Watch(test.TestDisplayName);

        /// <summary>
        /// What follows a test is watched too, until the next one starts: the Avalonia runner then runs every job left
        /// on the UI thread, and a job that posts itself again keeps it there for good.
        /// </summary>
        public override void After(MethodInfo methodUnderTest, IXunitTest test) => Watch("what runs after " + test.TestDisplayName);

        private static void Watch(string what)
        {
            lock (Gate)
            {
                _timer?.Dispose();
                _running = what;
                _timer = new Timer(Expired, what, TimeSpan.FromSeconds(Seconds), Timeout.InfiniteTimeSpan);
            }
        }

        /// <summary>SQLSENSE_TEST_HANG_SECONDS overrides the limit (a slower machine, or trying the watch itself).</summary>
        private static int Seconds =>
            int.TryParse(Environment.GetEnvironmentVariable("SQLSENSE_TEST_HANG_SECONDS"), out var seconds) && seconds > 0 ? Math.Min(seconds, 24 * 3600) : TestLimits.Any;

        private static void Expired(object state)
        {
            var name = (string)state;
            // Someone is looking at it: a breakpoint is not a hang.
            if (System.Diagnostics.Debugger.IsAttached) return;
            // A timer that fired as its test ended: that test is not what is running any more.
            lock (Gate) if (!ReferenceEquals(_running, name)) return;
            var message = $"SqlSense.App.Tests: HUNG TEST: {name} was still running after {Seconds} s. The run is stopped here; the tests after it did not run.";
            try
            {
                // dotnet test shows the runner's diagnostic messages, not the test process's error output.
                try { Xunit.TestContext.Current.SendDiagnosticMessage(message); } catch (Exception) { }
                Console.Error.WriteLine(message);
                Console.Error.Flush();
            }
            finally
            {
                // Leaving waits for what runs at exit, which may need the thread that is stuck: then the hard way.
                new Thread(() =>
                {
                    Thread.Sleep(5000);
                    Environment.FailFast(message);
                }) { IsBackground = true }.Start();
                Environment.Exit(ExitCode);
            }
        }
    }
}
