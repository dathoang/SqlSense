using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit.Rendering;
using SqlSense.App.Editor;
using SqlSense.Core.Language;
using Xunit;

namespace SqlSense.App.Tests
{
    public class ColorizerTests
    {
        private static readonly string Missing = TestPaths.Missing;

        private static SqlEditor Editor(string text, out Window window)
        {
            var editor = new SqlEditor(AppState.Load(Missing, Missing), _ => null);
            window = new Window { Content = editor, Width = 900, Height = 600 };
            window.Show();
            editor.Text = text;
            return editor;
        }

        private static SqlEditor Editor(string text) => Editor(text, out _);

        /// <summary>The visual lines of what the editor shows, built as they are for drawing.</summary>
        private static TextView Drawn(SqlEditor editor)
        {
            Dispatcher.UIThread.RunJobs();
            var view = editor.TextArea.TextView;
            view.EnsureVisualLines();
            return view;
        }

        /// <summary>The colour the text at <paramref name="offset"/> is drawn in.</summary>
        private static IBrush BrushAt(SqlEditor editor, int offset)
        {
            var view = Drawn(editor);
            var line = view.GetOrConstructVisualLine(editor.Document.GetLineByOffset(offset));
            var relative = offset - line.FirstDocumentLine.Offset;
            var element = line.Elements.First(e => relative >= e.RelativeTextOffset && relative < e.RelativeTextOffset + e.DocumentLength);
            return element.TextRunProperties.ForegroundBrush;
        }

        private static string Classes(SqlEditor editor, int lineNumber)
        {
            var line = editor.Document.GetLineByNumber(lineNumber);
            var text = editor.Document.GetText(line);
            return string.Join(" ", editor.Colors.SpansOf(lineNumber)
                .Where(s => s.Class != SqlClass.Identifier && s.Class != SqlClass.Punctuation)
                .Select(s => text.Substring(s.Start, s.Length) + "=" + s.Class));
        }

        [AvaloniaFact]
        public void The_editor_is_coloured_by_the_engine_and_not_by_a_built_in_definition()
        {
            var editor = Editor("SELECT name, GETDATE() FROM sys.objects WHERE id = @id -- done");
            Assert.Null(editor.SyntaxHighlighting);
            Assert.Single(editor.TextArea.TextView.LineTransformers.OfType<SqlColorizer>());
            Assert.Same(editor.Colors, editor.TextArea.TextView.LineTransformers.OfType<SqlColorizer>().Single());

            var text = editor.Text;
            var dark = editor.ActualThemeVariant == ThemeVariant.Dark;
            Assert.Equal(dark, editor.Colors.Dark);
            Assert.Same(SqlColors.Brush(SqlClass.Keyword, dark), BrushAt(editor, text.IndexOf("SELECT", StringComparison.Ordinal)));
            Assert.Same(SqlColors.Brush(SqlClass.Function, dark), BrushAt(editor, text.IndexOf("GETDATE", StringComparison.Ordinal)));
            Assert.Same(SqlColors.Brush(SqlClass.SystemObject, dark), BrushAt(editor, text.IndexOf("objects", StringComparison.Ordinal)));
            Assert.Same(SqlColors.Brush(SqlClass.Variable, dark), BrushAt(editor, text.IndexOf("@id", StringComparison.Ordinal)));
            Assert.Same(SqlColors.Brush(SqlClass.Comment, dark), BrushAt(editor, text.IndexOf("done", StringComparison.Ordinal)));
            // A column called "name" keeps the colour of plain text.
            var plain = BrushAt(editor, text.IndexOf("name", StringComparison.Ordinal));
            Assert.NotSame(SqlColors.Brush(SqlClass.Keyword, dark), plain);
            Assert.Same(plain, BrushAt(editor, text.IndexOf("id =", StringComparison.Ordinal)));
        }

        [AvaloniaFact]
        public void The_colours_follow_the_theme()
        {
            var editor = Editor("SELECT 'a'", out var window);
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            Assert.True(editor.Colors.Dark);
            Assert.Same(SqlColors.Brush(SqlClass.Keyword, true), BrushAt(editor, 0));
            Assert.Same(SqlColors.Brush(SqlClass.String, true), BrushAt(editor, 8));

            window.RequestedThemeVariant = ThemeVariant.Light;
            Dispatcher.UIThread.RunJobs();
            Assert.False(editor.Colors.Dark);
            Assert.Same(SqlColors.Brush(SqlClass.Keyword, false), BrushAt(editor, 0));
            Assert.NotSame(SqlColors.Brush(SqlClass.Keyword, true), SqlColors.Brush(SqlClass.Keyword, false));
        }

