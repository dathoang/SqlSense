using System;

namespace SqlSense.Schema
{
    /// <summary>Progress of metadata loads, reported by SchemaService; the server passes it on as work-done progress.</summary>
    internal static class SchemaStatus
    {
        public const string Loading = "loading";
        public const string Ready = "ready";
        public const string Failed = "error";

        /// <summary>Receives (state, label of the load, message).</summary>
        public static Action<string, string, string> Sink { get; set; }

        public static void Started(string label) => Sink?.Invoke(Loading, label, $"loading metadata for {label}…");

        public static void Finished(string label, string result)
        {
            // SchemaService words its failure for SSMS, menu path included.
            var failed = result.StartsWith("couldn't", StringComparison.Ordinal);
            var paren = result.LastIndexOf(" (Tools", StringComparison.Ordinal);
            Sink?.Invoke(failed ? Failed : Ready, label, failed && paren > 0 ? result.Substring(0, paren) : result);
        }
    }
}
