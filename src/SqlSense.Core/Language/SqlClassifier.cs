using System;
using System.Collections.Generic;
using SqlSense.Core.Lexing;

namespace SqlSense.Core.Language
{
    /// <summary>What a piece of T-SQL is, for colouring.</summary>
    public enum SqlClass : byte
    {
        /// <summary>A name of the user's (table, column, alias): the default text colour.</summary>
        Identifier,
        Keyword,
        /// <summary>A keyword SSMS paints as an operator: AND, OR, NOT, IN, LIKE, JOIN, NULL, CROSS APPLY …</summary>
        OperatorKeyword,
        /// <summary>A built-in function (and @@ROWCOUNT and its kind).</summary>
        Function,
        /// <summary>sys.*, INFORMATION_SCHEMA.*, sp_* and xp_* procedures.</summary>
        SystemObject,
        DataType,
        Variable,
        String,
        Number,
        Comment,
        Operator,
        Punctuation,
        /// <summary>[name] or "name".</summary>
        QuotedIdentifier,
        /// <summary>#temp and ##global.</summary>
        TempTable,
    }

    public readonly struct ClassifiedSpan
    {
        public ClassifiedSpan(int start, int length, SqlClass @class)
        {
            Start = start;
            Length = length;
            Class = @class;
        }

        public int Start { get; }
        public int Length { get; }
        public SqlClass Class { get; }
        public int End => Start + Length;

        public override string ToString() => $"{Class}@{Start}+{Length}";
    }

    /// <summary>
    /// Classifies T-SQL one line at a time, for an editor that colours only the lines it shows. What a line needs from
    /// the text above it is one number, the <em>state</em>: <see cref="Code"/>, <see cref="InString"/> (inside a
    /// '…' that began on an earlier line) or the depth of the block comments still open. <see cref="ScanLine"/> carries
    /// the state over a line without allocating, so an editor can keep it for every line of a large script and redo it
    /// only from an edited line onward; <see cref="ClassifyLine"/> does the full work for a line on screen.
    /// <para>
    /// The scanner is hand-written instead of the ScriptDom lexer (<see cref="SqlLexer"/>) because that one cannot
    /// start in the middle of a comment or a string and costs far more per call; which words are reserved is still
    /// what the lexer says (<see cref="SqlVocabulary.IsReservedWord"/>), so the two cannot drift apart.
    /// </para>
    /// <para>
    /// Words the lexer calls identifiers (OUTPUT, TRY, APPLY, ROWS …) are keywords only where the tokens next to them
    /// on the same line say so: a column called "output" stays a name.
    /// </para>
    /// </summary>
    public static class SqlClassifier
    {
        /// <summary>The state at the start of a script, and after any line that ends outside a comment or a string.</summary>
        public const int Code = 0;

        /// <summary>The line starts inside a string literal. (A positive state is the depth of open block comments.)</summary>
        public const int InString = -1;

        // ------------------------------------------------------------------ scanning

        private enum Tok : byte { Word, Variable, String, Number, Comment, Quoted, Operator, Punctuation, Pseudo, Other }

        private struct Token
        {
            public int Start, Length;
            public Tok Kind;
            public int End => Start + Length;
        }

        /// <summary>The state after the line <paramref name="text"/>[start, start + length), which begins in <paramref name="state"/>.</summary>
        public static int ScanLine(string text, int start, int length, int state)
        {
            if (text == null) return state;
            return Scan(text, start, start + length, state, null);
        }

        /// <summary>
        /// Adds the spans of one line (offsets within <paramref name="line"/>, in order, never overlapping; white space
        /// and characters that mean nothing are left out) to <paramref name="spans"/> and returns the state after it.
        /// </summary>
        public static int ClassifyLine(string line, int state, List<ClassifiedSpan> spans)
        {
            if (spans == null) throw new ArgumentNullException(nameof(spans));
            if (string.IsNullOrEmpty(line)) return state;
            var tokens = t_tokens ?? (t_tokens = new List<Token>(64));
            tokens.Clear();
            var end = Scan(line, 0, line.Length, state, tokens);
            Classify(line, tokens, spans);
            tokens.Clear();
            return end;
        }

        /// <summary>The spans of a whole line that starts in code: for tests and one-off callers.</summary>
        public static List<ClassifiedSpan> Classify(string line)
        {
            var spans = new List<ClassifiedSpan>();
            ClassifyLine(line, Code, spans);
            return spans;
        }

        [ThreadStatic] private static List<Token> t_tokens;

        private static int Scan(string s, int i, int end, int state, List<Token> tokens)
        {
            if (state > 0)
            {
                var from = i;
                i = SkipComment(s, i, end, ref state);
                Add(tokens, from, i, Tok.Comment);
            }
            else if (state == InString)
            {
                var from = i;
                i = SkipQuoted(s, i, end, '\'', out var closed);
                Add(tokens, from, i, Tok.String);
                state = closed ? Code : InString;
            }

            while (i < end)
            {
                var c = s[i];
                var next = i + 1 < end ? s[i + 1] : '\0';
                var from = i;
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    i++;
                }
                else if (c == '-' && next == '-')
                {
                    // To the end of the line, which is the end of what was given unless the caller passed several lines.
                    i += 2;
                    while (i < end && s[i] != '\n' && s[i] != '\r') i++;
                    Add(tokens, from, i, Tok.Comment);
                }
                else if (c == '/' && next == '*')
                {
                    state = 1;
                    i = SkipComment(s, i + 2, end, ref state);
                    Add(tokens, from, i, Tok.Comment);
                }
                else if (c == '\'' || ((c == 'N' || c == 'n') && next == '\''))
                {
                    i = SkipQuoted(s, c == '\'' ? i + 1 : i + 2, end, '\'', out var closed);
                    Add(tokens, from, i, Tok.String);
                    if (!closed) state = InString;
                }
                else if (c == '[' || c == '"')
                {
                    // A delimited name never runs past its line here: while it is being typed, the "[" would otherwise
                    // turn the rest of the script into one name.
                    i = SkipQuoted(s, i + 1, end, c == '[' ? ']' : '"', out _);
                    Add(tokens, from, i, Tok.Quoted);
                }
                else if (c == '@')
                {
                    i++;
                    while (i < end && IsWordPart(s[i])) i++;
                    Add(tokens, from, i, Tok.Variable);
                }
                else if (IsWordStart(c))
                {
                    i++;
                    while (i < end && IsWordPart(s[i])) i++;
                    Add(tokens, from, i, Tok.Word);
                }
                else if (IsDigit(c) || (c == '.' && IsDigit(next)))
                {
                    i = SkipNumber(s, i, end);
                    Add(tokens, from, i, Tok.Number);
                }
                else if (c == '$')
                {
                    if (IsDigit(next) || (next == '.' && i + 2 < end && IsDigit(s[i + 2])))
                    {
                        i = SkipNumber(s, i + 1, end);
                        Add(tokens, from, i, Tok.Number);
                    }
                    else
                    {
                        // $action, $identity, $partition …
                        i++;
                        while (i < end && IsWordPart(s[i])) i++;
                        Add(tokens, from, i, i - from > 1 ? Tok.Pseudo : Tok.Other);
                    }
                }
                else
                {
                    i++;
                    Add(tokens, from, i, IsOperator(c) ? Tok.Operator : IsPunctuation(c) ? Tok.Punctuation : Tok.Other);
                }
            }
            return state;
        }

