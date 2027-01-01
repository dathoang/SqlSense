using System;
using System.Collections.Generic;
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
        // One line at a time, without its line end (no Multiline): "^" and "$" are the ends of what Match is handed.
        private static readonly Regex GoLine = new Regex(@"^[ \t]*GO(?:[ \t]+(?<count>\d+))?[ \t]*(?:--.*)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // What a line starts in. Above zero: that many block comments are open (they nest).
        private const int Code = 0, InString = -1, InQuoted = -2, InBracket = -3;

        /// <summary>
        /// Splits a script on GO lines, as SSMS does; empty batches are dropped. A GO line inside a block comment, a
        /// string or a delimited name that runs over lines is text, not a separator: splitting there would send the
        /// rest of a commented-out script to the server as live statements. The server is the judge of what a comment
        /// or a string is, so this reads the script the way it does (and not as the colouring does, which ends a
        /// delimited name with its line).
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
            var state = Code;
            var line = 1;
            for (var at = 0; at < script.Length; line++)
            {
                // A line ends with \n, \r\n or a \r alone (the editor shows each as a line break).
                var end = script.IndexOfAny(LineEnds, at);
                if (end < 0) end = script.Length;
                var next = end >= script.Length ? end : script[end] == '\r' && end + 1 < script.Length && script[end + 1] == '\n' ? end + 2 : end + 1;
                var go = state == Code ? GoLine.Match(script, at, end - at) : Match.Empty;
                if (go.Success)
                {
                    // "GO 99999999999" doesn't fit a number; it runs once, as a GO without a count.
                    Add(at, go.Groups["count"].Success && int.TryParse(go.Groups["count"].Value, out var count) ? count : 1);
                    start = next;
                    startLine = line + 1;
                }
                else state = After(script, at, end, state);
                at = next;
            }
            Add(script.Length, 1);
            return batches;
        }

        private static readonly char[] LineEnds = { '\n', '\r' };

        /// <summary>The state after the line script[at, end), which starts in <paramref name="state"/>.</summary>
        private static int After(string script, int at, int end, int state)
        {
            for (var i = at; i < end; i++)
            {
                var c = script[i];
                var two = i + 1 < end ? script[i + 1] : '\0';
                if (state > 0)
                {
                    if (c == '/' && two == '*') { state++; i++; }
                    else if (c == '*' && two == '/') { state--; i++; }
                }
                else if (state == InString) { if (c == '\'') state = Code; } // '' closes and opens again: the same
                else if (state == InQuoted) { if (c == '"') state = Code; }
                else if (state == InBracket)
                {
                    if (c != ']') continue;
                    if (two == ']') i++; // ]] is a ] in the name
                    else state = Code;
                }
                else if (c == '-' && two == '-') return Code; // the rest of the line is a comment
                else if (c == '/' && two == '*') { state = 1; i++; }
                else if (c == '\'') state = InString;
                else if (c == '"') state = InQuoted;
                else if (c == '[') state = InBracket;
            }
            return state;
        }
    }
}
