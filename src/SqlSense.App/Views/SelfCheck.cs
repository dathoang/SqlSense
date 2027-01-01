using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SqlSense.App.Data;

namespace SqlSense.App.Views
{
    /// <summary>
    /// "--screenshot &lt;png&gt;": fills the window with a sample script, asks for suggestions, formats, shows a sample
    /// result, saves a picture and a one-line report next to it, then exits. It is how a published build (Native AOT
    /// trims what it thinks is unused) is checked without a person or a database.
    /// </summary>
    internal static class SelfCheck
    {
        public static async Task RunAsync(MainWindow window, string path)
        {
            var report = "";
            try
            {
                var tab = window.Active;
                MemoryReport.Mark("opened");
                tab.Editor.Text = "select o.OrderId,o.Total from dbo.Orders o where o.Total>100\nbegin\n    select 1\nend\n\nSEL";
                tab.Editor.Format();
                var formatted = tab.Editor.Text.Contains("SELECT o.OrderId");
                MemoryReport.Mark("formatted");
                // SQLSENSE_SELFCHECK_TYPE: text to end the script with instead, to try a particular suggestion list.
                var typed = Environment.GetEnvironmentVariable("SQLSENSE_SELFCHECK_TYPE");
                if (!string.IsNullOrEmpty(typed)) tab.Editor.Text = tab.Editor.Text.Substring(0, tab.Editor.Text.Length - 3) + typed;
                // SQLSENSE_SELFCHECK_WAIT: milliseconds to wait first, for the default connection's metadata to load.
                if (int.TryParse(Environment.GetEnvironmentVariable("SQLSENSE_SELFCHECK_WAIT"), out var wait)) await Task.Delay(wait);
                tab.Editor.CaretOffset = tab.Editor.Text.Length;
                tab.Editor.ShowSuggestions(true);
                await Task.Delay(700);
                var suggestions = tab.Editor.OpenSuggestions?.Count ?? 0;
                var first = tab.Editor.OpenSuggestions?.FirstOrDefault()?.Text;
                var started = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds - 700;
                var list = tab.Editor.SuggestionList;
                if (list != null && list.Bounds.Width > 0)
                    using (var popup = new RenderTargetBitmap(new PixelSize((int)list.Bounds.Width, (int)list.Bounds.Height)))
                    {
                        popup.Render(list);
                        popup.Save(path + ".list.png", new PngBitmapEncoderOptions());
                    }
                tab.Editor.AcceptSelected();
                var accepted = first != null && tab.Editor.Text.EndsWith(first, StringComparison.Ordinal);
                MemoryReport.Mark("suggestions");

                var set = new ResultSet { Columns = new[] { "OrderId", "Customer", "Total", "Placed", "Note" }, RightAlign = new[] { true, false, true, false, false }, Types = new[] { "int", "nvarchar", "money", "datetime", "nvarchar" }, Total = 3 };
                set.Rows.Add(new object[] { 1, "Ann", 120.50m, new DateTime(2026, 3, 4), DBNull.Value });
                set.Rows.Add(new object[] { 2, "Bartholomew", 99999.99m, new DateTime(2026, 3, 4, 5, 6, 7), "gift" });
                set.Rows.Add(new object[] { 3, "Chi", 7m, new DateTime(2026, 12, 31), "line\nbreak" });
                tab.ShowResults(true);
                tab.Results.AddResult(set);
                tab.Results.AddMessage("(3 rows)");
                await Task.Delay(700);

                // What the results menu does, on the natively compiled build: order by a column, a workbook, a script.
                var view = tab.Results.ViewAt(0);
                MemoryReport.Mark("results");
                view.SortBy(2);
                var sorted = view.Rows.Count == 3 && Equals(view.Rows[0][0], 3);
                var workbook = Path.Combine(Path.GetTempPath(), "sqlsense-selfcheck-" + Environment.ProcessId + ".xlsx");
                long xlsx;
                try
                {
                    ResultExport.SaveXlsx(workbook, set, view.Rows);
                    xlsx = new FileInfo(workbook).Length;
                }
                finally
                {
                    File.Delete(workbook);
                }
                var insert = ResultExport.InsertScript(set, view.Rows, "SELECT * FROM dbo.Orders", 0).Contains("INSERT INTO [dbo].[Orders]");
                tab.Editor.Text += "\nINSERT INTO dbo.Orders (OrderId, Total) VALUES (1, 2)";
                tab.Editor.CaretOffset = tab.Editor.Text.LastIndexOf("Total", StringComparison.Ordinal) + 1;
                var pairs = tab.Editor.HighlightedPairs.Count;
                await Task.Delay(300);

                var size = new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height);
                using (var bitmap = new RenderTargetBitmap(size))
                {
                    bitmap.Render(window);
                    bitmap.Save(path, new PngBitmapEncoderOptions());
                }
                // SQLSENSE_SELFCHECK_KEYRING=skip: leave the keyring alone (the check stores and removes an entry).
                var keyring = Environment.GetEnvironmentVariable("SQLSENSE_SELFCHECK_KEYRING") == "skip" ? "skipped" : SqlSense.Data.Connections.SecretStore.Check() ?? "ok";
                // SQLSENSE_SELFCHECK_MEMORY=1 (or "steps"): where the memory is, in <picture>.mem.txt (see MemoryReport).
                var memory = Environment.GetEnvironmentVariable("SQLSENSE_SELFCHECK_MEMORY");
                if (memory == "1" || memory == "steps") File.WriteAllText(path + ".mem.txt", MemoryReport.Build());
                report = $"keyring={keyring} formatted={formatted} suggestions={suggestions} first={first} accepted={accepted} readyMs={started:0} memoryMb={Environment.WorkingSet / 1048576} folds={tab.Editor.TextArea.TextView.LineTransformers.Count >= 0} copy={ResultsView.CopyText(set, set.Rows, true).Split('\n').Length - 1} sorted={sorted} xlsx={xlsx > 1000} insert={insert} pairs={pairs} objects={window.ObjectsVisible}";
            }
            catch (Exception ex)
            {
                report = "FAILED: " + ex;
            }
            // Whatever writing the report or the wait does, the window closes: a script is waiting for the process.
            try
            {
                File.WriteAllText(path + ".txt", report + "\n");
                // SQLSENSE_SELFCHECK_HOLD: milliseconds (ten minutes at most) to stay open afterwards, to look at the
                // process from outside.
                var hold = HoldMilliseconds(Environment.GetEnvironmentVariable("SQLSENSE_SELFCHECK_HOLD"));
                if (hold > 0) await Task.Delay(hold);
            }
            finally
            {
                Dispatcher.UIThread.Post(window.CloseWithoutAsking);
            }
        }

        /// <summary>Digits only, above zero, ten minutes at most; anything else is no wait (0).</summary>
        internal static int HoldMilliseconds(string text)
        {
            const int most = 10 * 60 * 1000;
            if (!long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0) return 0;
            return (int)Math.Min(value, most);
        }
    }
}