        private static void Add(List<Token> tokens, int start, int end, Tok kind)
        {
            if (tokens != null && end > start) tokens.Add(new Token { Start = start, Length = end - start, Kind = kind });
        }

        /// <summary>From inside a block comment of the given depth (comments nest in T-SQL) to after its end, or to the end of the text.</summary>
        private static int SkipComment(string s, int i, int end, ref int depth)
        {
            while (i < end)
            {
                var c = s[i];
                if (c == '*' && i + 1 < end && s[i + 1] == '/')
                {
                    i += 2;
                    if (--depth == 0) return i;
                }
                else if (c == '/' && i + 1 < end && s[i + 1] == '*')
                {
                    i += 2;
                    depth++;
                }
                else
                {
                    i++;
                }
            }
            return i;
        }

        /// <summary>From after the opening delimiter to after the closing one; a doubled delimiter is part of the content.</summary>
        private static int SkipQuoted(string s, int i, int end, char close, out bool closed)
        {
            while (i < end)
            {
                if (s[i] == close)
                {
                    if (i + 1 < end && s[i + 1] == close)
                    {
                        i += 2;
                        continue;
                    }
                    closed = true;
                    return i + 1;
                }
                i++;
            }
            closed = false;
            return i;
        }

        private static int SkipNumber(string s, int i, int end)
        {
            if (s[i] == '0' && i + 1 < end && (s[i + 1] == 'x' || s[i + 1] == 'X'))
            {
                i += 2;
                while (i < end && IsHex(s[i])) i++;
                return i;
            }
            while (i < end && IsDigit(s[i])) i++;
            if (i < end && s[i] == '.')
            {
                i++;
                while (i < end && IsDigit(s[i])) i++;
            }
            if (i < end && (s[i] == 'e' || s[i] == 'E'))
            {
                var k = i + 1;
                if (k < end && (s[k] == '+' || s[k] == '-')) k++;
                if (k < end && IsDigit(s[k]))
                {
                    while (k < end && IsDigit(s[k])) k++;
                    i = k;
                }
                else if (k == i + 1 && (k >= end || !IsWordPart(s[k])))
                {
                    // "1e" is a float to SQL Server.
                    i = k;
                }
            }
            return i;
        }

