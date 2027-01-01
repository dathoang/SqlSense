using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SqlSense.Core.Export;

namespace SqlSense.App.Data
{
    /// <summary>A result set as a file or a script, and the order a click on a column header gives it.</summary>
    internal static class ResultExport
    {
        public static ResultTable ToTable(ResultSet set, IReadOnlyList<object[]> rows) =>
            new ResultTable(set.Columns.Select((name, i) => new ResultColumn(name, set.Types != null && i < set.Types.Length ? set.Types[i] : null)).ToList(), rows);

        public static void SaveXlsx(string path, ResultSet set, IReadOnlyList<object[]> rows)
        {
            using (var file = File.Create(path))
                XlsxWriter.Write(file, ToTable(set, rows));
        }

        /// <summary>UTF-8 with a byte order mark, which is what spreadsheets need to read the accents right.</summary>
        public static void SaveCsv(string path, ResultSet set, IReadOnlyList<object[]> rows) =>
            File.WriteAllText(path, Csv(set, rows), new UTF8Encoding(true));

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
                    AppendCsv(text, CsvValue(value));
                }
                text.Append("\r\n");
            }
            return text.ToString();
        }

        /// <summary>A value in full: every byte, and every digit of the seconds (a cell shows less of both).</summary>
        private static string CsvValue(object value)
        {
            switch (value)
            {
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
