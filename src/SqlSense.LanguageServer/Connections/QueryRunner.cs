using SqlSense.Data.Connections;
using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using SqlSense.Schema;

namespace SqlSense.LanguageServer.Connections
{
    /// <summary>
    /// "sqlsense-ls run": executes a script (a file, or the text selected in it) on a saved connection and prints each
    /// result set as a text table, for editors without a results grid. Batches are split on GO lines, as in SSMS.
    /// </summary>
    internal sealed class QueryRunner
    {
        public const string Usage = @"Runs a SQL script on a saved connection and prints the results.

  sqlsense-ls run --file <path> [--selection <text> | --selection-env <NAME>] [--connection <name>] [--max-rows <n>]
  sqlsense-ls run --sql ""SELECT …"" [--connection <name>]

  --file         the script; its ""-- sqlsense: <name>"" comment picks the connection
  --selection    run this text instead of the whole file (ignored when empty)
  --selection-env  the same, read from this environment variable (Zed tasks: ZED_SELECTED_TEXT)
  --connection   a saved connection (see: sqlsense-ls connection list); default: the file's, else the default one
  --max-rows     rows printed per result set (default 1000; the rest are counted, not shown)";

        private const int MaxCellWidth = 60;

        private readonly TextWriter _out;
        private readonly string _storePath;

        public QueryRunner(TextWriter output, string storePath)
        {
            _out = output;
            _storePath = storePath;
        }

        public int Run(string[] args)
        {
            string file = null, selection = null, sql = null, connectionName = null;
            var maxRows = 1000;
            for (var i = 0; i < args.Length; i++)
            {
                var option = args[i];
                if (option == "--help" || option == "-h")
                {
                    _out.WriteLine(Usage);
                    return 0;
                }
                if (i + 1 >= args.Length) return Fail(option + " needs a value.\n\n" + Usage);
                var value = args[++i];
                switch (option)
                {
                    case "--file": file = value; break;
                    case "--selection": selection = value; break;
                    // Editors that put the selection in the task's environment (Zed: ZED_SELECTED_TEXT); unset = none.
                    case "--selection-env": selection = Environment.GetEnvironmentVariable(value); break;
                    case "--sql": sql = value; break;
                    case "--connection": connectionName = value; break;
                    case "--max-rows":
                        if (!int.TryParse(value, out maxRows) || maxRows < 1) return Fail("--max-rows needs a positive number.");
                        break;
                    default: return Fail("Unknown option: " + option + "\n\n" + Usage);
                }
            }

            string fileText = null;
            if (file != null)
            {
                try
                {
                    fileText = TextFile.Read(file);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    return Fail("Can't read " + file + ": " + ex.Message);
                }
            }
            var script = !string.IsNullOrWhiteSpace(selection) ? selection : sql ?? fileText;
            if (string.IsNullOrWhiteSpace(script)) return Fail("Nothing to run.\n\n" + Usage);

            ConnectionStore store;
            try
            {
                store = ConnectionStore.Load(_storePath);
            }
            catch (InvalidDataException ex)
            {
                return Fail(ex.Message);
            }
            if (connectionName == null)
            {
                // The file's own choice counts even when only a selection runs.
                var directive = Server.DirectiveIn(fileText ?? script);
                connectionName = directive.Success ? directive.Groups["name"].Value
                    : !string.IsNullOrWhiteSpace(store.Default) ? store.Default
                    : store.Connections.Count == 1 ? store.Connections.Keys.First()
                    : null;
            }
            if (connectionName == null)
                return Fail(store.Connections.Count == 0
                    ? "No saved connections yet. Add one with: sqlsense-ls connection add"
                    : "Which connection? Add \"-- sqlsense: <name>\" to the file or set a default (sqlsense-ls connection default <name>). Saved: "
                      + string.Join(", ", store.Connections.Keys));
            if (!store.Connections.TryGetValue(connectionName, out var connectionString))
                return Fail($"No saved connection named '{connectionName}'. Saved: {string.Join(", ", store.Connections.Keys)}");
            var info = SsmsConnectionInfo.FromConnectionString(connectionString, null);
            if (info.Unsupported != null) return Fail($"'{connectionName}' can't be used: {info.Unsupported}.");

            var what = !string.IsNullOrWhiteSpace(selection)
                ? $"selection ({selection.Trim().Split('\n').Length} line{(selection.Trim().Contains('\n') ? "s" : "")})"
                : file != null ? "whole file " + Path.GetFileName(file) : "statement";
            _out.WriteLine($"── {connectionName}: {info.Server} / {(string.IsNullOrEmpty(info.Database) ? "(login default)" : info.Database)} ── {what}");
            return Execute(info, script, maxRows);
        }

