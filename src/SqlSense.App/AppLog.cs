using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Threading;
using SqlSense.Diagnostics;

namespace SqlSense.App
{
    /// <summary>
    /// The app's log file (~/.local/state/sqlsense/studio.log): what the engine and the metadata loader report, and any
    /// exception nothing else caught. An exception on the UI thread is logged and the app carries on; one that takes
    /// the process down is at least written here first. All of it only once <see cref="Start"/> has run, which the
    /// program's entry point does: anything else that hosts the app (the tests) writes no file, and an exception on
    /// its UI thread stays an exception.
    /// </summary>
    internal static class AppLog
    {
        private static readonly object Gate = new object();
        private static bool _watching;

        /// <summary>Where the log is once started; the state file lives in the same directory.</summary>
        public static string DefaultFilePath => Path.Combine(
            Environment.GetEnvironmentVariable("XDG_STATE_HOME") is string state && state.Length > 0
                ? state
                : OperatingSystem.IsWindows()
                    ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state"),
            "sqlsense", "studio.log");

        /// <summary>The file written to; null until <see cref="Start"/>.</summary>
        public static string FilePath { get; private set; }

        /// <summary>True once exceptions on the UI thread are logged instead of raised.</summary>
        public static bool Watching => _watching;

        /// <summary>Shown in the status bar when something was logged as an error.</summary>
        public static event Action<string> Problem;

        /// <summary>Once, from the program's entry point.</summary>
        public static void Start()
        {
            if (FilePath != null) return;
            var path = DefaultFilePath;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                // One previous session's worth is enough to look into a problem.
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // No log file; the app still works.
            }
            FilePath = path;
            Log.Sink = (type, message) => Write(type == 1 ? "error" : "info", message);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Write("FATAL", e.ExceptionObject?.ToString());
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Write("error", "Background task: " + e.Exception);
                e.SetObserved();
            };
            Write("info", $"SqlSense Studio {typeof(AppLog).Assembly.GetName().Version} started");
        }

        /// <summary>Call once the UI thread exists. Does nothing in a process that never called <see cref="Start"/>.</summary>
        public static void WatchUiThread()
        {
            if (FilePath == null || _watching) return;
            _watching = true;
            Dispatcher.UIThread.UnhandledException += (s, e) =>
            {
                Write("error", "UI thread: " + e.Exception);
                Problem?.Invoke(e.Exception.GetType().Name + ": " + e.Exception.Message + "  (details in " + FilePath + ")");
                e.Handled = true;
            };
        }

        public static void Write(string level, string message)
        {
            var path = FilePath;
            if (path == null) return;
            try
            {
                lock (Gate) File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level}: {message}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Logging must never be the reason something fails.
            }
        }
    }
}
