using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Highlighting;
using SqlSense.Core.Analysis;
using SqlSense.Core.Completion;
using SqlSense.Core.Folding;
using SqlSense.Core.Formatting;
using SqlSense.Core.Schema;
using SqlSense.Diagnostics;
using SqlSense.Settings;
using CoreItem = SqlSense.Core.Completion.CompletionItem;
using CoreKind = SqlSense.Core.Completion.CompletionItemKind;

namespace SqlSense.App.Editor
{
    /// <summary>
    /// The T-SQL editor: AvaloniaEdit driven by the SqlSense engine. The engine ranks the suggestions (the list's own
    /// filtering is off and the list is rebuilt on every change), exactly as in SSMS and the language server.
    /// </summary>
    internal sealed class SqlEditor : TextEditor
    {
        private const int MaxItems = 300;

        private readonly AppState _state;
        private readonly Func<int, DatabaseSchema> _schemaAt;
        private readonly FoldingManager _foldings;
        private readonly DispatcherTimer _foldTimer;
        private CompletionWindow _list;
        private bool _refreshQueued;

        protected override Type StyleKeyOverride => typeof(TextEditor);

        /// <param name="schemaAt">The cached metadata for a caret position, or null while none is loaded. Never blocks.</param>
        public SqlEditor(AppState state, Func<int, DatabaseSchema> schemaAt)
        {
            _state = state;
            _schemaAt = schemaAt;

            FontFamily = new FontFamily("Cascadia Code,JetBrains Mono,DejaVu Sans Mono,Consolas,Menlo,monospace");
            FontSize = 13.5;
            ShowLineNumbers = true;
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
            Options.IndentationSize = 4;
            Options.ConvertTabsToSpaces = true;
            Options.HighlightCurrentLine = true;
            Options.EnableHyperlinks = false;
            Options.EnableEmailHyperlinks = false;
            SyntaxHighlighting = HighlightingManager.Instance.GetDefinition("TSQL");
            ApplyTheme();
            ActualThemeVariantChanged += (s, e) => ApplyTheme();

            _foldings = FoldingManager.Install(TextArea);
            _foldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _foldTimer.Tick += (s, e) =>
            {
                _foldTimer.Stop();
                UpdateFoldings();
            };

            TextArea.TextEntered += OnTextEntered;
            TextChanged += (s, e) =>
            {
                _foldTimer.Stop();
                _foldTimer.Start();
                if (_list != null) QueueRefresh();
            };
            AddHandler(KeyDownEvent, OnPreviewKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            PointerHover += OnHover;
            PointerHoverStopped += (s, e) => ToolTip.SetIsOpen(this, false);
        }

        /// <summary>
        /// The editor's built-in T-SQL colours are made for a white page; these follow the system's light or dark theme.
        /// </summary>
        private void ApplyTheme()
        {
            var definition = SyntaxHighlighting;
            if (definition == null) return;
            var dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
            foreach (var color in definition.NamedHighlightingColors)
            {
                var value = color.Name == "Comment" ? (dark ? "#6A9955" : "#008000")
                    : color.Name == "Char" ? (dark ? "#CE9178" : "#A31515")
                    : color.Name == "Keywords" ? (dark ? "#569CD6" : "#0000FF")
                    : null;
                if (value == null) continue;
                color.Foreground = new SimpleHighlightingBrush(Color.Parse(value));
                color.FontWeight = FontWeight.Normal;
            }
            TextArea.TextView.Redraw();
        }

        /// <summary>Raised when the editor wants a status line shown (a formatter refusal, for example).</summary>
        public event Action<string> Status;

        public string SelectedOrAllText => SelectionLength > 0 ? SelectedText : Text;

        // ------------------------------------------------------------------ suggestions

        private void OnTextEntered(object sender, TextInputEventArgs e)
        {
            if (_list != null || string.IsNullOrEmpty(e.Text) || !SqlSenseSettings.Current.Enabled) return;
            if (CompletionTrigger.ShouldTrigger(Text, CaretOffset, e.Text[e.Text.Length - 1])) ShowSuggestions(false);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space && e.KeyModifiers == KeyModifiers.Control)
            {
                ShowSuggestions(true);
                e.Handled = true;
            }
        }

        private void QueueRefresh()
        {
            if (_refreshQueued) return;
            _refreshQueued = true;
            // After the list's own reaction to the caret move, so the engine's first item stays selected.
            Dispatcher.UIThread.Post(() =>
            {
                _refreshQueued = false;
                if (_list != null) ShowSuggestions(false);
            }, DispatcherPriority.Input);
        }

