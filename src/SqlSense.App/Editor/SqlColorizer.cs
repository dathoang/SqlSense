using System;
using System.Collections.Generic;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using SqlSense.App.Views;
using SqlSense.Core.Language;
using SqlSense.Diagnostics;

namespace SqlSense.App.Editor
{
    /// <summary>The colours of T-SQL, each with its value on a light and on a dark page. Null is the editor's own text colour.</summary>
    internal static class SqlColors
    {
        // Light follows SSMS (blue keywords, magenta functions, green system objects, red strings, grey operators);
        // dark follows the editors people know on a dark page.
        private static readonly Ui.Tone Keyword = new Ui.Tone("#0000FF", "#569CD6");
        private static readonly Ui.Tone OperatorKeyword = new Ui.Tone("#808080", "#569CD6");
        private static readonly Ui.Tone Function = new Ui.Tone("#C800C8", "#DCDCAA");
        private static readonly Ui.Tone SystemObject = new Ui.Tone("#1C9E4A", "#4EC9B0");
        private static readonly Ui.Tone Variable = new Ui.Tone("#00727A", "#9CDCFE");
        private static readonly Ui.Tone String = new Ui.Tone("#D00000", "#CE9178");
        private static readonly Ui.Tone Number = new Ui.Tone("#9A4D00", "#B5CEA8");
        private static readonly Ui.Tone Comment = new Ui.Tone("#008000", "#6A9955");
        private static readonly Ui.Tone Operator = new Ui.Tone("#808080", "#B4B4B4");
        private static readonly Ui.Tone TempTable = new Ui.Tone("#6F42C1", "#C586C0");

        public static Ui.Tone Of(SqlClass c)
        {
            switch (c)
            {
                case SqlClass.Keyword: return Keyword;
                case SqlClass.DataType: return Keyword;
                case SqlClass.OperatorKeyword: return OperatorKeyword;
                case SqlClass.Function: return Function;
                case SqlClass.SystemObject: return SystemObject;
                case SqlClass.Variable: return Variable;
                case SqlClass.String: return String;
                case SqlClass.Number: return Number;
                case SqlClass.Comment: return Comment;
                case SqlClass.Operator: return Operator;
                case SqlClass.Punctuation: return Operator;
                case SqlClass.TempTable: return TempTable;
                default: return null; // names, plain or delimited
            }
        }

        public static IBrush Brush(SqlClass c, bool dark)
        {
            var tone = Of(c);
            return tone == null ? null : dark ? tone.Dark : tone.Light;
        }
    }

    /// <summary>
    /// Colours the editor's T-SQL with the engine's <see cref="SqlClassifier"/>. Made for large scripts: only the lines
    /// being drawn are classified, and the one thing a line needs from the text above it (is it inside a block comment
    /// or a string?) is a number kept per line. An edit forgets those numbers from its line onward; they are worked
    /// out again, by a scan that allocates nothing per line, only as far down as something is drawn. When an edit
    /// changes what the lines below are (a comment was opened or closed) the view is drawn again, otherwise only the
    /// edited line is.
    /// </summary>
    internal sealed class SqlColorizer : DocumentColorizingTransformer
    {
        /// <summary>The state scan reads the document in pieces of this many lines, so that no piece is a large string.</summary>
        private const int ChunkLines = 2048;

        /// <summary>An edit that puts in more lines than this (opening a file) is not scanned at once: the view is simply drawn again.</summary>
        private const int MaxLinesScannedOnEdit = 2000;

        private readonly TextEditor _editor;
        private readonly List<ClassifiedSpan> _spans = new List<ClassifiedSpan>(64);
        private readonly Action<VisualLineElement>[] _paint;
        private readonly IBrush[] _brushes;

        // _states[i] is the state in which line i (from 0) starts; known for the first _states.Count lines, and the
        // entry after the last line, when there, is the state the document ends in.
        private readonly List<int> _states = new List<int> { SqlClassifier.Code };
        private TextDocument _document;
        private int _stateAfterEdit;
        private bool _dark;
        private bool _enabled = true;
        private int _failures;

        private SqlColorizer(TextEditor editor)
        {
            _editor = editor;
            var classes = (int)SqlClass.TempTable + 1;
            _brushes = new IBrush[classes];
            _paint = new Action<VisualLineElement>[classes];
            for (var i = 0; i < classes; i++)
            {
                var index = i;
                _paint[i] = element => element.TextRunProperties.SetForegroundBrush(_brushes[index]);
            }
            SetBrushes();
        }

        /// <summary>Puts the colours on an editor, in place of any syntax definition it had.</summary>
        public static SqlColorizer Install(TextEditor editor)
        {
            var colorizer = new SqlColorizer(editor);
            editor.SyntaxHighlighting = null;
            colorizer.Attach(editor.Document);
            editor.DocumentChanged += (s, e) => colorizer.Attach(editor.Document);
            editor.TextArea.TextView.LineTransformers.Add(colorizer);
            return colorizer;
        }

        /// <summary>Which page the colours are for. The caller draws the view again.</summary>
        public bool Dark
        {
            get => _dark;
            set
            {
                _dark = value;
                SetBrushes();
            }
        }