        private int Execute(SsmsConnectionInfo info, string script, int maxRows)
        {
            var watch = Stopwatch.StartNew();
            var failed = false;
            try
            {
                using (var cn = new SqlConnection(info.ConnectionString))
                {
                    cn.InfoMessage += (s, e) =>
                    {
                        foreach (SqlError message in e.Errors) _out.WriteLine(message.Message);
                    };
                    cn.Open();
                    foreach (var batch in SplitBatches(script))
                    {
                        for (var run = 0; run < batch.Count; run++)
                        {
                            try
                            {
                                ExecuteBatch(cn, batch.Text, maxRows);
                            }
                            catch (SqlException ex)
                            {
                                failed = true;
                                foreach (SqlError error in ex.Errors)
                                {
                                    // Severity 10 and below are messages the server sent along with the error.
                                    if (error.Class <= 10) _out.WriteLine(error.Message);
                                    else _out.WriteLine($"Msg {error.Number}, Level {error.Class}, State {error.State}, Line {error.LineNumber + batch.FirstLine - 1}\n{error.Message}");
                                }
                                if (cn.State != ConnectionState.Open) throw; // the server closed the connection
                                break;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is SqlException || ex is InvalidOperationException || ex is IOException || ex is OverflowException || ex is InvalidCastException || ex is FormatException)
            {
                // The last three: a value the driver can't hand over as a .NET type (a decimal wider than 28 digits).
                failed = true;
                _out.WriteLine("Error: " + ex.Message);
            }
            _out.WriteLine($"── {(failed ? "finished with errors" : "done")} in {watch.Elapsed.TotalSeconds:0.00} s");
            return failed ? 1 : 0;
        }

        private void ExecuteBatch(SqlConnection cn, string text, int maxRows)
        {
            using (var cmd = new SqlCommand(text, cn) { CommandTimeout = 0 })
            using (var reader = cmd.ExecuteReader())
            {
                do
                {
                    if (reader.FieldCount == 0) continue;
                    var columns = Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetName(i)).ToArray();
                    var numeric = Enumerable.Range(0, reader.FieldCount).Select(i => IsNumeric(reader.GetFieldType(i))).ToArray();
                    var rows = new List<string[]>();
                    long total = 0;
                    while (reader.Read())
                    {
                        total++;
                        if (rows.Count >= maxRows) continue;
                        var row = new string[columns.Length];
                        for (var i = 0; i < row.Length; i++) row[i] = FormatValue(reader.IsDBNull(i) ? null : reader.GetValue(i));
                        rows.Add(row);
                    }
                    WriteTable(_out, columns, numeric, rows);
                    _out.WriteLine(total > rows.Count
                        ? $"({total:N0} rows, first {rows.Count:N0} shown)"
                        : $"({total:N0} row{(total == 1 ? "" : "s")})");
                    _out.WriteLine();
                }
                while (reader.NextResult());

                if (reader.RecordsAffected >= 0)
                    _out.WriteLine($"({reader.RecordsAffected:N0} row{(reader.RecordsAffected == 1 ? "" : "s")} affected)");
            }
        }

        /// <summary>Splits a script on GO lines; empty batches are dropped.</summary>
        internal static List<ScriptBatch> SplitBatches(string script) => ScriptBatches.Split(script);

        private static bool IsNumeric(Type type) =>
            type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(decimal)
            || type == typeof(double) || type == typeof(float);

        internal static string FormatValue(object value)
        {
            switch (value)
            {
                case null: return "NULL";
                case string s: return Clip(s.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' '));
                case bool b: return b ? "1" : "0";
                case DateTime d:
                    return d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : d.ToString(d.Millisecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                case DateTimeOffset o: return o.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
                case byte[] bytes:
                    return "0x" + Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, 24)) + (bytes.Length > 24 ? "…" : "");
                case IFormattable f: return f.ToString(null, CultureInfo.InvariantCulture);
                default: return Clip(value.ToString());
            }
        }

        private static string Clip(string text) => text.Length <= MaxCellWidth ? text : text.Substring(0, MaxCellWidth - 1) + "…";

        /// <summary>A plain text table: header, rule, rows; numbers right-aligned.</summary>
        internal static void WriteTable(TextWriter output, string[] columns, bool[] rightAlign, List<string[]> rows)
        {
            var headers = columns.Select(c => string.IsNullOrEmpty(c) ? "(no name)" : Clip(c)).ToArray();
            var widths = headers.Select(h => h.Length).ToArray();
            foreach (var row in rows)
                for (var i = 0; i < widths.Length; i++)
                    widths[i] = Math.Max(widths[i], row[i].Length);

            var line = new StringBuilder();
            void Write(string[] cells, bool header)
            {
                line.Clear();
                for (var i = 0; i < cells.Length; i++)
                {
                    if (i > 0) line.Append(" | ");
                    line.Append(rightAlign[i] && !header ? cells[i].PadLeft(widths[i]) : cells[i].PadRight(widths[i]));
                }
                output.WriteLine(line.ToString().TrimEnd());
            }
            Write(headers, true);
            output.WriteLine(string.Join("-+-", widths.Select(w => new string('-', w))));
            foreach (var row in rows) Write(row, false);
        }

        private int Fail(string message)
        {
            _out.WriteLine(message);
            return 1;
        }
    }
}