        [AvaloniaFact]
        public void A_comment_or_a_string_left_open_colours_the_lines_below_and_closing_it_gives_them_back()
        {
            var editor = Editor("SELECT 1\nSELECT 2\nSELECT 3");
            Drawn(editor);
            Assert.Equal("SELECT=Keyword 3=Number", Classes(editor, 3));

            editor.Document.Insert(0, "/* ");
            Assert.Equal("SELECT 2=Comment", Classes(editor, 2));
            Assert.Equal("SELECT 3=Comment", Classes(editor, 3));
            Assert.Same(SqlColors.Brush(SqlClass.Comment, editor.Colors.Dark), BrushAt(editor, editor.Text.IndexOf("SELECT 3", StringComparison.Ordinal)));

            editor.Document.Insert(editor.Document.GetLineByNumber(2).EndOffset, " */");
            Assert.Equal("SELECT 2 */=Comment", Classes(editor, 2));
            Assert.Equal("SELECT=Keyword 3=Number", Classes(editor, 3));
            Assert.Same(SqlColors.Brush(SqlClass.Keyword, editor.Colors.Dark), BrushAt(editor, editor.Text.IndexOf("SELECT 3", StringComparison.Ordinal)));

            editor.Document.Insert(editor.Document.TextLength, "\nPRINT 'open\nstill' + 'x'");
            Assert.Equal("still'=String +=Operator 'x'=String", Classes(editor, 5));

            // Lines put in and taken out above move the states with them.
            editor.Document.Insert(0, "-- first\n/* a\nb */\n");
            Assert.Equal("b */=Comment", Classes(editor, 3));
            Assert.Equal("SELECT 2 */=Comment", Classes(editor, 5));
            Assert.Equal("still'=String +=Operator 'x'=String", Classes(editor, 8));
            editor.Document.Remove(0, editor.Document.GetLineByNumber(4).Offset);
            Assert.Equal("SELECT 2 */=Comment", Classes(editor, 2));
            Assert.Equal("SELECT=Keyword 3=Number", Classes(editor, 3));

            editor.Text = "";
            Assert.Equal(SqlClassifier.Code, editor.Colors.StateAt(0));
            editor.Text = "/* x";
            Assert.Equal(1, editor.Colors.StateAt(1));
        }

        [AvaloniaFact]
        public void Plain_text_is_left_uncoloured()
        {
            var editor = Editor("SELECT 'a' /* open\n{ \"select\": 1 }");
            var keyword = SqlColors.Brush(SqlClass.Keyword, editor.Colors.Dark);
            Assert.Same(keyword, BrushAt(editor, 0));

            editor.PlainText = true;
            Assert.False(editor.Colors.Enabled);
            var plain = BrushAt(editor, 0);
            Assert.NotSame(keyword, plain);
            Assert.Same(plain, BrushAt(editor, 8));
            Assert.Same(plain, BrushAt(editor, editor.Text.Length - 3));
            // Nothing is worked out for it while it is edited either.
            editor.Document.Insert(0, "/* ");
            editor.Document.Insert(editor.Document.TextLength, "\nmore");
            Drawn(editor);
            Assert.Equal(1, editor.Colors.KnownLines);

            editor.PlainText = false;
            Assert.Same(SqlColors.Brush(SqlClass.Comment, editor.Colors.Dark), BrushAt(editor, editor.Text.Length - 2));
        }

        [AvaloniaFact]
        public void Folded_text_and_undo_do_not_trouble_it()
        {
            var editor = Editor("BEGIN\n    SELECT 1 /* a\n    b */\nEND\nSELECT 'x'");
            var foldings = (AvaloniaEdit.Folding.FoldingManager)((IServiceProvider)editor.TextArea.TextView).GetService(typeof(AvaloniaEdit.Folding.FoldingManager));
            Assert.NotNull(foldings);
            // From the end of BEGIN into the middle of the line the comment ends on: what is left of that line is code.
            var fold = foldings.CreateFolding(5, editor.Text.IndexOf("b */", StringComparison.Ordinal) + 1);
            fold.IsFolded = true;
            var view = Drawn(editor);
            Assert.Equal(3, view.VisualLines.Count);
            Assert.Same(SqlColors.Brush(SqlClass.Keyword, editor.Colors.Dark), BrushAt(editor, 0));
            fold.IsFolded = false;
            editor.Document.Insert(0, "/*");
            Drawn(editor);
            editor.Undo();
            Drawn(editor);
            Assert.Equal("SELECT=Keyword 'x'=String", Classes(editor, 5));
            Assert.Same(SqlColors.Brush(SqlClass.String, editor.Colors.Dark), BrushAt(editor, editor.Text.Length - 2));
        }

