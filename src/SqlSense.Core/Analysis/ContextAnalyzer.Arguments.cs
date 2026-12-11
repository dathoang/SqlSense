using System;
using System.Collections.Generic;
using SqlSense.Core.Lexing;

namespace SqlSense.Core.Analysis
{
    public static partial class ContextAnalyzer
    {
        private static readonly HashSet<string> DistinctAggregates = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "COUNT", "COUNT_BIG", "SUM", "AVG", "MIN", "MAX", "STDEV", "STDEVP", "VAR", "VARP", "CHECKSUM_AGG",
        };

        /// <summary>
        /// Positions inside a call or a parenthesised clause where T-SQL expects a keyword or a fixed value rather than an
        /// expression: DATEDIFF(DAY, …), CONVERT(type, x, 103), table hints WITH (NOLOCK), OPTION (RECOMPILE),
        /// OVER (PARTITION BY … ORDER BY … ROWS …). COUNT(| only marks <see cref="CompletionContext.AggregateArgument"/>
        /// and leaves the rest to the expression rules. Null when none applies.
        /// </summary>
        private static ContextKind? ClassifyCallArgument(List<SqlToken> sig, int p, int stmtStart, CompletionContext ctx)
        {
            if (ctx.HasQualifier) return null;
            var open = EnclosingParen(sig, p, stmtStart, out var commas);
            if (open < 1 || !sig[open - 1].IsWord) return null;
            var first = p == open;
            var afterComma = sig[p].Text == ",";
            switch (sig[open - 1].Upper)
            {
                case "DATEPART":
                case "DATENAME":
                    return first ? Options(ctx, "DATEPART") : (ContextKind?)null;
                case "DATEADD":
                case "DATEDIFF":
                case "DATEDIFF_BIG":
                case "DATETRUNC":
                case "DATE_BUCKET":
                    return first ? Options(ctx, "DATEADD") : (ContextKind?)null;
                case "CONVERT":
                case "TRY_CONVERT":
                    if (first)
                    {
                        ctx.ClauseKeyword = "CONVERT";
                        return ContextKind.DataType;
                    }
                    return afterComma && commas == 2 ? Options(ctx, "CONVERT STYLE") : (ContextKind?)null;
                case "WITH":
                    return (first || afterComma) && IsTableHintList(sig, open - 1, ctx) ? Options(ctx, "TABLE HINT") : (ContextKind?)null;
                case "OPTION":
                    return first || afterComma ? Options(ctx, "QUERY HINT") : (ContextKind?)null;
                case "OVER":
                    return ClassifyOver(sig, open, p, ctx);
                default:
                    if (first && DistinctAggregates.Contains(sig[open - 1].Text)) ctx.AggregateArgument = true;
                    return null;
            }
        }

        /// <summary>The "(" that encloses sig[p] (sig[p] itself when it is one), and the commas at its level before p; -1 if none.</summary>
        private static int EnclosingParen(List<SqlToken> sig, int p, int stmtStart, out int commas)
        {
            commas = 0;
            var depth = 0;
            for (var i = p; i >= 0 && i >= stmtStart; i--)
            {
                var t = sig[i].Text;
                if (t == ")") depth++;
                else if (t == "(")
                {
                    if (depth == 0) return i;
                    depth--;
                }
                else if (t == "," && depth == 0) commas++;
                else if (t == ";" && depth == 0) return -1;
            }
            return -1;
        }

        /// <summary>"FROM dbo.T [AS] x WITH (" / "UPDATE t WITH (": the WITH follows a table source of the statement.</summary>
        private static bool IsTableHintList(List<SqlToken> sig, int withIdx, CompletionContext ctx)
        {
            foreach (var r in ctx.StatementTables)
            {
                if (r.TokenIndex < 0 || r.TokenIndex >= withIdx) continue;
                var only = true;
                for (var k = r.TokenIndex; k < withIdx && only; k++)
                    only = sig[k].IsName || sig[k].Text == "." || sig[k].Is("AS");
                if (only) return true;
            }
            return false;
        }