        /// <summary>Opens the list at the caret, or refills the open one. <paramref name="forced"/>: Ctrl+Space.</summary>
        public void ShowSuggestions(bool forced)
        {
            var settings = SqlSenseSettings.Current;
            if (!settings.Enabled) return;
            var text = Text;
            var caret = Math.Min(CaretOffset, text.Length);
            CompletionResult result;
            try
            {
                var engine = new CompletionEngine(settings.Completion, _state.Snippets)
                {
                    NewLine = LineBreakOf(text),
                    History = _state.History,
                    Format = settings.Format,
                };
                result = engine.GetCompletions(text, caret, _schemaAt(caret));
            }
            catch (Exception ex)
            {
                // A suggestion must never take the editor down with it.
                Log.Error("Suggestions failed", ex);
                CloseList();
                return;
            }
            if (result.Items.Count == 0)
            {
                CloseList();
                return;
            }

            var start = Math.Min(result.Context.PrefixStart, caret);
            if (_list == null)
            {
                _list = new CompletionWindow(TextArea) { CloseWhenCaretAtBeginning = false, MinWidth = 380 };
                _list.CompletionList.IsFiltering = false;
                _list.Closed += (s, e) => _list = null;
            }
            try
            {
                var data = _list.CompletionList.CompletionData;
                // CompletionData is a plain list: the list box doesn't see it change. Refilled under its feet it keeps
                // showing the old rows, and a selection past the new end throws. So it is detached while it changes.
                var box = _list.CompletionList.ListBox;
                if (box != null) box.ItemsSource = null;
                data.Clear();
                var count = Math.Min(result.Items.Count, MaxItems);
                for (var i = 0; i < count; i++) data.Add(new Suggestion(this, result.Items[i], count - i));
                if (box != null) box.ItemsSource = data;
                _list.StartOffset = start;
                _list.EndOffset = caret;
                if (!_list.IsOpen) _list.Show();
                _list.CompletionList.SelectedItem = data[0];
            }
            catch (Exception ex)
            {
                Log.Error("Showing suggestions failed", ex);
                CloseList();
            }
        }

        /// <summary>Moves the list's selection, as the arrow keys do.</summary>
        internal void SelectSuggestion(int index) => _list.CompletionList.SelectedItem = _list.CompletionList.CompletionData[index];

        private void CloseList() => _list?.Close();

        /// <summary>The script's line break: CRLF when it uses any, else LF.</summary>
        private static string LineBreakOf(string text) => text.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : "\n";

        internal IList<ICompletionData> OpenSuggestions => _list?.CompletionList.CompletionData;
        internal Control SuggestionList => _list?.CompletionList;

        /// <summary>The rows the open list actually shows (not just the data behind it); null while it has no list box yet.</summary>
        internal IReadOnlyList<string> ShownSuggestions =>
            _list?.CompletionList.ListBox?.Items.OfType<ICompletionData>().Select(i => i.Text).ToList();

        /// <summary>Inserts the selected suggestion, as Tab or Enter does.</summary>
        internal void AcceptSelected() => _list?.CompletionList.RequestInsertion(EventArgs.Empty);

        private void Accept(CoreItem item, ISegment segment)
        {
            var document = Document;
            var start = segment.Offset;
            var end = segment.EndOffset;
            var typed = document.GetText(start, end - start);
            // "[Cu|]": the bracket the editor closed is replaced too, so the result is [Customers] and not [Customers]].
            if (typed.StartsWith("[", StringComparison.Ordinal) && typed.IndexOf(']') < 0 && end < document.TextLength && document.GetCharAt(end) == ']')
                end++;
            var insert = item.InsertText ?? item.DisplayText;
            document.Replace(start, end - start, insert);
            CaretOffset = item.CaretOffset >= 0 && item.CaretOffset <= insert.Length ? start + item.CaretOffset : start + insert.Length;
            _state.History.Record(item);
        }

        private sealed class Suggestion : ICompletionData
        {
            private readonly SqlEditor _editor;
            private readonly CoreItem _item;
            private Control _content;

            public Suggestion(SqlEditor editor, CoreItem item, double priority)
            {
                _editor = editor;
                _item = item;
                Priority = priority;
            }

            public IImage Image => null;
            public string Text => _item.DisplayText;
            public double Priority { get; }
            public object Description => string.IsNullOrEmpty(_item.Description) ? null : _item.Description;

            // Built only for the rows the list actually shows.
            public object Content => _content ??= Build();

