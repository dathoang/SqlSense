using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using SqlSense.Core.Language;

namespace SqlSense.Data.Connections
{
    /// <summary>One batch of a script: the text between GO lines.</summary>
    internal sealed class ScriptBatch
    {
        public string Text;

        /// <summary>Line of the script (1-based) the batch starts on, for error positions.</summary>
        public int FirstLine;

        /// <summary>Times to run it ("GO 5").</summary>
        public int Count = 1;
    }

    internal static class ScriptBatches
    {
        // One line at a time (no Multiline): "^" and "$" are the ends of the line handed to Match.
        private static readonly Regex GoLine = new Regex(@"^[ \t]*GO(?:[ \t]+(?<count>\d+))?[ \t]*(?:--.*)?\r?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>
        /// Splits a script on GO lines, as SSMS does; empty batches are dropped. A GO line inside a block comment or
        /// a string that runs over lines is text, not a separator: splitting there would send the second half of a
        /// commented-out script to the server as live statements.
        /// </summary>
        public static List<ScriptBatch> Split(string script)
        {
            var batches = new List<ScriptBatch>();
            var start = 0;
            var startLine = 1;
            void Add(int end, int count)
            {
                var text = script.Substring(start, end - start);
                if (text.Trim().Length == 0) return;
                batches.Add(new ScriptBatch { Text = text, FirstLine = startLine, Count = Math.Max(1, count) });
            }
            var state = 0; // SqlClassifier's: 0 in code, above 0 inside block comments, InString inside a string
            var line = 1;
            for (var at = 0; at < script.Length; line++)
            {
                var end = script.IndexOf('\n', at);
                if (end < 0) end = script.Length;
                var go = state == 0 ? GoLine.Match(script, at, end - at) : Match.Empty;
                var next = Math.Min(end + 1, script.Length);
                if (go.Success)
                {
                    // "GO 99999999999" doesn't fit a number; it runs once, as a GO without a count.
                    Add(at, go.Groups["count"].Success && int.TryParse(go.Groups["count"].Value, out var count) ? count : 1);
                    start = next;
                    startLine = line + 1;
                }
                else state = SqlClassifier.ScanLine(script, at, end - at, state);
                at = next;
            }
            Add(script.Length, 1);
            return batches;
        }
    }
}
