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
    /// the process down is at least written here first.
    /// </summary>
    internal static class AppLog
    {
        private static readonly object Gate = new object();

        public static string FilePath { get; } = Path.Combine(
            Environment.GetEnvironmentVariable("XDG_STATE_HOME") is string state && state.Length > 0
                ? state
                : OperatingSystem.IsWindows()
                    ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state"),
            "sqlsense", "studio.log");

        /// <summary>Shown in the status bar when something was logged as an error.</summary>
        public static event Action<string> Problem;

        public static void Start()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                // One previous session's worth is enough to look into a problem.
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 512 * 1024) File.Delete(FilePath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // No log file; the app still works.
            }
            Log.Sink = (type, message) => Write(type == 1 ? "error" : "info", message);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Write("FATAL", e.ExceptionObject?.ToString());
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                Write("error", "Background task: " + e.Exception);
                e.SetObserved();
            };
            Write("info", $"SqlSense Studio {typeof(AppLog).Assembly.GetName().Version} started");
        }

        /// <summary>Call once the UI thread exists.</summary>
        public static void WatchUiThread()
        {
            Dispatcher.UIThread.UnhandledException += (s, e) =>
            {
                Write("error", "UI thread: " + e.Exception);
                Problem?.Invoke(e.Exception.GetType().Name + ": " + e.Exception.Message + "  (details in " + FilePath + ")");
                e.Handled = true;
            };
        }

        public static void Write(string level, string message)
        {
            try
            {
                lock (Gate) File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level}: {message}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Logging must never be the reason something fails.
            }
        }
    }
}
