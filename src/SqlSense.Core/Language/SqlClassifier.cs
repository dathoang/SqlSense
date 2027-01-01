using System;
using System.Collections.Concurrent;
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
    /// start in the middle of a comment or a string and costs far more per call; which words are reserved keywords is
    /// still asked of it (once per word, then remembered), so the two cannot drift apart.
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
            var context = new LineContext(line, tokens);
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

        /// <summary>A line's tokens, with the questions a word asks about its neighbours.</summary>
        private readonly struct LineContext
        {
            private readonly string _line;
            private readonly List<Token> _tokens;

            public LineContext(string line, List<Token> tokens)
            {
                _line = line;
                _tokens = tokens;
            }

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
            if (IsSystemProcedureName(word) && !beforeDot) return SqlClass.SystemObject;

            // After a dot it is a part of a name, whatever the word: t.date, x.[key].value, dbo.output.
            if (afterDot || beforeDot) return SqlClass.Identifier;

            // "INSERT INTO log (a, b)" and "CREATE TABLE log (…)" name a table, whatever LOG( is elsewhere.
            if (beforeParen && SqlVocabulary.FunctionNames.Contains(word)
                && !c.IsAnyWord(prev, "INTO", "TABLE", "INSERT", "UPDATE", "REFERENCES", "VIEW", "PROCEDURE", "PROC", "FUNCTION", "EXEC", "EXECUTE"))
                return SqlClass.Function;
            if (ParenlessFunctions.Contains(word)) return SqlClass.Function;

            if (IsReserved(word))
            {
                if (SqlVocabulary.IsDataType(word)) return IsTypeKeywordPosition(c, k) ? SqlClass.DataType : SqlClass.Keyword;
                return OperatorKeywords.Contains(word) ? SqlClass.OperatorKeyword : SqlClass.Keyword;
            }

            if (SqlVocabulary.IsDataType(word))
            {
                if (!AmbiguousTypes.Contains(word) || IsTypePosition(c, k)) return SqlClass.DataType;
                // "time" and "xml" are also words of a clause (AT TIME ZONE, FOR XML): decided below.
            }

            if (AlwaysKeywords.Contains(word)) return SqlClass.Keyword;
            return IsSoftKeyword(c, k, word, prev, next, out var cls) ? cls : SqlClass.Identifier;
        }

        private static bool IsSystemSchema(string word) =>
            string.Equals(word, "sys", StringComparison.OrdinalIgnoreCase) || string.Equals(word, "INFORMATION_SCHEMA", StringComparison.OrdinalIgnoreCase);

        private static bool IsSystemProcedureName(string word) =>
            word.Length > 3 && word[2] == '_' && (word[1] == 'p' || word[1] == 'P')
            && (word[0] == 's' || word[0] == 'S' || word[0] == 'x' || word[0] == 'X');

        /// <summary>"table" and "cursor" are reserved and also types: DECLARE @t TABLE, @c CURSOR.</summary>
        private static bool IsTypeKeywordPosition(LineContext c, int k)
        {
            var prev = c.Step(k, -1);
            if (c.Kind(prev) == Tok.Variable) return true;
            return c.IsWord(prev, "AS") && c.Kind(c.Step(k, -2)) == Tok.Variable;
        }

        /// <summary>
        /// Where a word that is both a type and a plausible column name (date, time, text, xml …) is the type: after a
        /// variable or a column name being declared, after RETURNS, in CAST(x AS …) and CONVERT(…, x).
        /// </summary>
        private static bool IsTypePosition(LineContext c, int k)
        {
            var prev = c.Step(k, -1);
            if (prev < 0) return false;
            if (c.Kind(prev) == Tok.Variable) return true;
            if (c.IsWord(prev, "RETURNS")) return true;
            if (c.IsWord(prev, "AS"))
            {
                var before = c.Step(k, -2);
                return c.Kind(before) == Tok.Variable || InsideCall(c, k, "CAST", "TRY_CAST");
            }
            if (c.IsChar(prev, '(')) return c.IsAnyWord(c.Step(k, -2), "CONVERT", "TRY_CONVERT");
            if (c.IsName(prev))
            {
                // "created date NOT NULL," in a column list; not "SELECT t.created date" (a column and its alias).
                var before = c.Step(k, -2);
                if (c.IsChar(before, '.')) return false;
                var next = c.Step(k, 1);
                return next < 0 || c.IsChar(next, ',') || c.IsChar(next, ')') || c.IsChar(next, '(') || c.IsChar(next, ';') || c.IsChar(next, '=')
                    || c.IsAnyWord(next, "NOT", "NULL", "IDENTITY", "PRIMARY", "DEFAULT", "CONSTRAINT", "COLLATE", "REFERENCES", "UNIQUE", "CHECK", "SPARSE", "OUTPUT", "OUT", "READONLY");
            }
            return false;
        }

        private static bool InsideCall(LineContext c, int k, params string[] functions)
        {
            var depth = 0;
            for (var p = c.Step(k, -1); p >= 0; p = c.Step(p, -1))
            {
                if (c.IsChar(p, ')')) depth++;
                else if (c.IsChar(p, '('))
                {
                    if (depth == 0) return c.IsAnyWord(c.Step(p, -1), functions);
                    depth--;
                }
            }
            return false;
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
                    return (prev < 0 || c.IsChar(prev, ';') || c.IsAnyWord(prev, "ELSE", "BEGIN"))
                        && (next < 0 || c.IsChar(next, ';') || c.Kind(next) == Tok.Number || c.Kind(next) == Tok.Variable);
                case "APPLY":
                    cls = SqlClass.OperatorKeyword;
                    return c.IsAnyWord(prev, "CROSS", "OUTER");
                case "PARTITION":
                    return c.IsWord(next, "BY") || c.IsAnyWord(prev, "CREATE", "ALTER", "DROP");
                case "ROWS":
                case "ROW":
                    return c.Kind(prev) == Tok.Number || c.Kind(prev) == Tok.Variable || c.IsChar(prev, ')')
                        || c.IsAnyWord(prev, "CURRENT") || c.IsAnyWord(next, "BETWEEN", "UNBOUNDED", "CURRENT");
                case "RANGE":
                    return c.IsAnyWord(next, "BETWEEN", "UNBOUNDED", "CURRENT");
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
                    return c.IsAnyWord(prev, "NOT", "WHEN");
                case "TARGET":
                case "SOURCE":
                    return c.IsWord(prev, "BY") && c.IsWord(c.Step(k, -2), "MATCHED");
                case "OUTPUT":
                case "OUT":
                case "READONLY":
                    return IsOutputKeyword(c, k, word, prev, next);
                case "OFFSET":
                    return c.IsAnyWord(c.Step(k, 2), "ROWS", "ROW");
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
                    return (prev < 0 || c.IsChar(prev, ')')) && next >= 0 && !c.IsChar(next, ',') && c.Kind(next) != Tok.Operator;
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

        /// <summary>The token before a run of cursor options.</summary>
        private static int FirstBefore(LineContext c, int k)
        {
            while (k >= 0 && c.Kind(k) == Tok.Word && CursorOptions.Contains(c.Text(k))) k = c.Step(k, -1);
            return k;
        }

        private static bool IsOutputKeyword(LineContext c, int k, string word, int prev, int next)
        {
            var ends = next < 0 || c.IsChar(next, ',') || c.IsChar(next, ')') || c.IsChar(next, ';') || c.IsAnyWord(next, "AS", "WITH");
            if (prev >= 0)
            {
                // A parameter's direction: "@total int OUTPUT", "@name varchar(50) = NULL OUT", "EXEC p @x OUTPUT".
                var afterValue = c.Kind(prev) == Tok.Variable || c.IsChar(prev, ')') || c.Kind(prev) == Tok.Number || c.Kind(prev) == Tok.String
                    || c.IsWord(prev, "NULL") || (c.Kind(prev) == Tok.Word && SqlVocabulary.IsDataType(c.Text(prev)));
                if (afterValue && ends && !(c.IsChar(prev, ')') && IsAliasAfterParen(c, prev))) return true;
            }
            if (word.Length != 6) return false;
            if (prev < 0 && next < 0) return true;

            // The OUTPUT clause: "OUTPUT inserted.Id", "OUTPUT deleted.*, $action INTO @t".
            if (c.IsAnyWord(next, "inserted", "deleted") && c.IsChar(c.Step(k, 2), '.')) return true;
            if (c.Kind(next) == Tok.Pseudo) return true;
            return false;
        }

        /// <summary>"SELECT (a + b) output" is an alias; "varchar(50) OUTPUT" and "= (1) OUTPUT" are not told apart further than by what opens the parenthesis.</summary>
        private static bool IsAliasAfterParen(LineContext c, int close)
        {
            var depth = 0;
            for (var p = close; p >= 0; p = c.Step(p, -1))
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

        /// <summary>Types whose name is also an everyday column name: coloured as a type only where one is expected.</summary>
        private static readonly HashSet<string> AmbiguousTypes = new HashSet<string>(Ci)
        {
            "date", "time", "text", "image", "json", "vector", "xml", "money", "timestamp", "geography", "geometry",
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
            "UNBOUNDED", "PRECEDING", "FOLLOWING", "FAST_FORWARD", "FORWARD_ONLY", "READ_ONLY", "SCROLL_LOCKS", "TYPE_WARNING",
            "WITHOUT_ARRAY_WRAPPER", "INCLUDE_NULL_VALUES", "SYSTEM_TIME", "SYSTEM_VERSIONING", "HISTORY_TABLE",
            "PAD_INDEX", "DATA_COMPRESSION", "DROP_EXISTING", "SORT_IN_TEMPDB", "IGNORE_DUP_KEY", "ALLOW_ROW_LOCKS",
            "ALLOW_PAGE_LOCKS", "STATISTICS_NORECOMPUTE", "OPTIMIZE_FOR_SEQUENTIAL_KEY",
        };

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

        // Which words the lexer reserves: asked of it once per word. Words only; the cache cannot grow without bound
        // because identifiers that are not plain short words are answered without it.
        private static readonly ConcurrentDictionary<string, bool> Reserved = new ConcurrentDictionary<string, bool>(Ci);
        private const int MaxReservedLength = 32, MaxReservedCache = 100000;

        internal static bool IsReserved(string word)
        {
            if (word.Length < 2 || word.Length > MaxReservedLength) return false;
            foreach (var ch in word)
                if (!((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch == '_')) return false;
            if (Reserved.TryGetValue(word, out var known)) return known;
            bool reserved;
            try
            {
                var tokens = SqlLexer.Tokenize(word);
                reserved = tokens.Count == 1 && (tokens[0].Kind == TokenKind.Keyword || tokens[0].Kind == TokenKind.Go);
            }
            catch (Exception)
            {
                reserved = false;
            }
            if (Reserved.Count >= MaxReservedCache) Reserved.Clear();
            Reserved[word] = reserved;
            return reserved;
        }
    }
}