            private Control Build()
            {
                var row = new DockPanel { LastChildFill = true };
                var kind = new TextBlock
                {
                    Text = KindLabel(_item.Kind),
                    Opacity = 0.55,
                    FontSize = 11,
                    Margin = new Thickness(16, 0, 2, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                DockPanel.SetDock(kind, Dock.Right);
                row.Children.Add(kind);
                row.Children.Add(new TextBlock { Text = FirstLine(_item.DisplayText), TextTrimming = TextTrimming.CharacterEllipsis });
                return row;
            }

            public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
                _editor.Accept(_item, completionSegment);

            private static string FirstLine(string text)
            {
                var i = text.IndexOf('\n');
                return i < 0 ? text : text.Substring(0, i).TrimEnd('\r') + " …";
            }

            private static string KindLabel(CoreKind kind)
            {
                switch (kind)
                {
                    case CoreKind.JoinCondition: return "join";
                    case CoreKind.TableFunction: return "table function";
                    case CoreKind.ScalarFunction: return "function";
                    case CoreKind.LocalTable: return "local table";
                    case CoreKind.DataType: return "type";
                    default: return kind.ToString().ToLowerInvariant();
                }
            }
        }

        // ------------------------------------------------------------------ format

        /// <summary>Formats the selection (whole lines), or the whole script. One undo step.</summary>
        public void Format()
        {
            var settings = SqlSenseSettings.Current;
            var document = Document;
            int start = 0, end = document.TextLength;
            var baseIndent = "";
            if (SelectionLength > 0)
            {
                var first = document.GetLineByOffset(SelectionStart);
                var last = document.GetLineByOffset(Math.Max(SelectionStart, SelectionStart + SelectionLength - 1));
                start = first.Offset;
                end = last.EndOffset;
                baseIndent = ScriptText.LineIndent(document.Text, start).Replace("\t", new string(' ', settings.Format.IndentSize));
            }
            var original = document.GetText(start, end - start);
            if (original.Trim().Length == 0) return;

            var schema = settings.Format.UseObjectDefinitionCase ? _schemaAt(start) : null;
            FormatResult result;
            try
            {
                result = new SqlFormatter(settings.Format, schema).Format(original, baseIndent);
            }
            catch (Exception ex)
            {
                Log.Error("Format failed", ex);
                Status?.Invoke("Format failed: " + ex.Message);
                return;
            }
            if (!result.Success)
            {
                Status?.Invoke("Not formatted: " + result.Error);
                return;
            }
            // In the script's own line breaks, whatever the formatter wrote: a CRLF file stays CRLF, an LF file LF.
            var formatted = result.Text.Replace("\r\n", "\n");
            if (LineBreakOf(document.Text) == "\r\n") formatted = formatted.Replace("\n", "\r\n");
            if (formatted == original)
            {
                Status?.Invoke("Already formatted.");
                return;
            }
            var caretLine = TextArea.Caret.Line;
            document.Replace(start, end - start, formatted);
            TextArea.Caret.Line = Math.Min(caretLine, document.LineCount);
            TextArea.Caret.BringCaretToView();
            Status?.Invoke("Formatted.");
        }

        // ------------------------------------------------------------------ folding

        private void UpdateFoldings()
        {
            var settings = SqlSenseSettings.Current;
            var text = Text;
            var foldings = new List<NewFolding>();
            if (settings.Enabled && settings.Folding)
            {
                try
                {
                    foreach (var region in FoldingAnalyzer.GetRegions(text, settings.FoldStatements))
                    {
                        if (region.End > text.Length || region.End <= region.Start) continue;
                        // Fold from the end of the header line, so the header stays readable.
                        var line = Document.GetLineByOffset(region.Start);
                        if (Document.GetLineByOffset(region.End - 1).LineNumber == line.LineNumber) continue;
                        foldings.Add(new NewFolding(line.EndOffset, region.End) { Name = " …" });
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("Folding failed", ex);
                }
            }
            // One fold per header line (the widest), in document order, as the manager requires.
            var unique = foldings.GroupBy(f => f.StartOffset).Select(g => g.OrderByDescending(f => f.EndOffset).First()).OrderBy(f => f.StartOffset);
            _foldings.UpdateFoldings(unique, -1);
        }

        // ------------------------------------------------------------------ hover

        private void OnHover(object sender, PointerEventArgs e)
        {
            var settings = SqlSenseSettings.Current;
            if (!settings.Enabled || !settings.QuickInfo) return;
            var position = GetPositionFromPoint(e.GetPosition(this));
            if (position == null) return;
            var offset = Document.GetOffset(position.Value.Location);
            QuickInfo info;
            try
            {
                info = QuickInfoProvider.Get(Text, offset, _schemaAt(offset));
            }
            catch (Exception ex)
            {
                Log.Error("Quick info failed", ex);
                return;
            }
            if (info == null) return;

            var panel = new StackPanel { Spacing = 4 };
            panel.Children.Add(new TextBlock { Text = info.Title, FontWeight = FontWeight.SemiBold });
            if (info.Lines.Count > 0)
                panel.Children.Add(new TextBlock { Text = string.Join("\n", info.Lines.Take(40)), FontFamily = FontFamily, FontSize = 12 });
            ToolTip.SetTip(this, panel);
            ToolTip.SetIsOpen(this, true);
            e.Handled = true;
        }
    }
}