        /// <summary>
        /// OVER ( | → PARTITION BY / ORDER BY; after a complete PARTITION BY list → ORDER BY; after a complete ORDER BY
        /// list → ASC / DESC and window frames. Inside an unfinished expression → null (the usual expression list).
        /// </summary>
        private static ContextKind? ClassifyOver(List<SqlToken> sig, int open, int p, CompletionContext ctx)
        {
            if (p == open) return Options(ctx, "OVER");
            var last = sig[p];
            var ended = last.IsName || last.Kind == TokenKind.NumberLiteral || last.Kind == TokenKind.StringLiteral
                        || last.Text == ")" || last.Is("ASC") || last.Is("DESC");
            if (!ended) return null;
            string clause = null;
            var clauseEnd = -1;
            var depth = 0;
            for (var k = open + 1; k <= p; k++)
            {
                var t = sig[k];
                if (t.Text == "(") depth++;
                else if (t.Text == ")") depth--;
                else if (depth != 0) continue;
                else if ((t.Is("PARTITION") || t.Is("ORDER")) && k + 1 <= p && sig[k + 1].Is("BY"))
                {
                    clause = t.Upper;
                    clauseEnd = k + 1;
                }
                else if (t.Is("ROWS") || t.Is("RANGE")) clause = "FRAME";
            }
            if (p <= clauseEnd) return null;
            if (clause == "PARTITION") return Options(ctx, "OVER PARTITION");
            if (clause == "ORDER") return Options(ctx, last.Is("ASC") || last.Is("DESC") ? "OVER FRAME" : "OVER ORDER");
            return null;
        }

        private static readonly HashSet<string> OnOffOptions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NOCOUNT", "XACT_ABORT", "ANSI_NULLS", "QUOTED_IDENTIFIER", "ANSI_PADDING", "ANSI_WARNINGS", "ANSI_NULL_DFLT_ON",
            "ARITHABORT", "ARITHIGNORE", "CONCAT_NULL_YIELDS_NULL", "NUMERIC_ROUNDABORT", "NOEXEC", "PARSEONLY", "FMTONLY",
            "SHOWPLAN_XML", "SHOWPLAN_ALL", "SHOWPLAN_TEXT", "IMPLICIT_TRANSACTIONS", "CURSOR_CLOSE_ON_COMMIT", "FORCEPLAN",
        };

        /// <summary>
        /// SET | → session options; SET NOCOUNT | → ON/OFF; SET STATISTICS IO | → ON/OFF; SET TRANSACTION ISOLATION LEVEL |
        /// → levels; SET IDENTITY_INSERT | → tables, then ON/OFF. Only for a SET statement (not UPDATE … SET).
        /// </summary>
        private static ContextKind? ClassifySet(List<SqlToken> sig, int p, int stmtStart, CompletionContext ctx)
        {
            if (ctx.HasQualifier || stmtStart < 0 || stmtStart >= sig.Count || !sig[stmtStart].Is("SET") || p < stmtStart) return null;
            var n = p - stmtStart;
            if (n == 0) return Options(ctx, "SET");
            var option = sig[stmtStart + 1];
            if (option.Kind == TokenKind.Variable) return null;
            if (n == 1 && OnOffOptions.Contains(option.Text)) return Options(ctx, "ON OFF");
            if (n == 2 && option.Is("STATISTICS")) return Options(ctx, "ON OFF");
            if (n == 3 && option.Is("TRANSACTION") && sig[p - 1].Is("ISOLATION") && sig[p].Is("LEVEL")) return Options(ctx, "ISOLATION LEVEL");
            if (option.Is("IDENTITY_INSERT"))
            {
                if (n == 1)
                {
                    ctx.ClauseKeyword = "IDENTITY_INSERT";
                    return ContextKind.TableSource;
                }
                if (EndsName(sig, stmtStart + 2, p)) return Options(ctx, "ON OFF");
            }
            return null;
        }
    }
}
