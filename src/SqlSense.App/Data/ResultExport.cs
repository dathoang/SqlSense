using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SqlSense.Core.Export;

namespace SqlSense.App.Data
{
    /// <summary>One column of the order the rows are shown in.</summary>
    internal readonly struct SortKey
    {
        public SortKey(int column, bool descending)
        {
            Column = column;
            Descending = descending;
        }

        public int Column { get; }
        public bool Descending { get; }
    }

    /// <summary>A result set as a file or a script, the order header clicks give it and the rows a filter keeps.</summary>
    internal static class ResultExport
    {
        public static ResultTable ToTable(ResultSet set, IReadOnlyList<object[]> rows) =>
            new ResultTable(set.Columns.Select((name, i) => new ResultColumn(name, set.Types != null && i < set.Types.Length ? set.Types[i] : null)).ToList(), rows);

        public static void SaveXlsx(string path, ResultSet set, IReadOnlyList<object[]> rows) =>
            WriteFile(path, file => XlsxWriter.Write(file, ToTable(set, rows)));

        /// <summary>The rows of a result that a sheet takes: Excel's limit, less the header row.</summary>
        public static int SheetRows(int rows) => Math.Min(rows, XlsxWriter.MaxRows - 1);

        /// <summary>
        /// Writes a file so that it is either whole or not there: into a temporary file next to it, which takes the
        /// file's place only once everything is written. An export that fails leaves what was at
        /// <paramref name="path"/> as it was.
        /// </summary>
        public static void WriteFile(string path, Action<Stream> write)
        {
            var full = Path.GetFullPath(path);
            var temp = Path.Combine(Path.GetDirectoryName(full) ?? "", "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    write(file);
                File.Move(temp, full, overwrite: true);
            }
            catch
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // The failure that brought us here is the one to report.
                }
                throw;
            }
        }

        /// <summary>Every result of a run in one workbook: a sheet each, "Result 1", "Result 2" …, in that order.</summary>
        public static void SaveXlsx(string path, IReadOnlyList<(ResultSet Set, IReadOnlyList<object[]> Rows)> results)
        {
            if (results == null || results.Count == 0) throw new ArgumentException("There are no results to save.", nameof(results));
            var tables = results.Select(r => ToTable(r.Set, r.Rows)).ToList();
            var names = Enumerable.Range(1, tables.Count).Select(n => "Result " + n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
            WriteFile(path, file => XlsxWriter.Write(file, tables, names));
        }

        /// <summary>UTF-8 with a byte order mark, which is what spreadsheets need to read the accents right.</summary>
        public static void SaveCsv(string path, ResultSet set, IReadOnlyList<object[]> rows) =>
            WriteFile(path, file =>
            {
                using (var writer = new StreamWriter(file, new UTF8Encoding(true)))
                    writer.Write(Csv(set, rows));
            });

        public static string Csv(ResultSet set, IEnumerable<object[]> rows)
        {
            var text = new StringBuilder();
            for (var i = 0; i < set.Columns.Length; i++)
            {
                if (i > 0) text.Append(',');
                AppendCsv(text, set.Columns[i]);
            }
            text.Append("\r\n");
            foreach (var row in rows)
            {
                for (var i = 0; i < row.Length; i++)
                {
                    if (i > 0) text.Append(',');
                    var value = row[i];
                    if (ValueText.IsNull(value)) continue;
                    AppendCsv(text, FullText(value));
                }
                text.Append("\r\n");
            }
            return text.ToString();
        }

        /// <summary>
        /// A value in full: all of a long text, every byte, and every digit of the seconds (a cell shows less of
        /// each). NULL is the empty text.
        /// </summary>
        public static string FullText(object value)
        {
            switch (value)
            {
                case null:
                case DBNull _: return "";
                case byte[] bytes: return "0x" + Convert.ToHexString(bytes);
                case DateTime d when d.TimeOfDay != TimeSpan.Zero:
                    return d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", System.Globalization.CultureInfo.InvariantCulture);
                case DateTimeOffset o:
                    return o.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", System.Globalization.CultureInfo.InvariantCulture);
                default: return ValueText.Format(value);
            }
        }

        private static readonly char[] CsvSpecial = { ',', '"', '\r', '\n' };

        private static void AppendCsv(StringBuilder text, string value)
        {
            value = value ?? "";
            var quote = value.IndexOfAny(CsvSpecial) >= 0 || (value.Length > 0 && (value[0] == ' ' || value[value.Length - 1] == ' '));
            if (!quote)
            {
                text.Append(value);
                return;
            }
            text.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');
        }

        /// <summary>
        /// INSERT statements for the rows. <paramref name="script"/> is what was run and <paramref name="resultIndex"/>
        /// the result's position in it: the table the rows came from is guessed from them.
        /// </summary>
        public static string InsertScript(ResultSet set, IReadOnlyList<object[]> rows, string script, int resultIndex) =>
            InsertScriptGenerator.Generate(ToTable(set, rows), InsertScriptGenerator.GuessTableName(script, resultIndex));

        /// <summary>The rows ordered by one column, NULLs first; rows that compare equal keep their order.</summary>
        public static List<object[]> Sort(IEnumerable<object[]> rows, int column, bool descending)
        {
            var comparer = new ValueComparer();
            object Key(object[] row) => column < row.Length ? row[column] : null;
            return (descending ? rows.OrderByDescending(Key, comparer) : rows.OrderBy(Key, comparer)).ToList();
        }

        /// <summary>
        /// The rows ordered by several columns, the first key first; rows equal in all of them keep their order.
        /// No keys: the rows as given (the same list).
        /// </summary>
        public static IReadOnlyList<object[]> Sort(IReadOnlyList<object[]> rows, IReadOnlyList<SortKey> keys)
        {
            if (keys == null || keys.Count == 0) return rows;
            var comparer = new ValueComparer();
            IOrderedEnumerable<object[]> ordered = null;
            foreach (var key in keys)
            {
                var column = key.Column;
                object Key(object[] row) => column < row.Length ? row[column] : null;
                if (ordered == null) ordered = key.Descending ? rows.OrderByDescending(Key, comparer) : rows.OrderBy(Key, comparer);
                else ordered = key.Descending ? ordered.ThenByDescending(Key, comparer) : ordered.ThenBy(Key, comparer);
            }
            return ordered.ToList();
        }

        /// <summary>
        /// The rows with <paramref name="text"/> somewhere in a cell as the grid shows it (case ignored), in the order
        /// given. Meant for a background thread: <paramref name="stale"/> is asked now and then, and null comes back
        /// once it says the answer is no longer wanted.
        /// </summary>
        public static List<object[]> Filter(IReadOnlyList<object[]> rows, string text, Func<bool> stale = null)
        {
            var kept = new List<object[]>();
            for (var r = 0; r < rows.Count; r++)
            {
                if (stale != null && (r & 1023) == 1023 && stale()) return null;
                var row = rows[r];
                for (var c = 0; c < row.Length; c++)
                {
                    if (!ValueText.CellContains(row[c], text)) continue;
                    kept.Add(row);
                    break;
                }
            }
            return kept;
        }

        private sealed class ValueComparer : IComparer<object>
        {
            public int Compare(object x, object y)
            {
                var xNull = ValueText.IsNull(x);
                var yNull = ValueText.IsNull(y);
                if (xNull || yNull) return xNull ? (yNull ? 0 : -1) : 1;
                if (x is string a && y is string b) return string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
                if (x is byte[] p && y is byte[] q) return p.AsSpan().SequenceCompareTo(q);
                if (x.GetType() == y.GetType() && x is IComparable comparable) return comparable.CompareTo(y);
                // Mixed types in one column (sql_variant, or a value kept as the server's text).
                return string.Compare(ValueText.Format(x), ValueText.Format(y), StringComparison.CurrentCultureIgnoreCase);
            }
        }
    }
}
