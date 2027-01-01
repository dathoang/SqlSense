using System;

namespace SqlSense.Diagnostics
{
    /// <summary>
    /// The log the shared schema code writes to (same name as the SSMS extension's). The server forwards it to the
    /// client's output channel; until it is connected, and in tests, it goes to stderr. Safe from any thread.
    /// </summary>
    internal static class Log
    {
        public const int ErrorType = 1;
        public const int InfoType = 3;
        public const int TraceType = 4;

        /// <summary>Receives (LSP message type, text).</summary>
        public static Action<int, string> Sink { get; set; }

        public static bool TraceEnabled { get; set; }

        public static void Info(string message) => Write(InfoType, message);

        public static void Trace(string message)
        {
            if (TraceEnabled) Write(TraceType, message);
        }

        public static void Error(string message, Exception ex = null) =>
            Write(ErrorType, ex == null ? message : message + ": " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace);

        private static void Write(int type, string message)
        {
            var sink = Sink;
            if (sink != null) sink(type, message);
            else Console.Error.WriteLine(message);
        }
    }
}