        /// <summary>
        /// Off for text that is not SQL (one of the app's own files): it keeps the editor's plain colour and no
        /// states are kept for it. The caller draws the view again.
        /// </summary>
        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (_enabled == value) return;
                _enabled = value;
                Forget(0);
            }
        }

        private void SetBrushes()
        {
            for (var i = 0; i < _brushes.Length; i++) _brushes[i] = SqlColors.Brush((SqlClass)i, _dark);
        }

        private void Attach(TextDocument document)
        {
            if (ReferenceEquals(document, _document)) return;
            if (_document != null)
            {
                _document.Changing -= OnChanging;
                _document.Changed -= OnChanged;
            }
            _document = document;
            Forget(0);
            if (document == null) return;
            document.Changing += OnChanging;
            document.Changed += OnChanged;
        }

        // ------------------------------------------------------------------ the state of each line

        /// <summary>How many lines have a known starting state (for tests).</summary>
        internal int KnownLines => _states.Count;

        /// <summary>The state line <paramref name="index"/> (from 0) starts in; the line count gives the state the document ends in.</summary>
        internal int StateAt(int index)
        {
            var document = _document;
            if (document == null || index <= 0) return SqlClassifier.Code;
            if (index > document.LineCount) index = document.LineCount;
            while (_states.Count <= index)
            {
                // The line whose starting state is the last one known, and as many after it as one piece holds.
                var first = document.GetLineByNumber(_states.Count);
                var last = document.GetLineByNumber(Math.Min(index, _states.Count + ChunkLines - 1));
                var start = first.Offset;
                var text = document.GetText(start, last.EndOffset - start);
                var state = _states[_states.Count - 1];
                for (var line = first; line != null; line = line.NextLine)
                {
                    state = SqlClassifier.ScanLine(text, line.Offset - start, line.Length, state);
                    _states.Add(state);
                    if (ReferenceEquals(line, last)) break;
                }
            }
            return _states[index];
        }

        /// <summary>Keeps what is known up to the start of line <paramref name="index"/> (from 0).</summary>
        private void Forget(int index)
        {
            var keep = Math.Max(1, index + 1);
            if (_states.Count > keep) _states.RemoveRange(keep, _states.Count - keep);
        }

        private void OnChanging(object sender, DocumentChangeEventArgs e)
        {
            if (!_enabled) return;
            try
            {
                // The state in which the text after the edit starts now: compared with the same afterwards.
                _stateAfterEdit = StateAt(_document.GetLineByOffset(e.Offset + e.RemovalLength).LineNumber);
            }
            catch (Exception ex)
            {
                Forget(0);
                Failed(ex);
            }
        }

        private void OnChanged(object sender, DocumentChangeEventArgs e)
        {
            if (!_enabled) return;
            try
            {
                var first = _document.GetLineByOffset(e.Offset).LineNumber - 1;
                var after = _document.GetLineByOffset(e.Offset + e.InsertionLength).LineNumber;
                Forget(first);
                // The edited lines are drawn again by the view itself. The ones below need it only when they now
                // start somewhere else: inside a comment that was just opened, or out of one that was just closed.
                if (after - first > MaxLinesScannedOnEdit || StateAt(after) != _stateAfterEdit) _editor.TextArea.TextView.Redraw();
            }
            catch (Exception ex)
            {
                // What is known about the lines may no longer fit the text: start over. (Once per edit, not per line drawn.)
                Forget(0);
                Failed(ex);
            }
        }

        // ------------------------------------------------------------------ colouring a line

        protected override void ColorizeLine(DocumentLine line)
        {
            if (!_enabled || line.Length == 0) return;
            try
            {
                var document = CurrentContext.Document;
                if (!ReferenceEquals(document, _document)) Attach(document);
                var state = StateAt(line.LineNumber - 1);
                var start = line.Offset;
                foreach (var span in Classify(document.GetText(start, line.Length), state))
                {
                    if (_brushes[(int)span.Class] == null) continue;
                    ChangeLinePart(start + span.Start, start + span.End, _paint[(int)span.Class]);
                }
            }
            catch (Exception ex)
            {
                Failed(ex);
            }
        }

        private List<ClassifiedSpan> Classify(string text, int state)
        {
            _spans.Clear();
            SqlClassifier.ClassifyLine(text, state, _spans);
            return _spans;
        }

        /// <summary>What a line is made of, as the editor colours it (for tests). The line number is from 1.</summary>
        internal IReadOnlyList<ClassifiedSpan> SpansOf(int lineNumber)
        {
            var line = _document.GetLineByNumber(lineNumber);
            return Classify(_document.GetText(line.Offset, line.Length), StateAt(lineNumber - 1)).ToArray();
        }

        /// <summary>
        /// Colours are not worth an editor that cannot be typed in: an error costs a line its colours and nothing
        /// else (a line that fails each time it is drawn does no other work). The first is logged in full, and the
        /// count as it grows, so that a real fault shows without filling the log.
        /// </summary>
        private void Failed(Exception ex)
        {
            var n = ++_failures;
            if (n == 1) Log.Error("Colouring failed", ex);
            else if (n == 10 || n == 100 || n == 1000 || n % 10000 == 0) Log.Error("Colouring has failed " + n + " times", ex);
        }
    }
}
