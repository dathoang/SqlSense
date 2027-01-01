using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Microsoft.Data.SqlClient;
using SqlSense.Data.Connections;
using SqlSense.Schema;

namespace SqlSense.App.Data
{
    /// <summary>One result set. Rows keep the values as the driver returned them; text is made only for visible cells.</summary>
    internal sealed class ResultSet
    {
        public string[] Columns;
        public bool[] RightAlign;

        /// <summary>The server's type name per column ("nvarchar", "datetime2" …); null when not known.</summary>
        public string[] Types;
        public readonly List<object[]> Rows = new List<object[]>();

        /// <summary>Rows the server returned; more than <see cref="Rows"/> when the row limit cut it short.</summary>
        public long Total;

        /// <summary>
        /// Where the rows came from: the connection of the run, and the database that connection was in when this
        /// result was read (a script can USE several). Both null for a result no run produced (a test, the self-check).
        /// </summary>
        public SsmsConnectionInfo Connection;
        public string Database;
    }

    internal sealed class QueryOutcome
    {
        public bool Failed;
        public bool Cancelled;
        public TimeSpan Elapsed;
        public long Rows;
    }

    /// <summary>
    /// A query tab's connection: kept open between runs, as in SSMS, so temp tables, SET options and USE carry over.
    /// <see cref="Run"/> blocks and belongs on a background thread; <see cref="Cancel"/> may be called from any thread.
    /// </summary>
    internal sealed class QuerySession : IDisposable
    {
        private readonly object _gate = new object();
        private SqlConnection _connection;
        private SqlCommand _running;
        private Action<string, bool> _onMessage;
        private volatile bool _cancelled;

        public SsmsConnectionInfo Info { get; private set; }

        /// <summary>The database the next batch runs in.</summary>
        public string Database { get; private set; }

        public void Use(SsmsConnectionInfo info)
        {
            Close();
            Info = info;
            Database = info?.Database;
        }

        /// <summary>
        /// Switches database for the next run. Nothing is sent here (the caller is the UI thread): the open connection
        /// is moved when the next batch starts, and a failure is reported with that run.
        /// </summary>
        public void ChangeDatabase(string database)
        {
            lock (_gate) Database = database;
        }

        public List<string> ListDatabases()
        {
            var names = new List<string>();
            using (var cn = new SqlConnection(Info.ConnectionString))
            {
                cn.Open();
                using (var cmd = new SqlCommand("SELECT name FROM sys.databases WHERE state = 0 AND HAS_DBACCESS(name) = 1 ORDER BY name", cn))
                using (var reader = cmd.ExecuteReader())
                    while (reader.Read()) names.Add(reader.GetString(0));
            }
            return names;
        }

        public QueryOutcome Run(string script, int maxRows, Action<ResultSet> onResult, Action<string, bool> onMessage)
        {
            var outcome = new QueryOutcome();
            var watch = Stopwatch.StartNew();
            _cancelled = false;
            _onMessage = onMessage;
            try
            {
                var cn = Open();
                foreach (var batch in ScriptBatches.Split(script))
                {
                    for (var run = 0; run < batch.Count && !_cancelled; run++)
                    {
                        try
                        {
                            RunBatch(cn, batch.Text, maxRows, onResult, onMessage, outcome);
                        }
                        catch (SqlException ex)
                        {
                            outcome.Failed = true;
                            foreach (SqlError error in ex.Errors)
                            {
                                // Severity 10 and below are messages the server sent along with the error.
                                if (error.Class <= 10) onMessage(error.Message, false);
                                else onMessage($"Msg {error.Number}, Level {error.Class}, State {error.State}, Line {error.LineNumber + batch.FirstLine - 1}\n{error.Message}", true);
                            }
                            if (cn.State != ConnectionState.Open) throw;
                            break;
                        }
                    }
                    if (_cancelled) break;
                }
                Database = cn.Database;
            }
            catch (Exception ex)
            {
                // Everything, not only what SQL Server reports: whatever goes wrong here must end as a message in
                // the tab, never as a run that doesn't finish.
                outcome.Failed = true;
                if (!_cancelled)
                    onMessage(ex is SqlException || ex is InvalidOperationException || ex is System.IO.IOException
                        ? ex.Message
                        : ex.GetType().Name + ": " + ex.Message, true);
                if (!(ex is SqlException) && !(ex is InvalidOperationException) && !(ex is System.IO.IOException))
                    SqlSense.Diagnostics.Log.Error("Running a query", ex);
                Close();
            }
            finally
            {
                lock (_gate) _running = null;
                _onMessage = null;
            }
            outcome.Cancelled = _cancelled;
            outcome.Elapsed = watch.Elapsed;
            return outcome;
        }

        public void Cancel()
        {
            _cancelled = true;
            SqlCommand running;
            lock (_gate) running = _running;
            try
            {
                running?.Cancel();
            }
            catch (Exception ex) when (ex is SqlException || ex is InvalidOperationException)
            {
                // Already finished.
            }
        }

