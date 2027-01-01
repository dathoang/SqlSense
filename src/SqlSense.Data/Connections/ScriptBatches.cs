using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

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
        private static readonly Regex GoLine = new Regex(@"^[ \t]*GO(?:[ \t]+(?<count>\d+))?[ \t]*(?:--.*)?\r?$",
            RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

        /// <summary>Splits a script on GO lines, as SSMS does; empty batches are dropped.</summary>
        public static List<ScriptBatch> Split(string script)
        {
            var batches = new List<ScriptBatch>();
            var start = 0;
            void Add(int end, int count)
            {
                var text = script.Substring(start, end - start);
                if (text.Trim().Length == 0) return;
                batches.Add(new ScriptBatch { Text = text, FirstLine = 1 + script.Take(start).Count(c => c == '\n'), Count = Math.Max(1, count) });
            }
            foreach (Match go in GoLine.Matches(script))
            {
                // "GO 99999999999" doesn't fit a number; it runs once, as a GO without a count.
                Add(go.Index, go.Groups["count"].Success && int.TryParse(go.Groups["count"].Value, out var count) ? count : 1);
                start = go.Index + go.Length;
                if (start < script.Length && script[start] == '\n') start++;
            }
            Add(script.Length, 1);
            return batches;
        }
    }
}