        [AvaloniaFact]
        public void A_large_script_stays_quick_to_open_scroll_and_edit()
        {
            var sb = new StringBuilder();
            for (var i = 0; i < 2500; i++)
            {
                sb.Append("-- Procedure ").Append(i).Append('\n');
                sb.Append("CREATE OR ALTER PROCEDURE dbo.LoadOrders_").Append(i).Append(" @CustomerId int, @Total money OUTPUT\nAS\nBEGIN\n    SET NOCOUNT ON;\n");
                sb.Append("    /* Step ").Append(i).Append("\n       a comment over\n       three lines */\n");
                sb.Append("    DECLARE @msg nvarchar(200) = N'Customer ' + CAST(@CustomerId AS nvarchar(10));\n    BEGIN TRY\n");
                sb.Append("        SELECT o.OrderId, c.[Customer Name], SUM(l.Quantity * l.UnitPrice) AS Total, COUNT(*) AS Lines\n");
                sb.Append("        FROM dbo.Orders AS o\n        INNER JOIN dbo.Customers AS c ON c.CustomerId = o.CustomerId\n");
                sb.Append("        LEFT JOIN dbo.OrderLines AS l ON l.OrderId = o.OrderId\n");
                sb.Append("        WHERE o.CustomerId = @CustomerId AND o.OrderDate >= ISNULL(@From, '19000101') AND o.Status IN (1, 2, 0x1F)\n");
                sb.Append("        GROUP BY o.OrderId, c.[Customer Name]\n        ORDER BY o.OrderId DESC OFFSET 0 ROWS FETCH NEXT 50 ROWS ONLY;\n");
                sb.Append("    END TRY\n    BEGIN CATCH\n        THROW;\n    END CATCH\nEND\nGO\n");
            }
            var script = sb.ToString();

            var editor = Editor("SELECT 1 /* warm */ + 'up'");
            Drawn(editor);
            var colors = editor.Colors;
            var view = editor.TextArea.TextView;

            var watch = Stopwatch.StartNew();
            editor.Text = script;
            var load = watch.Elapsed.TotalMilliseconds;
            var lines = editor.Document.LineCount;
            Assert.True(lines > 50000, lines.ToString());

            watch.Restart();
            Drawn(editor);
            var firstPaint = watch.Elapsed.TotalMilliseconds;
            // Opening a script works out the lines on screen, not the 50,000 below them.
            Assert.True(colors.KnownLines < 500, colors.KnownLines.ToString());

            // Typing at the top: one line is looked at again, and nothing below is scanned.
            editor.Document.Insert(7, "x");
            var known = colors.KnownLines;
            watch.Restart();
            for (var i = 0; i < 100; i++)
            {
                editor.Document.Insert(7, "x");
                view.EnsureVisualLines();
            }
            var typeTop = watch.Elapsed.TotalMilliseconds / 100;
            Assert.True(colors.KnownLines <= known, $"{colors.KnownLines} > {known}");

            // The worst jump: to the end, which needs the state of every line once.
            watch.Restart();
            editor.ScrollToLine(lines);
            editor.CaretOffset = editor.Document.TextLength;
            Drawn(editor);
            var jump = watch.Elapsed.TotalMilliseconds;
            Assert.True(colors.KnownLines >= lines - 100, colors.KnownLines.ToString());

            // Typing at the end, and in the middle with the end on screen.
            watch.Restart();
            for (var i = 0; i < 100; i++)
            {
                editor.Document.Insert(editor.Document.TextLength, "x");
                view.EnsureVisualLines();
            }
            var typeEnd = watch.Elapsed.TotalMilliseconds / 100;

            var middle = editor.Document.GetLineByNumber(lines / 2).Offset;
            watch.Restart();
            editor.Document.Insert(middle, "x");
            view.EnsureVisualLines();
            var typeMiddle = watch.Elapsed.TotalMilliseconds;
            Assert.True(colors.KnownLines <= lines / 2 + 2, colors.KnownLines.ToString());

            // Opening a comment at the very top while looking at the end: everything below changes.
            watch.Restart();
            editor.Document.Insert(0, "/*");
            Drawn(editor);
            var openComment = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(SqlClass.Comment, colors.SpansOf(editor.Document.LineCount - 5).Single().Class);

            TestContext.Current.TestOutputHelper?.WriteLine(
                $"Colouring {lines} lines ({script.Length / 1024} KB): load {load:F1} ms, first paint {firstPaint:F1} ms, key at top {typeTop:F2} ms, " +
                $"jump to end {jump:F1} ms, key at end {typeEnd:F2} ms, key in the middle {typeMiddle:F2} ms, open a comment at the top {openComment:F1} ms");

            // Generous: these are there to catch a return to work that grows with the script on every key.
            Assert.True(typeTop < 150, $"a key at the top took {typeTop:F1} ms");
            Assert.True(typeEnd < 150, $"a key at the end took {typeEnd:F1} ms");
            // A quarter of a second on a quiet machine, and now and then 3 to 12 s on one whose cores are all taken
            // several times over: the limit is for work that has grown with the script, not for a busy machine.
            Assert.True(jump < 30000, $"the jump to the end took {jump:F0} ms");
        }
    }
}