        private static bool IsDigit(char c) => c >= '0' && c <= '9';
        private static bool IsHex(char c) => IsDigit(c) || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        private static bool IsWordStart(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '_' || c == '#' || (c > 127 && char.IsLetter(c));
        private static bool IsWordPart(char c) => IsWordStart(c) || IsDigit(c) || c == '@' || c == '$' || (c > 127 && char.IsLetterOrDigit(c));

        private static bool IsOperator(char c)
        {
            switch (c)
            {
                case '+': case '-': case '*': case '/': case '%': case '=': case '<': case '>':
                case '!': case '&': case '|': case '^': case '~':
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsPunctuation(char c)
        {
            switch (c)
            {
                case '.': case ',': case '(': case ')': case ';': case ':': case '{': case '}':
                    return true;
                default:
                    return false;
            }
        }

        // ------------------------------------------------------------------ classifying

        private static void Classify(string line, List<Token> tokens, List<ClassifiedSpan> spans)
        {
            // Comments say nothing about what is next to what: the neighbours of a word are found without them.
            var context = tokens.Exists(t => t.Kind == Tok.Word) ? new LineContext(line, tokens) : null;
            for (var k = 0; k < tokens.Count; k++)
            {
                var t = tokens[k];
                SqlClass cls;
                switch (t.Kind)
                {
                    case Tok.Comment: cls = SqlClass.Comment; break;
                    case Tok.String: cls = SqlClass.String; break;
                    case Tok.Number: cls = SqlClass.Number; break;
                    case Tok.Quoted: cls = SqlClass.QuotedIdentifier; break;
                    case Tok.Pseudo: cls = SqlClass.Keyword; break;
                    case Tok.Variable:
                        cls = t.Length > 2 && line[t.Start + 1] == '@' ? SqlClass.Function : SqlClass.Variable;
                        break;
                    case Tok.Operator:
                    case Tok.Punctuation:
                        cls = t.Kind == Tok.Operator ? SqlClass.Operator : SqlClass.Punctuation;
                        // A run ("<=", "((", "),") is one span.
                        if (spans.Count > 0)
                        {
                            var last = spans[spans.Count - 1];
                            if (last.Class == cls && last.End == t.Start)
                            {
                                spans[spans.Count - 1] = new ClassifiedSpan(last.Start, last.Length + t.Length, cls);
                                continue;
                            }
                        }
                        break;
                    case Tok.Word:
                        cls = ClassifyWord(context, k);
                        break;
                    default:
                        continue;
                }
                spans.Add(new ClassifiedSpan(t.Start, t.Length, cls));
            }
        }

        /// <summary>
        /// How far a word looks along its line for what decides it (a closing parenthesis, ROWS after OFFSET …): far
        /// enough for any statement a person writes, and a bound on the work for a line of a hundred thousand tokens.
        /// </summary>
        private const int MaxLook = 256;

        /// <summary>A line's tokens, with the questions a word asks about its neighbours.</summary>
        private sealed class LineContext
        {
            private readonly string _line;
            private readonly List<Token> _tokens;
            private bool _facts;
            private int _firstSelect = int.MaxValue, _firstPaging = int.MaxValue, _firstDeclare = int.MaxValue, _lastRowSource = -1;

            public LineContext(string line, List<Token> tokens)
            {
                _line = line;
                _tokens = tokens;
            }

            /// <summary>Where the words are that others on the line depend on: one pass, the first time one is asked for.</summary>
            private void Facts()
            {
                if (_facts) return;
                _facts = true;
                for (var k = 0; k < _tokens.Count; k++)
                {
                    if (_tokens[k].Kind != Tok.Word) continue;
                    if (_firstSelect == int.MaxValue && IsWord(k, "SELECT")) _firstSelect = k;
                    else if (_firstPaging == int.MaxValue && IsAnyWord(k, "OFFSET", "FETCH"))
                    {
                        // A column can be called offset: "SELECT offset, COUNT(*) rows FROM t".
                        if (IsWord(k, "FETCH") || IsOffsetClause(this, k, Step(k, -1))) _firstPaging = k;
                    }
                    else if (_firstDeclare == int.MaxValue && IsAnyWord(k, "DECLARE", "PROCEDURE", "PROC", "FUNCTION")) _firstDeclare = k;
                    else if (IsAnyWord(k, "inserted", "deleted") && IsChar(Step(k, 1), '.')) _lastRowSource = k;
                }
            }

            /// <summary>SELECT comes before token k on the line.</summary>
            public bool SelectBefore(int k) { Facts(); return _firstSelect < k; }

            /// <summary>OFFSET (the clause, not a column of that name) or FETCH comes before token k.</summary>
            public bool PagingBefore(int k) { Facts(); return _firstPaging < k; }

            /// <summary>DECLARE, or the header of a procedure or function, comes before token k.</summary>
            public bool DeclareBefore(int k) { Facts(); return _firstDeclare < k; }

            /// <summary>"inserted." or "deleted." comes after token k.</summary>
            public bool RowSourceAfter(int k) { Facts(); return _lastRowSource > k; }

            public int Count => _tokens.Count;

            public int Start(int k) => _tokens[k].Start;

            public string Text(int k) => _line.Substring(_tokens[k].Start, _tokens[k].Length);

            /// <summary>The index of the token <paramref name="steps"/> before (negative) or after k, comments not counted; -1 when there is none.</summary>
            public int Step(int k, int steps)
            {
                var dir = steps < 0 ? -1 : 1;
                for (var n = Math.Abs(steps); n > 0; n--)
                {
                    do k += dir; while (k >= 0 && k < _tokens.Count && _tokens[k].Kind == Tok.Comment);
                    if (k < 0 || k >= _tokens.Count) return -1;
                }
                return k;
            }

            public Tok Kind(int k) => k < 0 ? Tok.Other : _tokens[k].Kind;

            public bool IsChar(int k, char c) => k >= 0 && _tokens[k].Length == 1 && _line[_tokens[k].Start] == c;

            public bool IsWord(int k, string word)
            {
                if (k < 0) return false;
                var t = _tokens[k];
                return t.Kind == Tok.Word && t.Length == word.Length
                    && string.Compare(_line, t.Start, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0;
            }

            public bool IsAnyWord(int k, params string[] words)
            {
                foreach (var w in words) if (IsWord(k, w)) return true;
                return false;
            }

            /// <summary>A name of the user's: a delimited one, or a word that is not reserved.</summary>
            public bool IsName(int k)
            {
                if (k < 0) return false;
                if (_tokens[k].Kind == Tok.Quoted) return true;
                return _tokens[k].Kind == Tok.Word && !IsReserved(Text(k));
            }
        }

        private static SqlClass ClassifyWord(LineContext c, int k)
        {
            var word = c.Text(k);
            var prev = c.Step(k, -1);
            var next = c.Step(k, 1);
            var afterDot = c.IsChar(prev, '.');
            var beforeDot = c.IsChar(next, '.');
            var beforeParen = c.IsChar(next, '(');

            if (word[0] == '#') return SqlClass.TempTable;

            // sys.objects, INFORMATION_SCHEMA.COLUMNS, master.sys.databases, sys.dm_exec_requests …
            if (beforeDot && IsSystemSchema(word)) return SqlClass.SystemObject;
            if (afterDot)
            {
                var owner = c.Step(k, -2);
                if (owner >= 0 && c.Kind(owner) == Tok.Word && IsSystemSchema(c.Text(owner))) return SqlClass.SystemObject;
            }
            if (!beforeDot && IsSystemProcedureName(word) && IsProcedurePosition(c, k)) return SqlClass.SystemObject;

            // After a dot it is a part of a name, whatever the word: t.date, x.[key].value, dbo.output.
            if (afterDot || beforeDot) return SqlClass.Identifier;

            if (beforeParen && SqlVocabulary.FunctionNames.Contains(word) && IsCall(c, word, prev, next)) return SqlClass.Function;
            if (ParenlessFunctions.Contains(word)) return SqlClass.Function;

            if (IsReserved(word))
            {
                if (SqlVocabulary.IsDataType(word)) return IsTypeKeywordPosition(c, k) ? SqlClass.DataType : SqlClass.Keyword;
                return OperatorKeywords.Contains(word) ? SqlClass.OperatorKeyword : SqlClass.Keyword;
            }

            // A column can be called RowVersion, date or bit: a type is one only where a type is expected.
            // ("time" and "xml" are also words of a clause, AT TIME ZONE and FOR XML: decided below.)
            if (SqlVocabulary.IsDataType(word) && IsTypePosition(c, k)) return SqlClass.DataType;

            // CHAR(13) and NCHAR(160): the two functions that are also types (and so not in FunctionNames).
            if (beforeParen && IsCharFunction(word) && IsCall(c, word, prev, next) && !MayBeCharType(c, prev, next)) return SqlClass.Function;

            if (AlwaysKeywords.Contains(word)) return SqlClass.Keyword;
            return IsSoftKeyword(c, k, word, prev, next, out var cls) ? cls : SqlClass.Identifier;
        }

        private static bool IsCharFunction(string word) =>
            string.Equals(word, "char", StringComparison.OrdinalIgnoreCase) || string.Equals(word, "nchar", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Where char( may be the type though the line cannot show it: at the start of a line ("char(8), d, 112)"
        /// after a line that ends in "CONVERT("), or after an AS that starts one ("AS char(10))" of a CAST begun
        /// above), with a length and nothing of an expression after it. Left plain there; "CHAR(13) + CHAR(10)",
        /// "CHAR(@code)" and "AS CHAR(65) + 'x'" are calls.
        /// </summary>
        private static bool MayBeCharType(LineContext c, int prev, int open)
        {
            if (prev >= 0 && !(c.IsWord(prev, "AS") && c.Step(prev, -1) < 0)) return false;
            var length = c.Step(open, 1);
            if (length < 0) return true; // "AS char(" while it is typed, or a length wrapped to the next line
            if (c.Kind(length) != Tok.Number && !c.IsWord(length, "max")) return false;
            var close = c.Step(length, 1);
            if (close < 0) return true;
            if (!c.IsChar(close, ')')) return false;
            var after = c.Step(close, 1);
            return after < 0 || c.IsChar(after, ',') || c.IsChar(after, ')') || c.IsAnyWord(after, "NOT", "NULL", "COLLATE");
        }

        private static bool IsSystemSchema(string word) =>
            string.Equals(word, "sys", StringComparison.OrdinalIgnoreCase) || string.Equals(word, "INFORMATION_SCHEMA", StringComparison.OrdinalIgnoreCase);

        private static bool IsSystemProcedureName(string word) =>
            word.Length > 3 && word[2] == '_' && (word[1] == 'p' || word[1] == 'P')
            && (word[0] == 's' || word[0] == 'S' || word[0] == 'x' || word[0] == 'X');

        /// <summary>
        /// Where a procedure is called: after EXEC (with "@rc =" and a database or schema before the name, if any), or
        /// as the first word of a line or a statement with arguments, or with nothing, after it. A column can be
        /// called sp_id or xp_total; there it is a name.
        /// </summary>
        private static bool IsProcedurePosition(LineContext c, int k)
        {
            // Back over "master.dbo." and "master..".
            var first = k;
            for (var parts = 0; parts < 4; parts++)
            {
                var dot = c.Step(first, -1);
                if (!c.IsChar(dot, '.')) break;
                first = dot;
                var owner = c.Step(first, -1);
                if (c.Kind(owner) == Tok.Word || c.Kind(owner) == Tok.Quoted) first = owner;
            }
            var before = c.Step(first, -1);
            if (c.IsAnyWord(before, "EXEC", "EXECUTE")) return true;
            if (c.IsChar(before, '=') && c.Kind(c.Step(first, -2)) == Tok.Variable && c.IsAnyWord(c.Step(first, -3), "EXEC", "EXECUTE")) return true;
            if (before >= 0 && !c.IsChar(before, ';')) return false;

            var next = c.Step(k, 1);
            if (c.Kind(next) == Tok.String || c.Kind(next) == Tok.Variable || c.Kind(next) == Tok.Number || c.IsChar(next, ';')) return true;
            // "sp_who2" and "sp_helptext dbo.p" as a line of their own; an indented one may be the last column of a list.
            return before < 0 && c.Start(first) == 0 && (next < 0 || c.IsName(next));
        }

        /// <summary>
        /// Whether NAME( is the function and not a table that happens to be called LOG or RANK:
        /// "INSERT INTO log (a, b)", "CREATE INDEX ix ON log (a)", "FROM log (NOLOCK)".
        /// </summary>
        private static bool IsCall(LineContext c, string word, int prev, int open)
        {
            // OPENROWSET, OPENJSON, STRING_SPLIT … are nobody's table, wherever they stand.
            if (TableFunctionNames.Contains(word)) return true;
            if (c.IsAnyWord(prev, "INTO", "TABLE", "INSERT", "UPDATE", "REFERENCES", "VIEW", "PROCEDURE", "PROC", "FUNCTION", "EXEC", "EXECUTE")) return false;
            if (c.IsAnyWord(prev, "FROM", "JOIN", "APPLY")) return !HoldsOnlyTableHints(c, open);
            if (c.IsWord(prev, "ON"))
            {
                // "ON ISNULL(a.x, 0) = b.x" compares; "ON log (a)" ends there or goes on with INCLUDE, WHERE, WITH.
                var close = Closing(c, open);
                var after = close < 0 ? -1 : c.Step(close, 1);
                if (after >= 0) return c.Kind(after) == Tok.Operator || c.IsAnyWord(after, "IN", "LIKE", "BETWEEN", "IS", "NOT", "COLLATE");
                // The line ends in the arguments or right after them: the comparison is on the next line, or this
                // is the key list of an index. COALESCE, LEFT, NULLIF are reserved: nobody's table without brackets.
                // Any other is a call when what it holds is more than a list of column names ("a.x, 0"), and the
                // line is not the definition of an index or of statistics.
                if (IsReserved(word)) return true;
                return HoldsExpression(c, open, close) && !DefinesIndex(c, prev);
            }
            return true;
        }

        /// <summary>Between the parenthesis at <paramref name="open"/> and its end (or the line's): a dot, a value, an operator or another parenthesis.</summary>
        private static bool HoldsExpression(LineContext c, int open, int close)
        {
            var end = Math.Min(close < 0 ? c.Count : close, open + MaxLook);
            for (var k = open + 1; k < end; k++)
            {
                switch (c.Kind(k))
                {
                    case Tok.Number: case Tok.String:
                        // "ON log (a LANGUAGE 1033, b LANGUAGE 'English')" of a full-text index: a column and its language.
                        if (c.IsWord(c.Step(k, -1), "LANGUAGE")) break;
                        return true;
                    case Tok.Variable: case Tok.Operator:
                        return true;
                    case Tok.Punctuation:
                        if (c.IsChar(k, '.') || c.IsChar(k, '(')) return true;
                        break;
                }
            }
            return false;
        }

        /// <summary>"CREATE UNIQUE NONCLUSTERED INDEX ix" or "CREATE STATISTICS s" comes before the ON at <paramref name="on"/>.</summary>
        private static bool DefinesIndex(LineContext c, int on)
        {
            var p = c.Step(on, -1);
            for (var looked = 0; p >= 0 && looked < MaxLook; p = c.Step(p, -1), looked++)
            {
                if (!c.IsAnyWord(p, "INDEX", "STATISTICS")) continue;
                var q = c.Step(p, -1);
                for (var words = 0; q >= 0 && words < 4 && c.Kind(q) == Tok.Word; q = c.Step(q, -1), words++)
                    if (c.IsWord(q, "CREATE")) return true;
            }
            return false;
        }

        /// <summary>The parenthesis that closes the one at <paramref name="open"/>; -1 when the line (or the look-ahead) ends first.</summary>
        private static int Closing(LineContext c, int open)
        {
            var depth = 0;
            var end = Math.Min(c.Count, open + MaxLook);
            for (var k = open; k >= 0 && k < end; k++)
            {
                if (c.IsChar(k, '(')) depth++;
                else if (c.IsChar(k, ')') && --depth == 0) return k;
            }
            return -1;
        }

        private static bool HoldsOnlyTableHints(LineContext c, int open)
        {
            var first = c.Step(open, 1);
            if (c.Kind(first) != Tok.Word || !TableHints.Contains(c.Text(first))) return false;
            var depth = 1;
            var end = Math.Min(c.Count, open + MaxLook);
            for (var k = first; k < end; k++)
            {
                if (c.IsChar(k, '(')) depth++;
                else if (c.IsChar(k, ')'))
                {
                    if (--depth == 0) return true;
                }
                else if (depth == 1)
                {
                    // INDEX(ix), INDEX = ix: what follows "=" or sits in an inner parenthesis is the hint's own.
                    var kind = c.Kind(k);
                    if (kind == Tok.Variable || kind == Tok.String) return false;
                    if (kind == Tok.Word && !TableHints.Contains(c.Text(k)) && !c.IsChar(c.Step(k, -1), '=')) return false;
                }
            }
            return true;
        }

        /// <summary>"table" and "cursor" are reserved and also types: DECLARE @t TABLE, @c CURSOR.</summary>
        private static bool IsTypeKeywordPosition(LineContext c, int k)
        {
            var prev = c.Step(k, -1);
            if (c.Kind(prev) == Tok.Variable) return true;
            return c.IsWord(prev, "AS") && c.Kind(c.Step(k, -2)) == Tok.Variable;
        }

        /// <summary>
        /// Where the name of a type is the type and not a column or an alias called date, money or RowVersion: after a
        /// variable or a column being declared, after RETURNS, in CAST(x AS …) and CONVERT(…, x).
        /// </summary>
        private static bool IsTypePosition(LineContext c, int k)
        {
            var prev = c.Step(k, -1);
            if (prev < 0) return false;
            // "DECLARE @d date", "@d date" in a parameter list; not "SELECT @amount money" (a value and its alias).
            if (c.Kind(prev) == Tok.Variable) return c.DeclareBefore(k) || !c.SelectBefore(k);
            if (c.IsWord(prev, "RETURNS")) return true;
            if (c.IsWord(prev, "AS"))
            {
                // "CAST(x AS date)", "TRY_CAST(@id AS bigint)".
                var open = EnclosingParen(c, k);
                if (open >= 0 && c.IsAnyWord(c.Step(open, -1), "CAST", "TRY_CAST", "PARSE", "TRY_PARSE")) return true;
                var before = c.Step(k, -2);
                if (c.Kind(before) == Tok.Variable)
                {
                    // In any other call, or in a subquery, it is a value and its alias: "(SELECT @today AS date)".
                    if (open >= 0 && (c.IsWord(c.Step(open, 1), "SELECT") || IsBuiltInCall(c, open))) return false;
                    // "DECLARE @d AS date", and "@d AS date," on a line of a parameter list with the ones after it
                    // on that line ("@a AS int, @b AS date"); not "SELECT @today AS date".
                    if (c.DeclareBefore(k)) return true;
                    var first = c.Step(before, -1);
                    return first < 0 || (c.IsChar(first, ',') && StartsWithParameter(c));
                }
                // "CREATE SEQUENCE dbo.Seq AS bigint".
                if (c.IsName(before))
                {
                    var kind = c.Step(FirstPart(c, before), -1);
                    return c.IsWord(kind, "SEQUENCE") && c.IsAnyWord(c.Step(kind, -1), "CREATE", "ALTER");
                }
                return false;
            }
            // "CONVERT(date, x)", and "IDENTITY(int, 1, 1)" in SELECT … INTO.
            if (c.IsChar(prev, '('))
            {
                var before = c.Step(k, -2);
                if (c.IsAnyWord(before, "CONVERT", "TRY_CONVERT", "IDENTITY")) return true;
                // "CREATE PARTITION FUNCTION pf (char(3))": the type of the values it divides.
                if (before < 0 || (c.Kind(before) != Tok.Quoted && c.Kind(before) != Tok.Word)) return false;
                var function = c.Step(FirstPart(c, before), -1);
                return c.IsWord(function, "FUNCTION") && c.IsWord(c.Step(function, -1), "PARTITION");
            }
            if (c.IsWord(prev, "FROM")) return c.IsWord(c.Step(-1, 1), "CREATE") && c.IsWord(c.Step(-1, 2), "TYPE");
            if (c.IsName(prev))
            {
                // "created date NOT NULL," in a column list; not "SELECT t.created date" (a column and its alias).
                var before = c.Step(k, -2);
                if (c.IsChar(before, '.')) return false;
                var next = c.Step(k, 1);
                var declared = next < 0 || c.IsChar(next, ',') || c.IsChar(next, ')') || c.IsChar(next, '(') || c.IsChar(next, ';') || c.Kind(next) == Tok.String
                    || c.IsAnyWord(next, "NOT", "NULL", "IDENTITY", "PRIMARY", "DEFAULT", "CONSTRAINT", "COLLATE", "REFERENCES", "UNIQUE", "CHECK", "SPARSE",
                        "ROWGUIDCOL", "GENERATED", "MASKED", "PERSISTED", "FILESTREAM", "OUTPUT", "OUT", "READONLY",
                        "FOREIGN", "INDEX", "ENCRYPTED", "HIDDEN");
                if (!declared) return false;
                // After SELECT on the same line "total money, created date" are aliases, unless the list is one of
                // columns being declared: OPENJSON(…) WITH (id int …), @t TABLE (…), WITH RESULT SETS ((…)),
                // "IF NOT EXISTS (SELECT …) CREATE TABLE t (id int …)" and "… ALTER TABLE t ADD Flag bit".
                return !c.SelectBefore(k) || InColumnDefinitions(c, k);
            }
            return false;
        }

        /// <summary>The line starts "@name type" or "@name AS type": a line of a parameter list.</summary>
        private static bool StartsWithParameter(LineContext c)
        {
            var first = c.Step(-1, 1);
            if (c.Kind(first) != Tok.Variable) return false;
            var type = c.Step(first, 1);
            if (c.IsWord(type, "AS")) type = c.Step(type, 1);
            return c.Kind(type) == Tok.Word && SqlVocabulary.IsDataType(c.Text(type));
        }

        /// <summary>
        /// The parenthesis at <paramref name="open"/> holds the arguments of a built-in function; not the parameters
        /// of a routine named like one: "CREATE FUNCTION dbo.Trim (@s AS varchar(100))", "CREATE PROC Format (@s AS int)".
        /// </summary>
        private static bool IsBuiltInCall(LineContext c, int open)
        {
            var name = c.Step(open, -1);
            if (!IsFunctionName(c, name)) return false;
            var before = c.Step(name, -1);
            return !c.IsChar(before, '.') && !c.IsAnyWord(before, "PROC", "PROCEDURE", "FUNCTION");
        }

        /// <summary>A word that is a built-in function's name.</summary>
        private static bool IsFunctionName(LineContext c, int k) =>
            c.Kind(k) == Tok.Word && (SqlVocabulary.FunctionNames.Contains(c.Text(k)) || IsCharFunction(c.Text(k)));

        /// <summary>The first part of the name that ends at token k: "db" of db.dbo.t, k itself for a name of one part.</summary>
        private static int FirstPart(LineContext c, int k)
        {
            for (var parts = 0; parts < 3; parts++)
            {
                var dot = c.Step(k, -1);
                if (!c.IsChar(dot, '.')) break;
                var owner = c.Step(dot, -1);
                // "db..t": the schema is left out.
                if (c.IsChar(owner, '.')) { dot = owner; owner = c.Step(dot, -1); }
                if (c.Kind(owner) != Tok.Word && c.Kind(owner) != Tok.Quoted) break;
                k = owner;
            }
            return k;
        }

        /// <summary>
        /// Token k is in a list of columns being declared: in a parenthesis opened after WITH, TABLE or SETS (or the
        /// second one of "(("), or after "TABLE name"; or, outside any, after ADD or ALTER COLUMN.
        /// </summary>
        private static bool InColumnDefinitions(LineContext c, int k)
        {
            var depth = 0;
            var p = c.Step(k, -1);
            for (var looked = 0; p >= 0 && looked < MaxLook; p = c.Step(p, -1), looked++)
            {
                if (c.IsChar(p, ')')) depth++;
                else if (c.IsChar(p, '('))
                {
                    if (depth > 0) { depth--; continue; }
                    var before = c.Step(p, -1);
                    if (c.IsChar(before, '(')) before = c.Step(before, -1);
                    if (c.IsAnyWord(before, "WITH", "TABLE", "SETS")) return true;
                    // "CREATE TABLE dbo.t (": the name of the table stands between.
                    return (c.Kind(before) == Tok.Quoted || c.IsName(before)) && c.IsWord(c.Step(FirstPart(c, before), -1), "TABLE");
                }
                else if (depth == 0)
                {
                    // "ALTER TABLE t ADD a int NOT NULL, b date" and "ALTER COLUMN a date", after a SELECT that ended.
                    if (c.IsChar(p, ';') || c.IsWord(p, "SELECT")) return false;
                    if (c.IsWord(p, "ADD")) return true;
                    if (c.IsWord(p, "COLUMN")) return c.IsWord(c.Step(p, -1), "ALTER");
                }
            }
            return false;
        }

        /// <summary>The parenthesis token k is in, the innermost one; -1 when it is in none (or the look back ends first).</summary>
        private static int EnclosingParen(LineContext c, int k)
        {
            var depth = 0;
            var p = c.Step(k, -1);
            for (var looked = 0; p >= 0 && looked < MaxLook; p = c.Step(p, -1), looked++)
            {
                if (c.IsChar(p, ')')) depth++;
                else if (c.IsChar(p, '('))
                {
                    if (depth == 0) return p;
                    depth--;
                }
            }
            return -1;
        }

        private static bool InsideCall(LineContext c, int k, params string[] functions)
        {
            var open = EnclosingParen(c, k);
            return open >= 0 && c.IsAnyWord(c.Step(open, -1), functions);
        }

        /// <summary>
        /// Words the lexer calls identifiers that are keywords in one place only. The place is judged from the same
        /// line; when the line does not say, the word stays a name.
        /// </summary>
        private static bool IsSoftKeyword(LineContext c, int k, string word, int prev, int next, out SqlClass cls)
        {
            cls = SqlClass.Keyword;
            switch (word.ToUpperInvariant())
            {
                case "TRY":
                case "CATCH":
                    return c.IsAnyWord(prev, "BEGIN", "END");
                case "THROW":
                    // "THROW 50001, 'message', 1" after anything that can end a condition; "THROW;" where a statement starts.
                    if ((c.Kind(next) == Tok.Number || c.Kind(next) == Tok.Variable) && c.IsChar(c.Step(k, 2), ','))
                        return !c.IsChar(prev, ',') && !c.IsAnyWord(prev, "SELECT", "AS");
                    return (next < 0 || c.IsChar(next, ';')) && (prev < 0 || c.IsChar(prev, ';') || c.IsAnyWord(prev, "ELSE", "BEGIN", "CATCH", "TRY"));
                case "APPLY":
                    cls = SqlClass.OperatorKeyword;
                    return c.IsAnyWord(prev, "CROSS", "OUTER");
                case "PARTITION":
                    return c.IsWord(next, "BY") || c.IsAnyWord(prev, "CREATE", "ALTER", "DROP");
                case "ROWS":
                case "ROW":
                    // OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY, and a window's frame; "COUNT(*) rows" is an alias.
                    if (word.Length == 3 && c.IsWord(prev, "CURRENT")) return true;
                    if (IsFrameStart(c, k)) return true;
                    // TABLESAMPLE (1000 ROWS), TABLESAMPLE SYSTEM (50 ROWS), TABLESAMPLE (CAST(@n AS int) ROWS).
                    if (word.Length == 4 && (c.Kind(prev) == Tok.Number || c.Kind(prev) == Tok.Variable || c.IsChar(prev, ')'))
                        && c.IsChar(next, ')') && InsideTableSample(c, k)) return true;
                    return (c.Kind(prev) == Tok.Number || c.Kind(prev) == Tok.Variable || c.IsChar(prev, ')'))
                        && (c.PagingBefore(k) || c.IsAnyWord(next, "ONLY", "FETCH"));
                case "RANGE":
                    return IsFrameStart(c, k);
                case "UNBOUNDED":
                    return c.IsAnyWord(next, "PRECEDING", "FOLLOWING");
                case "PRECEDING":
                case "FOLLOWING":
                    return (c.IsWord(prev, "UNBOUNDED") || c.Kind(prev) == Tok.Number || c.Kind(prev) == Tok.Variable || c.IsChar(prev, ')'))
                        && (next < 0 || c.IsChar(next, ')') || c.IsWord(next, "AND"));
                case "ONLY":
                    return c.IsAnyWord(prev, "ROWS", "ROW");
                case "NEXT":
                case "FIRST":
                case "PRIOR":
                case "LAST":
                case "ABSOLUTE":
                case "RELATIVE":
                    return c.IsWord(prev, "FETCH");
                case "TIES":
                    return c.IsWord(prev, "WITH");
                case "MATCHED":
                    return (c.IsWord(prev, "WHEN") || (c.IsWord(prev, "NOT") && c.IsWord(c.Step(k, -2), "WHEN")))
                        && (next < 0 || c.IsAnyWord(next, "THEN", "AND", "BY"));
                case "TARGET":
                case "SOURCE":
                    return c.IsWord(prev, "BY") && c.IsWord(c.Step(k, -2), "MATCHED");
                case "OUTPUT":
                case "OUT":
                case "READONLY":
                    return IsOutputKeyword(c, k, word, prev, next);
                case "OFFSET":
                    return IsOffsetClause(c, k, prev);
                case "USING":
                    // MERGE t USING s ON …: a table or a subquery follows, and no comma or operator comes before.
                    return (c.IsName(next) || c.IsChar(next, '(') || c.Kind(next) == Tok.Variable)
                        && (prev < 0 || c.IsName(prev) || c.IsChar(prev, ')'));
                case "AFTER":
                    return c.IsAnyWord(next, "INSERT", "UPDATE", "DELETE");
                case "INSTEAD":
                    return c.IsWord(next, "OF");
                case "INCLUDE":
                    return c.IsChar(next, '(') && (prev < 0 || c.IsChar(prev, ')'));
                case "AT":
                    return c.IsWord(next, "TIME") && c.IsWord(c.Step(k, 2), "ZONE");
                case "TIME":
                    return (c.IsWord(prev, "AT") && c.IsWord(next, "ZONE")) || c.IsAnyWord(prev, "WAITFOR", "STATISTICS");
                case "ZONE":
                    return c.IsWord(prev, "TIME") && c.IsWord(c.Step(k, -2), "AT");
                case "DELAY":
                    return c.IsWord(prev, "WAITFOR");
                case "IO":
                case "PROFILE":
                    return c.IsWord(prev, "STATISTICS");
                case "WITHIN":
                    return c.IsWord(next, "GROUP");
                case "ISOLATION":
                    return c.IsWord(prev, "TRANSACTION") && c.IsWord(next, "LEVEL");
                case "LEVEL":
                    return c.IsWord(prev, "ISOLATION");
                case "COMMITTED":
                case "UNCOMMITTED":
                    return c.IsWord(prev, "READ") && c.IsWord(c.Step(k, -2), "LEVEL");
                case "REPEATABLE":
                    return c.IsWord(next, "READ") && c.IsWord(prev, "LEVEL");
                case "SNAPSHOT":
                    return c.IsWord(prev, "LEVEL") && c.IsWord(c.Step(k, -2), "ISOLATION");
                case "MAX":
                    return c.IsChar(prev, '(') && c.IsChar(next, ')') && c.IsAnyWord(c.Step(k, -2), "varchar", "nvarchar", "varbinary");
                case "XML":
                case "JSON":
                    return c.IsWord(prev, "FOR") || (word.Length == 3 && c.IsAnyWord(prev, "STATISTICS", "CREATE", "ALTER", "DROP"));
                case "PATH":
                case "AUTO":
                case "RAW":
                case "EXPLICIT":
                    return c.IsAnyWord(prev, "XML", "JSON") && c.IsWord(c.Step(k, -2), "FOR");
                case "RETURNS":
                    return (prev < 0 || c.IsChar(prev, ')'))
                        && (c.Kind(next) == Tok.Variable || c.IsWord(next, "TABLE") || (c.Kind(next) == Tok.Word && SqlVocabulary.IsDataType(c.Text(next))));
                case "GENERATED":
                    return c.IsWord(next, "ALWAYS");
                case "ALWAYS":
                    return c.IsWord(prev, "GENERATED");
                case "NO":
                    return c.IsWord(next, "ACTION");
                case "ACTION":
                    return c.IsWord(prev, "NO");
                case "CALLER":
                case "OWNER":
                case "SELF":
                    return c.IsWord(prev, "AS") && c.IsAnyWord(c.Step(k, -2), "EXEC", "EXECUTE");
                case "ENCRYPTION":
                    return c.IsWord(prev, "WITH");
                case "DISABLE":
                case "ENABLE":
                    return c.IsWord(next, "TRIGGER");
                case "LOCAL":
                case "GLOBAL":
                case "SCROLL":
                case "STATIC":
                case "KEYSET":
                case "DYNAMIC":
                case "OPTIMISTIC":
                    return c.IsWord(prev, "CURSOR") || (prev >= 0 && c.Kind(prev) == Tok.Word && CursorOptions.Contains(c.Text(prev))
                                                        && c.IsWord(FirstBefore(c, prev), "CURSOR"));
                default:
                    // CREATE SEQUENCE, DROP SYNONYM, ALTER SERVER ROLE …
                    if (!ObjectKinds.Contains(word)) return false;
                    if (c.IsAnyWord(prev, "CREATE", "ALTER", "DROP")) return true;
                    return prev >= 0 && c.Kind(prev) == Tok.Word && ObjectKinds.Contains(c.Text(prev)) && c.IsAnyWord(c.Step(k, -2), "CREATE", "ALTER", "DROP");
            }
        }

        private static bool InsideTableSample(LineContext c, int k)
        {
            var open = EnclosingParen(c, k);
            if (open < 0) return false;
            var before = c.Step(open, -1);
            if (c.IsWord(before, "SYSTEM")) before = c.Step(before, -1);
            return c.IsWord(before, "TABLESAMPLE");
        }

        /// <summary>The token before a run of cursor options.</summary>
        private static int FirstBefore(LineContext c, int k)
        {
            for (var looked = 0; k >= 0 && looked < 16 && c.Kind(k) == Tok.Word && CursorOptions.Contains(c.Text(k)); looked++) k = c.Step(k, -1);
            return k;
        }

        /// <summary>"ROWS BETWEEN 1 PRECEDING AND …", "ROWS UNBOUNDED PRECEDING", "RANGE CURRENT ROW"; not "WHERE rows BETWEEN @lo AND @hi".</summary>
        private static bool IsFrameStart(LineContext c, int k)
        {
            var at = c.Step(k, 1);
            if (c.IsWord(at, "BETWEEN"))
            {
                at = c.Step(at, 1);
                // The bounds are on the next line: a frame when this one is a window's ORDER BY.
                if (at < 0) return EndsWindowOrder(c, k);
            }
            if (c.IsWord(at, "UNBOUNDED")) return c.IsAnyWord(c.Step(at, 1), "PRECEDING", "FOLLOWING");
            if (c.IsWord(at, "CURRENT")) return c.IsWord(c.Step(at, 1), "ROW");
            return (c.Kind(at) == Tok.Number || c.Kind(at) == Tok.Variable) && c.IsAnyWord(c.Step(at, 1), "PRECEDING", "FOLLOWING");
        }

        /// <summary>
        /// Token k comes right after what a window is ordered by: "OVER (ORDER BY d", "OVER (PARTITION BY a ORDER BY d DESC"
        /// or, on a line of its own, "ORDER BY d"; not "WHERE rows", "AND rows", "ORDER BY a, rows".
        /// </summary>
        private static bool EndsWindowOrder(LineContext c, int k)
        {
            var prev = c.Step(k, -1);
            if (!(c.IsName(prev) || c.IsChar(prev, ')') || c.IsAnyWord(prev, "ASC", "DESC"))) return false;
            var depth = 0;
            var p = prev;
            for (var looked = 0; p >= 0 && looked < MaxLook; p = c.Step(p, -1), looked++)
            {
                if (c.IsChar(p, ')')) depth++;
                else if (c.IsChar(p, '('))
                {
                    if (depth == 0) return false;
                    depth--;
                }
                else if (depth == 0 && c.Kind(p) == Tok.Word)
                {
                    if (c.IsWord(p, "BY")) return c.IsWord(c.Step(p, -1), "ORDER");
                    if (IsReserved(c.Text(p)) && !c.IsAnyWord(p, "ASC", "DESC")) return false;
                }
            }
            return false;
        }

        /// <summary>"OFFSET 10 ROWS", "OFFSET (@page - 1) * @size ROWS": ROWS follows the expression, on the same line.</summary>
        private static bool IsOffsetClause(LineContext c, int k, int prev)
        {
            if (c.IsChar(prev, ',') || c.Kind(prev) == Tok.Operator || c.IsAnyWord(prev, "SELECT", "AS", "AND", "OR", "WHERE", "ON")) return false;
            var depth = 0;
            var end = Math.Min(c.Count, k + MaxLook);
            for (var j = k + 1; j < end; j++)
            {
                if (c.IsChar(j, '(')) depth++;
                else if (c.IsChar(j, ')'))
                {
                    if (--depth < 0) return false;
                }
                else if (depth == 0)
                {
                    if (c.IsAnyWord(j, "ROWS", "ROW")) return j > k + 1;
                    if (c.IsChar(j, ',') || c.IsChar(j, ';') || c.IsAnyWord(j, "FROM", "WHERE", "SELECT", "ORDER", "GROUP")) return false;
                }
            }
            return false;
        }

        private static bool IsOutputKeyword(LineContext c, int k, string word, int prev, int next)
        {
            var ends = next < 0 || c.IsChar(next, ',') || c.IsChar(next, ')') || c.IsChar(next, ';') || c.IsAnyWord(next, "AS", "WITH");
            if (prev >= 0)
            {
                // A parameter's direction: "@total int OUTPUT", "@name varchar(50) = NULL OUT", "EXEC p @x OUTPUT".
                var afterValue = c.Kind(prev) == Tok.Variable || c.IsChar(prev, ')') || c.Kind(prev) == Tok.Number || c.Kind(prev) == Tok.String
                    || c.IsWord(prev, "NULL") || (c.Kind(prev) == Tok.Word && SqlVocabulary.IsDataType(c.Text(prev)) && IsTypePosition(c, prev));
                if (afterValue && ends && !(c.IsChar(prev, ')') && IsAliasAfterParen(c, prev))) return true;
            }
            if (word.Length == 8)
            {
                // A table-valued parameter: "@rows dbo.IdList READONLY".
                if (!ends || c.IsWord(next, "WITH") || !c.IsName(prev)) return false;
                var type = prev;
                if (c.IsChar(c.Step(type, -1), '.') && c.IsName(c.Step(type, -2))) type = c.Step(type, -2);
                return c.Kind(c.Step(type, -1)) == Tok.Variable;
            }
            if (word.Length != 6) return false;
            if (prev < 0 && next < 0) return true;

            // The OUTPUT clause: "OUTPUT inserted.Id", "OUTPUT deleted.*, $action INTO @t", "OUTPUT s.Id, inserted.Id INTO @map".
            if (c.IsAnyWord(next, "inserted", "deleted") && c.IsChar(c.Step(k, 2), '.')) return true;
            if (c.Kind(next) == Tok.Pseudo) return true;
            if (prev < 0 && c.IsName(next) && c.IsChar(c.Step(k, 2), '.')) return true;
            return c.RowSourceAfter(k) && !c.SelectBefore(k) && !c.IsChar(prev, ',') && c.Kind(prev) != Tok.Operator
                && !c.IsAnyWord(prev, "SELECT", "AS", "BY", "WHERE", "AND", "OR", "ON");
        }

        /// <summary>"SELECT (a + b) output" is an alias; "varchar(50) OUTPUT" and "= (1) OUTPUT" are not told apart further than by what opens the parenthesis.</summary>
        private static bool IsAliasAfterParen(LineContext c, int close)
        {
            var depth = 0;
            var p = close;
            for (var looked = 0; p >= 0 && looked < MaxLook; p = c.Step(p, -1), looked++)
            {
                if (c.IsChar(p, ')')) depth++;
                else if (c.IsChar(p, '(') && --depth == 0)
                {
                    var before = c.Step(p, -1);
                    // A type's length, or a default value: a parameter.
                    if (before >= 0 && c.Kind(before) == Tok.Word && SqlVocabulary.IsDataType(c.Text(before))) return false;
                    if (c.IsChar(before, '=')) return false;
                    return true;
                }
            }
            return true;
        }

        // ------------------------------------------------------------------ vocabulary

        private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;

        /// <summary>Reserved words SSMS shows in its operator grey.</summary>
        private static readonly HashSet<string> OperatorKeywords = new HashSet<string>(Ci)
        {
            "AND", "OR", "NOT", "IN", "LIKE", "BETWEEN", "EXISTS", "IS", "NULL", "ALL", "ANY", "SOME",
            "JOIN", "INNER", "OUTER", "LEFT", "RIGHT", "CROSS", "FULL", "PIVOT", "UNPIVOT",
        };

        /// <summary>Functions written without parentheses.</summary>
        private static readonly HashSet<string> ParenlessFunctions = new HashSet<string>(Ci)
        {
            "CURRENT_TIMESTAMP", "CURRENT_USER", "SESSION_USER", "SYSTEM_USER", "CURRENT_DATE",
        };

        /// <summary>Not reserved, but nobody's column: SET options, table hints, index and module options.</summary>
        private static readonly HashSet<string> AlwaysKeywords = new HashSet<string>(Ci)
        {
            "NOCOUNT", "XACT_ABORT", "ANSI_NULLS", "QUOTED_IDENTIFIER", "ARITHABORT", "ANSI_WARNINGS", "ANSI_PADDING",
            "CONCAT_NULL_YIELDS_NULL", "NUMERIC_ROUNDABORT", "DEADLOCK_PRIORITY", "LOCK_TIMEOUT", "DATEFIRST", "DATEFORMAT",
            "IMPLICIT_TRANSACTIONS", "NOEXEC", "PARSEONLY", "SHOWPLAN_ALL", "SHOWPLAN_TEXT", "SHOWPLAN_XML",
            "NOLOCK", "READPAST", "UPDLOCK", "ROWLOCK", "TABLOCK", "TABLOCKX", "PAGLOCK", "XLOCK", "READUNCOMMITTED",
            "READCOMMITTED", "REPEATABLEREAD", "SERIALIZABLE", "NOEXPAND", "FORCESEEK", "FORCESCAN", "NOWAIT",
            "SCHEMABINDING", "RECOMPILE", "VIEW_METADATA", "PERSISTED", "MAXDOP", "MAXRECURSION",
            "FAST_FORWARD", "FORWARD_ONLY", "READ_ONLY", "SCROLL_LOCKS", "TYPE_WARNING",
            "WITHOUT_ARRAY_WRAPPER", "INCLUDE_NULL_VALUES", "SYSTEM_TIME", "SYSTEM_VERSIONING", "HISTORY_TABLE",
            "PAD_INDEX", "DATA_COMPRESSION", "DROP_EXISTING", "SORT_IN_TEMPDB", "IGNORE_DUP_KEY", "ALLOW_ROW_LOCKS",
            "ALLOW_PAGE_LOCKS", "STATISTICS_NORECOMPUTE", "OPTIMIZE_FOR_SEQUENTIAL_KEY",
        };

        /// <summary>What FROM t (…) and FROM t WITH (…) hold.</summary>
        private static readonly HashSet<string> TableHints = new HashSet<string>(Ci)
        {
            "NOLOCK", "READUNCOMMITTED", "READCOMMITTED", "READCOMMITTEDLOCK", "REPEATABLEREAD", "SERIALIZABLE", "SNAPSHOT",
            "UPDLOCK", "HOLDLOCK", "ROWLOCK", "PAGLOCK", "TABLOCK", "TABLOCKX", "XLOCK", "READPAST", "NOWAIT", "NOEXPAND",
            "INDEX", "FORCESEEK", "FORCESCAN", "KEEPIDENTITY", "KEEPDEFAULTS", "IGNORE_CONSTRAINTS", "IGNORE_TRIGGERS",
        };

        private static readonly HashSet<string> TableFunctionNames = BuildTableFunctionNames();

        private static HashSet<string> BuildTableFunctionNames()
        {
            var names = new HashSet<string>(Ci);
            foreach (var f in SqlVocabulary.TableFunctions) names.Add(f.Name);
            return names;
        }

        private static readonly HashSet<string> CursorOptions = new HashSet<string>(Ci)
        {
            "LOCAL", "GLOBAL", "FORWARD_ONLY", "SCROLL", "STATIC", "KEYSET", "DYNAMIC", "FAST_FORWARD", "READ_ONLY",
            "SCROLL_LOCKS", "OPTIMISTIC", "TYPE_WARNING",
        };

        /// <summary>What CREATE, ALTER and DROP can be followed by that the lexer does not reserve.</summary>
        private static readonly HashSet<string> ObjectKinds = new HashSet<string>(Ci)
        {
            "SEQUENCE", "SYNONYM", "TYPE", "ROLE", "LOGIN", "ASSEMBLY", "QUEUE", "SERVICE", "CONTRACT", "CERTIFICATE",
            "FULLTEXT", "SPATIAL", "COLUMNSTORE", "MASTER", "SYMMETRIC", "ASYMMETRIC", "CREDENTIAL", "ENDPOINT", "EVENT",
            "MESSAGE", "AGGREGATE", "SECURITY", "AVAILABILITY", "RESOURCE", "WORKLOAD", "SERVER", "APPLICATION", "BROKER",
            "REMOTE", "ROUTE",
        };

        private static bool IsReserved(string word) => SqlVocabulary.IsReservedWord(word);
    }
}
