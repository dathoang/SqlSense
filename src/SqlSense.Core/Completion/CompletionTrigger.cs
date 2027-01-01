using System;
using SqlSense.Core.Analysis;

namespace SqlSense.Core.Completion
{
    /// <summary>
    /// Decides whether a typed character should open the suggestion list by itself. Hosts whose editor asks for
    /// suggestions on trigger characters (the language server) call this; Ctrl+Space never needs it.
    /// </summary>
    public static class CompletionTrigger
    {
        /// <summary>Characters, besides letters, that can open the list.</summary>
        public static readonly string[] Characters = { ".", " ", "@", "#", "[" };

        private static readonly string[] WordsBeforeSpace =
        {
            "FROM", "JOIN", "EXEC", "EXECUTE", "INTO", "UPDATE", "USE", "APPLY", "ON",
            "PROCEDURE", "PROC", "FUNCTION", "VIEW", "TRIGGER",
            "ROLE", "USER", "LOGIN", "MEMBER", "SCHEMA", "DATABASE", "TO", "AUTHORIZATION",
            "BACKUP", "RESTORE", "DBCC", "LOG", "INDEX", "STATISTICS", "REFERENCES", "COLUMN", "CONSTRAINT",
            "WHERE", "HAVING", "BY",
        };

        /// <param name="text">The document with <paramref name="ch"/> already typed.</param>
        /// <param name="caret">Offset right after the typed character.</param>
        public static bool ShouldTrigger(string text, int caret, char ch)
        {
            if (string.IsNullOrEmpty(text) || caret <= 0 || caret > text.Length) return false;
            if (ch == '.') return true;
            if (ch == ' ')
            {
                var lineStart = text.LastIndexOfAny(new[] { '\r', '\n' }, caret - 1) + 1;
                var before = text.Substring(lineStart, caret - lineStart).TrimEnd();
                if (EndsWithWord(before, "AS"))
                {
                    // "FROM dbo.Customers AS " → its alias; "CAST(x AS " → data types; not after CREATE … AS.
                    var ctx = ContextAnalyzer.Analyze(text, caret);
                    return ctx.Kind == ContextKind.AliasName && ctx.AliasTarget != null || ctx.Kind == ContextKind.DataType;
                }
                foreach (var w in WordsBeforeSpace)
                    if (EndsWithWord(before, w)) return true;
                return false;
            }
            if (!(char.IsLetter(ch) || ch == '_' || ch == '@' || ch == '#' || ch == '[')) return false;
            // Only at the start of a word, so the list doesn't reopen in the middle of one.
            var p = caret - 2;
            return p < 0 || !ContextAnalyzer.IsWordChar(text[p]) && text[p] != '.';
        }

        private static bool EndsWithWord(string text, string word) =>
            text.EndsWith(word, StringComparison.OrdinalIgnoreCase)
            && (text.Length == word.Length || !ContextAnalyzer.IsWordChar(text[text.Length - word.Length - 1]));
    }
}