        private SqlConnection Open()
        {
            SqlConnection cn;
            string database;
            lock (_gate)
            {
                cn = _connection;
                database = Database;
            }
            if (cn == null || cn.State != ConnectionState.Open)
            {
                Close();
                var info = Info;
                if (info == null) throw new InvalidOperationException("Choose a connection first (Connections…).");
                if (info.Unsupported != null) throw new InvalidOperationException("This connection can't be used: " + info.Unsupported + ".");
                cn = new SqlConnection(info.ConnectionString);
                cn.InfoMessage += (s, e) =>
                {
                    foreach (SqlError message in e.Errors) _onMessage?.Invoke(message.Message, false);
                };
                // Not under the lock: Cancel and closing the tab must not wait for a connect timeout.
                cn.Open();
                lock (_gate)
                {
                    if (_cancelled)
                    {
                        cn.Dispose();
                        throw new OperationCanceledException();
                    }
                    _connection = cn;
                }
            }
            if (!string.IsNullOrEmpty(database) && !string.Equals(cn.Database, database, StringComparison.OrdinalIgnoreCase))
                cn.ChangeDatabase(database);
            return cn;
        }

        private void RunBatch(SqlConnection cn, string text, int maxRows, Action<ResultSet> onResult, Action<string, bool> onMessage, QueryOutcome outcome)
        {
            using (var cmd = new SqlCommand(text, cn) { CommandTimeout = 0 })
            {
                lock (_gate) _running = cmd;
                using (var reader = cmd.ExecuteReader())
                {
                    do
                    {
                        if (reader.FieldCount == 0) continue;
                        var count = reader.FieldCount;
                        var set = new ResultSet
                        {
                            Columns = Enumerable.Range(0, count).Select(i => reader.GetName(i)).ToArray(),
                            RightAlign = Enumerable.Range(0, count).Select(i => ValueText.IsNumeric(reader.GetFieldType(i))).ToArray(),
                            Types = Enumerable.Range(0, count).Select(i => reader.GetDataTypeName(i)).ToArray(),
                            // What the connection knows already: nothing is sent for it. Taken before the rows are
                            // read, so a USE later in the batch can't change what this result is stamped with.
                            Connection = Info,
                            Database = cn.Database,
                        };
                        while (reader.Read())
                        {
                            set.Total++;
                            if (set.Rows.Count >= maxRows) continue;
                            set.Rows.Add(ReadRow(reader, count));
                        }
                        outcome.Rows += set.Total;
                        onResult(set);
                        onMessage(set.Total > set.Rows.Count
                            ? $"({set.Total:N0} rows, first {set.Rows.Count:N0} kept)"
                            : $"({set.Total:N0} row{(set.Total == 1 ? "" : "s")})", false);
                    }
                    while (reader.NextResult());

                    if (reader.RecordsAffected >= 0)
                        onMessage($"({reader.RecordsAffected:N0} row{(reader.RecordsAffected == 1 ? "" : "s")} affected)", false);
                }
            }
        }

        /// <summary>
        /// The row's values. A value .NET has no type for (a decimal of more than 28 digits) makes the driver throw;
        /// such a row is read value by value, with the server's own text for the ones that don't fit.
        /// </summary>
        private static object[] ReadRow(SqlDataReader reader, int count)
        {
            var row = new object[count];
            try
            {
                reader.GetValues(row);
                return row;
            }
            catch (OverflowException)
            {
                for (var i = 0; i < count; i++)
                {
                    try
                    {
                        row[i] = reader.GetValue(i);
                    }
                    catch (OverflowException)
                    {
                        row[i] = reader.GetProviderSpecificValue(i)?.ToString();
                    }
                }
                return row;
            }
        }

        private void Close()
        {
            lock (_gate) CloseLocked();
        }

        private void CloseLocked()
        {
            var cn = _connection;
            _connection = null;
            if (cn == null) return;
            try
            {
                cn.Dispose();
            }
            catch (Exception ex) when (ex is SqlException || ex is InvalidOperationException)
            {
                // Nothing to do about a connection that fails to close.
            }
        }

        public void Dispose() => Close();
    }

    /// <summary>How a value from the server reads in a cell or on the clipboard.</summary>
    internal static class ValueText
    {
        public static bool IsNumeric(Type type) =>
            type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(decimal)
            || type == typeof(double) || type == typeof(float);

        public static bool IsNull(object value) => value == null || value is DBNull;

        public static string Format(object value)
        {
            switch (value)
            {
                case null:
                case DBNull _: return "NULL";
                case string s: return s;
                case bool b: return b ? "1" : "0";
                case DateTime d:
                    return d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                        : d.ToString(d.Millisecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
                case DateTimeOffset o: return o.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
                case byte[] bytes: return "0x" + Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, 64)) + (bytes.Length > 64 ? "…" : "");
                case IFormattable f: return f.ToString(null, CultureInfo.InvariantCulture);
                default: return value.ToString();
            }
        }

        /// <summary>One line for a grid cell: long text is cut and line breaks become spaces.</summary>
        public static string ForCell(object value)
        {
            var text = Format(value);
            if (text.Length > 300) text = text.Substring(0, 300) + "…";
            return text.IndexOfAny(LineBreaks) < 0 ? text : text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        }

        /// <summary>
        /// Whether <see cref="ForCell"/> of the value contains the text, case ignored. Text that a cell shows as it
        /// is (the usual case) is searched in place: a filter looks at every cell of a result.
        /// </summary>
        public static bool CellContains(object value, string text)
        {
            var shown = value is string s && s.Length <= 300 && s.IndexOfAny(LineBreaks) < 0 ? s : ForCell(value);
            return shown.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static readonly char[] LineBreaks = { '\r', '\n' };
    }
}
