using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace SqlSense.LanguageServer.Documents
{
    /// <summary>
    /// An open document. Immutable: every change makes a new one, so a background task can keep the snapshot it
    /// started with. LSP positions count UTF-16 code units, which is what .NET string offsets are.
    /// </summary>
    internal sealed class Document
    {
        private int[] _lineStarts;

        public Document(string uri, int version, string text)
        {
            Uri = uri;
            Version = version;
            Text = text ?? string.Empty;
        }

        public string Uri { get; }
        public int Version { get; }
        public string Text { get; }

        /// <summary>The document's own line break (its first one), or the platform's for a single line.</summary>
        public string NewLine
        {
            get
            {
                var i = Text.IndexOfAny(new[] { '\r', '\n' });
                if (i < 0) return Environment.NewLine;
                if (Text[i] == '\n') return "\n";
                return i + 1 < Text.Length && Text[i + 1] == '\n' ? "\r\n" : "\r";
            }
        }

        private int[] LineStarts
        {
            get
            {
                if (_lineStarts != null) return _lineStarts;
                var starts = new List<int> { 0 };
                for (var i = 0; i < Text.Length; i++)
                {
                    var c = Text[i];
                    if (c == '\r')
                    {
                        if (i + 1 < Text.Length && Text[i + 1] == '\n') i++;
                        starts.Add(i + 1);
                    }
                    else if (c == '\n') starts.Add(i + 1);
                }
                return _lineStarts = starts.ToArray();
            }
        }

        public int LineCount => LineStarts.Length;

        public int LineStart(int line) => LineStarts[Math.Max(0, Math.Min(line, LineStarts.Length - 1))];

        /// <summary>End of the line's text, before its line break.</summary>
        public int LineEnd(int line)
        {
            line = Math.Max(0, Math.Min(line, LineStarts.Length - 1));
            var end = line + 1 < LineStarts.Length ? LineStarts[line + 1] : Text.Length;
            while (end > LineStarts[line] && (Text[end - 1] == '\n' || Text[end - 1] == '\r')) end--;
            return end;
        }

        /// <summary>Offset of a position; out-of-range lines and columns are clamped, as the protocol asks.</summary>
        public int OffsetAt(int line, int character)
        {
            if (line < 0) return 0;
            if (line >= LineStarts.Length) return Text.Length;
            var start = LineStarts[line];
            return Math.Min(start + Math.Max(0, character), LineEnd(line));
        }

        public (int Line, int Character) PositionAt(int offset)
        {
            offset = Math.Max(0, Math.Min(offset, Text.Length));
            var starts = LineStarts;
            int lo = 0, hi = starts.Length - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (starts[mid] <= offset) lo = mid;
                else hi = mid - 1;
            }
            return (lo, offset - starts[lo]);
        }

        public int LineAt(int offset) => PositionAt(offset).Line;

        /// <summary>The document after replacing a range (an incremental change).</summary>
        public Document Replace(int start, int end, string newText, int version)
        {
            start = Math.Max(0, Math.Min(start, Text.Length));
            end = Math.Max(start, Math.Min(end, Text.Length));
            return new Document(Uri, version, Text.Substring(0, start) + newText + Text.Substring(end));
        }
    }

    internal sealed class DocumentStore
    {
        private readonly ConcurrentDictionary<string, Document> _documents = new ConcurrentDictionary<string, Document>(StringComparer.Ordinal);

        public Document Get(string uri) => uri != null && _documents.TryGetValue(uri, out var d) ? d : null;

        public void Set(Document document) => _documents[document.Uri] = document;

        public void Remove(string uri) => _documents.TryRemove(uri, out _);
    }
}
