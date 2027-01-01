using SqlSense.Data.Connections;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using SqlSense.Core.Analysis;
using SqlSense.Core.Completion;
using SqlSense.Core.Folding;
using SqlSense.Core.Formatting;
using SqlSense.Core.Schema;
using SqlSense.Diagnostics;
using SqlSense.LanguageServer.Connections;
using SqlSense.LanguageServer.Documents;
using SqlSense.Schema;
using SqlSense.Settings;
using CoreItem = SqlSense.Core.Completion.CompletionItem;
using CoreKind = SqlSense.Core.Completion.CompletionItemKind;

namespace SqlSense.LanguageServer
{
    internal sealed partial class Server
    {
        /// <summary>
        /// Most items sent for one request. The list is marked incomplete, so the client asks again on every
        /// keystroke and the cut-off never hides a match once something is typed.
        /// </summary>
        internal const int MaxItems = 1500;

        // ------------------------------------------------------------------ completion

        private JsonNode Completion(JsonNode p)
        {
            var settings = SqlSenseSettings.Current;
            var doc = DocumentOf(p);
            if (!settings.Enabled || doc == null) return null;
            var caret = Offset(doc, p["position"]);
            var text = doc.Text;

            var names = ConnectionNames(doc, caret);
            if (names != null) return names;

            // Typed characters the editor asks about (triggerKind 2): only where a list helps, as in SSMS.
            var context = p["context"];
            var typed = (string)context?["triggerCharacter"];
            if ((int?)context?["triggerKind"] == 2 && !string.IsNullOrEmpty(typed) && !CompletionTrigger.ShouldTrigger(text, caret, typed[0]))
                return EmptyList();

            var schema = SchemaFor(doc, caret, out var connection);
            var engine = new CompletionEngine(settings.Completion, Snippets(settings))
            {
                NewLine = doc.NewLine,
                History = _history,
                Format = settings.Format,
            };
            var result = engine.GetCompletions(text, caret, schema);
            Log.Trace($"completion kind={result.Context.Kind} prefix='{result.Context.Prefix}' caret={caret} " +
                      $"schema={(schema == null ? "null" : schema.DatabaseName + "/" + schema.Objects.Count + " objects")} items={result.Items.Count}");
            if (result.Items.Count == 0) return EmptyList();

            var start = Math.Min(result.Context.PrefixStart, caret);
            var prefix = text.Substring(start, caret - start);
            // "[Cu|]": the bracket the editor closed is replaced too, so the result is [Customers] and not [Customers]].
            var end = prefix.StartsWith("[", StringComparison.Ordinal) && prefix.IndexOf(']') < 0 && caret < text.Length && text[caret] == ']'
                ? caret + 1
                : caret;
            var range = Range(doc, start, end);

            var items = new JsonArray();
            var count = Math.Min(result.Items.Count, MaxItems);
            for (var i = 0; i < count; i++)
                items.Add(ToProtocol(result.Items[i], i, doc, start, prefix, range));

            return new JsonObject { ["isIncomplete"] = true, ["items"] = items };
        }

        private static JsonObject EmptyList() => new JsonObject { ["isIncomplete"] = false, ["items"] = new JsonArray() };

        private JsonObject ToProtocol(CoreItem item, int index, Document doc, int start, string prefix, JsonObject range)
        {
            var insert = item.InsertText ?? item.DisplayText;
            var asSnippet = _clientSnippets && item.CaretOffset >= 0 && item.CaretOffset < insert.Length;
            var json = new JsonObject
            {
                ["label"] = item.DisplayText,
                ["kind"] = ProtocolKind(item.Kind),
                // The server has already matched and ranked (prefix, then initials, then substring): the filter text
                // starts with what was typed so every item passes the client's own filter with the same score, and
                // the sort text keeps the order.
                ["sortText"] = index.ToString("D5"),
                ["filterText"] = prefix.Length == 0 ? item.DisplayText : prefix + " " + item.DisplayText,
                ["insertTextFormat"] = asSnippet ? 2 : 1,
                ["insertTextMode"] = 1, // as is: generated code carries its own indentation
                ["textEdit"] = new JsonObject
                {
                    ["range"] = range.DeepClone(),
                    ["newText"] = asSnippet
                        ? EscapeSnippet(insert.Substring(0, item.CaretOffset)) + "$0" + EscapeSnippet(insert.Substring(item.CaretOffset))
                        : insert,
                },
            };
            if (index == 0) json["preselect"] = true;

            var description = item.Description ?? string.Empty;
            if (description.Length > 0)
            {
                var firstLine = description.Split('\n')[0].TrimEnd('\r');
                json["detail"] = firstLine.Length > 90 ? firstLine.Substring(0, 90) + "…" : firstLine;
                if (firstLine.Length != description.Length || firstLine.Length > 90)
                    json["documentation"] = new JsonObject { ["kind"] = "plaintext", ["value"] = description };
            }

            // Punctuation commits a suggestion once something is typed, then is typed as usual; a dot only after a
            // name that can be qualified further ("sys." must stay "sys", not become a table that starts with it).
            if (prefix.Length > 0 && item.Kind != CoreKind.Snippet && item.Kind != CoreKind.JoinCondition)
            {
                var commit = new JsonArray(",", ")", ";", "=");
                if (insert.IndexOf('(') < 0) commit.Add("(");
                if (CompletionMatcher.CommitsOnDot(item, prefix)) commit.Add(".");
                json["commitCharacters"] = commit;
            }

            var accepted = new JsonObject { ["uri"] = doc.Uri, ["kind"] = (int)item.Kind, ["label"] = item.DisplayText };
            if (item.ScriptRequest != null && item.ScriptRequest.StatementStart >= 0 && item.ScriptRequest.StatementStart < start)
            {
                var from = item.ScriptRequest.StatementStart;
                accepted["script"] = new JsonObject
                {
                    ["schema"] = item.ScriptRequest.Object.Schema,
                    ["name"] = item.ScriptRequest.Object.Name,
                    ["verb"] = item.ScriptRequest.Verb,
                    ["start"] = from,
                    // What the statement reads right after the pick; the script replaces exactly this, or nothing.
                    ["expected"] = doc.Text.Substring(from, start - from) + insert,
                };
            }
            json["command"] = new JsonObject { ["title"] = "SqlSense", ["command"] = AcceptedCommand, ["arguments"] = new JsonArray(accepted) };
            return json;
        }

        private static string EscapeSnippet(string text) =>
            text.Replace("\\", "\\\\").Replace("$", "\\$").Replace("}", "\\}");

        private static int ProtocolKind(CoreKind kind)
        {
            switch (kind)
            {
                case CoreKind.Keyword: return 14;        // Keyword
                case CoreKind.Snippet: return 15;        // Snippet
                case CoreKind.JoinCondition: return 24;  // Operator
                case CoreKind.Column: return 5;          // Field
                case CoreKind.Alias: return 18;          // Reference
                case CoreKind.Table: return 22;          // Struct
                case CoreKind.LocalTable: return 22;
                case CoreKind.View: return 8;            // Interface
                case CoreKind.Synonym: return 18;
                case CoreKind.TableFunction: return 3;   // Function
                case CoreKind.ScalarFunction: return 3;
                case CoreKind.Function: return 3;
                case CoreKind.Procedure: return 2;       // Method
                case CoreKind.Trigger: return 23;        // Event
                case CoreKind.Schema: return 9;          // Module
                case CoreKind.Database: return 19;       // Folder
                case CoreKind.Server: return 19;
                case CoreKind.Variable: return 6;        // Variable
                case CoreKind.DataType: return 25;       // TypeParameter
                case CoreKind.User: return 7;            // Class
                case CoreKind.Login: return 7;
                case CoreKind.Role: return 13;           // Enum
                case CoreKind.File: return 17;           // File
                case CoreKind.Index: return 10;          // Property
                default: return 1;                       // Text
            }
        }

        // ------------------------------------------------------------------ picking a connection in the file

        private static readonly Regex DirectiveBeforeCaret = new Regex(@"^[ \t]*--[ \t]*sqlsense:[ \t]*(?<name>\S*)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>After "-- sqlsense: " in the file's first lines: the known connection names. Null anywhere else.</summary>
        private JsonNode ConnectionNames(Document doc, int caret)
        {
            if (caret > 2000) return null;
            var lineStart = doc.LineStart(doc.LineAt(caret));
            var typed = DirectiveBeforeCaret.Match(doc.Text.Substring(lineStart, caret - lineStart));
            if (!typed.Success) return null;

            var all = KnownConnections(out var defaultName);
            var start = lineStart + typed.Groups["name"].Index;
            var end = caret;
            while (end < doc.Text.Length && !char.IsWhiteSpace(doc.Text[end])) end++;
            var items = new JsonArray();
            foreach (var pair in all.OrderBy(c => !string.Equals(c.Key, defaultName, StringComparison.OrdinalIgnoreCase)).ThenBy(c => c.Key, StringComparer.OrdinalIgnoreCase))
            {
                var isDefault = string.Equals(pair.Key, defaultName, StringComparison.OrdinalIgnoreCase);
                items.Add(new JsonObject
                {
                    ["label"] = pair.Key,
                    ["kind"] = 21, // Constant
                    ["detail"] = ConnectionCli.Describe(Configured(pair.Value)) + (isDefault ? "  (default)" : ""),
                    ["sortText"] = items.Count.ToString("D5"),
                    ["filterText"] = pair.Key,
                    ["textEdit"] = Edit(doc, start, end, pair.Key),
                });
            }
            return new JsonObject { ["isIncomplete"] = false, ["items"] = items };
        }

        private SsmsConnectionInfo Configured(string connectionString) =>
            _configured.GetOrAdd(connectionString, cs => SsmsConnectionInfo.FromConnectionString(cs, null));

        /// <summary>
        /// On the file's first line or its "-- sqlsense:" line: one action per other known connection, which writes
        /// (or rewrites) that line. This is how a connection is switched without leaving the editor.
        /// </summary>
        private void AddConnectionActions(Document doc, int caret, JsonArray result)
        {
            var all = KnownConnections(out var defaultName);
            if (all.Count == 0) return;
            var directive = DirectiveOf(doc);
            var caretLine = doc.LineAt(caret);
            if (caretLine != 0 && !(directive.Success && doc.LineAt(directive.Index) == caretLine)) return;

            var current = directive.Success ? directive.Groups["name"].Value : defaultName;
            foreach (var name in all.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(name, current, StringComparison.OrdinalIgnoreCase)) continue;
                var name1 = directive.Groups["name"];
                var edit = directive.Success
                    ? Edit(doc, name1.Index, name1.Index + name1.Length, name)
                    : Edit(doc, 0, 0, "-- sqlsense: " + name + doc.NewLine);
                result.Add(new JsonObject
                {
                    ["title"] = $"SqlSense: use connection '{name}' for this file ({ConnectionCli.Describe(Configured(all[name]))})",
                    ["kind"] = "refactor.rewrite",
                    ["edit"] = new JsonObject { ["changes"] = new JsonObject { [doc.Uri] = new JsonArray(edit) } },
                });
            }
        }

        /// <summary>Hovering the "-- sqlsense: name" line: where that connection goes and whether its metadata is loaded.</summary>
        private JsonNode ConnectionHover(Document doc, int position)
        {
            var directive = DirectiveOf(doc);
            if (!directive.Success || position < directive.Index || position > directive.Index + directive.Length) return null;
            var name = directive.Groups["name"].Value;
            var all = KnownConnections(out _);
            var markdown = new StringBuilder("**connection** `").Append(name.Replace("`", "'")).Append("`\n\n```text\n");
            if (!all.TryGetValue(name, out var connectionString))
            {
                markdown.Append("not found. Known: ").Append(all.Count == 0 ? "(none; add one with: sqlsense-ls connection add)" : string.Join(", ", all.Keys)).Append('\n');
            }
            else
            {
                var info = Configured(connectionString);
                markdown.Append(ConnectionCli.Describe(info)).Append('\n');
                if (info.Unsupported == null)
                {
                    var schema = SchemaFor(doc, position);
                    markdown.Append(schema == null || schema.ServerOnly
                        ? "metadata not loaded yet (see the language server log if this stays)"
                        : $"metadata loaded: {schema.Objects.Count:N0} objects in {schema.DatabaseName}").Append('\n');
                }
            }
            markdown.Append("```");
            return new JsonObject
            {
                ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = markdown.ToString() },
                ["range"] = Range(doc, directive.Index, directive.Index + directive.Length),
            };
        }

        // ------------------------------------------------------------------ commands

        private JsonNode ExecuteCommand(JsonNode p)
        {
            var arguments = p?["arguments"] as JsonArray;
            switch ((string)p?["command"])
            {
                case AcceptedCommand:
                {
                    var arg = arguments != null && arguments.Count > 0 ? arguments[0] : null;
                    var label = (string)arg?["label"];
                    if (label == null) return null;
                    _history.Record(new CoreItem(label, label, (CoreKind)((int?)arg["kind"] ?? 0)));
                    if (arg["script"] is JsonObject script) ScriptObject(_documents.Get((string)arg["uri"]), script);
                    return null;
                }
                case RefreshCommand:
                    SecretStore.Invalidate();
                    SchemaService.RefreshAll();
                    _configured.Clear();
                    _reported.Clear();
                    var uri = arguments != null && arguments.Count > 0 ? (string)arguments[0] : null;
                    var doc = _documents.Get(uri);
                    if (doc != null) SchemaService.Get(ConnectionFor(doc), ScriptText.DatabaseFromUse(doc.Text, doc.Text.Length));
                    return null;
                default:
                    return null;
            }
        }

        /// <summary>
        /// After an object was picked in "ALTER PROCEDURE |" (and FUNCTION/VIEW/TRIGGER) in an empty batch: loads its
        /// definition in the background and replaces the statement with it, CREATE turned into ALTER. The edit names
        /// the document version it was made for, so the client drops it if the user typed on meanwhile.
        /// </summary>
        private void ScriptObject(Document doc, JsonObject script)
        {
            var schemaName = (string)script["schema"];
            var name = (string)script["name"];
            var verb = (string)script["verb"] ?? "ALTER";
            var start = (int?)script["start"] ?? -1;
            var expected = (string)script["expected"];
            if (doc == null || name == null || string.IsNullOrEmpty(expected) || !_clientAppliesEdits) return;
            if (start < 0 || start + expected.Length > doc.Text.Length || string.CompareOrdinal(doc.Text, start, expected, 0, expected.Length) != 0)
            {
                Log.Info($"The text changed before {schemaName}.{name} could be scripted; its definition was not inserted.");
                return;
            }
            var end = start + expected.Length;
            var connection = ConnectionFor(doc);
            if (connection == null || connection.Unsupported != null) return;
            var database = ScriptText.DatabaseFromUse(doc.Text, end);

            var qualified = schemaName + "." + name;
            Task.Run(async () =>
            {
                try
                {
                    string definition;
                    try
                    {
                        // Built here, off the request thread: it may have to ask the keyring for the password.
                        definition = SchemaLoader.LoadDefinition(SchemaService.ConnectionStringFor(connection, database, out _), schemaName, name);
                    }
                    catch (Exception ex) when (ex is SqlException || ex is InvalidOperationException)
                    {
                        Log.Error("Scripting " + qualified, ex);
                        ShowMessage(2, $"couldn't read the definition of {qualified}: {ex.Message}");
                        return;
                    }
                    var text = ModuleScript.Build(definition, verb);
                    if (text == null)
                    {
                        ShowMessage(3, $"{qualified} has no readable definition (CLR, encrypted, or no VIEW DEFINITION permission).");
                        return;
                    }
                    var reply = await _rpc.Request("workspace/applyEdit", new JsonObject
                    {
                        ["label"] = $"Script {qualified} as {verb}",
                        ["edit"] = new JsonObject
                        {
                            ["documentChanges"] = new JsonArray(new JsonObject
                            {
                                ["textDocument"] = new JsonObject { ["uri"] = doc.Uri, ["version"] = doc.Version },
                                ["edits"] = new JsonArray(Edit(doc, start, end, text)),
                            }),
                        },
                    }).ConfigureAwait(false);
                    if ((bool?)reply?["applied"] != true)
                        Log.Info($"The text changed while {qualified} was loading; its definition was not inserted.");
                }
                catch (Exception ex)
                {
                    Log.Error("Scripting " + qualified, ex);
                }
            });
        }

        // ------------------------------------------------------------------ hover

        private JsonNode Hover(JsonNode p)
        {
            var settings = SqlSenseSettings.Current;
            var doc = DocumentOf(p);
            if (!settings.Enabled || !settings.QuickInfo || doc == null) return null;
            var position = Offset(doc, p["position"]);
            var connection = ConnectionHover(doc, position);
            if (connection != null) return connection;
            var info = QuickInfoProvider.Get(doc.Text, position, SchemaFor(doc, position));
            if (info == null) return null;

            var markdown = new StringBuilder();
            markdown.Append("**").Append(info.Kind).Append("** `").Append(info.Name.Replace("`", "'")).Append('`');
            if (info.Lines.Count > 0)
            {
                // Column lists and signatures are aligned plain text: a code block keeps them as written.
                markdown.Append("\n\n```text\n");
                foreach (var line in info.Lines) markdown.Append(line.Replace("```", "'''")).Append('\n');
                markdown.Append("```");
            }
            return new JsonObject
            {
                ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = markdown.ToString() },
                ["range"] = Range(doc, info.Start, info.Start + info.Length),
            };
        }

        // ------------------------------------------------------------------ formatting

        /// <summary>Formats the document, or the whole lines a range touches. Null (no edit) when the formatter declines.</summary>
        private JsonNode Format(JsonNode p, bool wholeDocument)
        {
            var settings = SqlSenseSettings.Current;
            var doc = DocumentOf(p);
            if (!settings.Enabled || doc == null) return null;
            var options = settings.Format.Clone();
            options.NewLine = doc.NewLine;

            int start = 0, end = doc.Text.Length;
            var baseIndent = string.Empty;
            if (!wholeDocument)
            {
                var from = Offset(doc, p["range"]?["start"]);
                var to = Math.Max(from, Offset(doc, p["range"]?["end"]));
                var firstLine = doc.LineAt(from);
                var lastLine = doc.LineAt(to);
                // A selection ending at column 0 doesn't include that line.
                if (to > from && to == doc.LineStart(lastLine)) lastLine--;
                start = doc.LineStart(firstLine);
                end = doc.LineEnd(Math.Max(firstLine, lastLine));
                var first = doc.Text.Substring(start, doc.LineEnd(firstLine) - start);
                baseIndent = first.Substring(0, first.Length - first.TrimStart(' ', '\t').Length).Replace("\t", new string(' ', options.IndentSize));
            }

            var original = doc.Text.Substring(start, end - start);
            // Only an already-cached schema: formatting never waits for the database.
            var schema = options.UseObjectDefinitionCase ? SchemaFor(doc, start) : null;
            var result = new SqlFormatter(options, schema).Format(original, baseIndent);
            if (!result.Success)
            {
                Log.Info("Format skipped: " + result.Error);
                ShowMessage(2, result.Error);
                return null;
            }
            return result.Text == original ? new JsonArray() : new JsonArray(Edit(doc, start, end, result.Text));
        }

        // ------------------------------------------------------------------ folding

        private JsonNode FoldingRanges(JsonNode p)
        {
            var settings = SqlSenseSettings.Current;
            var doc = DocumentOf(p);
            if (!settings.Enabled || !settings.Folding || doc == null) return new JsonArray();

            var ranges = new List<(int Start, int End, string Kind)>();
            foreach (var region in FoldingAnalyzer.GetRegions(doc.Text, settings.FoldStatements))
            {
                var startLine = doc.LineAt(region.Start);
                var endLine = doc.LineAt(Math.Max(region.Start, region.End - 1));
                // A closer on its own line (END, a closing parenthesis) stays visible under the folded header.
                if (region.Kind == FoldKind.Block || region.Kind == FoldKind.Parentheses)
                {
                    var closer = LastTokenStart(doc.Text, region.End);
                    if (doc.Text.Substring(doc.LineStart(endLine), Math.Max(0, closer - doc.LineStart(endLine))).Trim().Length == 0) endLine--;
                }
                if (endLine <= startLine) continue;
                ranges.Add((startLine, endLine, region.Kind == FoldKind.Comment ? "comment" : region.Kind == FoldKind.Region ? "region" : null));
            }

            var result = new JsonArray();
            // Editors keep one range per start line: the widest.
            foreach (var r in ranges.OrderBy(r => r.Start).ThenByDescending(r => r.End).GroupBy(r => r.Start).Select(g => g.First()))
            {
                var json = new JsonObject { ["startLine"] = r.Start, ["endLine"] = r.End };
                if (r.Kind != null) json["kind"] = r.Kind;
                result.Add(json);
            }
            return result;
        }

        /// <summary>Start of the word or symbol that ends at <paramref name="end"/>.</summary>
        private static int LastTokenStart(string text, int end)
        {
            var i = Math.Min(end, text.Length);
            if (i > 0 && !ContextAnalyzer.IsWordChar(text[i - 1])) return i - 1;
            while (i > 0 && ContextAnalyzer.IsWordChar(text[i - 1])) i--;
            return i;
        }

        // ------------------------------------------------------------------ INSERT column/value pairs

        private JsonNode DocumentHighlights(JsonNode p)
        {
            var settings = SqlSenseSettings.Current;
            var doc = DocumentOf(p);
            if (!settings.Enabled || !settings.HighlightInsertPairs || doc == null) return null;
            var pairs = InsertPairs.Find(doc.Text, Offset(doc, p["position"]));
            if (pairs.Count == 0) return null;
            var result = new JsonArray();
            foreach (var (start, length) in pairs)
                result.Add(new JsonObject { ["range"] = Range(doc, start, start + length), ["kind"] = 1 });
            return result;
        }

        // ------------------------------------------------------------------ SELECT * expansion

        private JsonNode CodeActions(JsonNode p)
        {
            var doc = DocumentOf(p);
            if (!SqlSenseSettings.Current.Enabled || doc == null) return new JsonArray();
            var result = new JsonArray();
            AddConnectionActions(doc, Offset(doc, p["range"]?["end"]), result);
            var edit = WildcardEdit(doc, Offset(doc, p["range"]?["end"]), searchLine: true);
            if (edit != null)
            {
                result.Add(new JsonObject
                {
                    ["title"] = "Expand * to the column list",
                    ["kind"] = "refactor.rewrite",
                    ["edit"] = new JsonObject { ["changes"] = new JsonObject { [doc.Uri] = new JsonArray(edit) } },
                });
            }
            return result;
        }

        /// <summary>sqlsense/expandWildcard { textDocument, position }: the edit for a * right before the position, or null (for a Tab key binding).</summary>
        private JsonNode ExpandWildcard(JsonNode p)
        {
            var settings = SqlSenseSettings.Current;
            var doc = DocumentOf(p);
            if (!settings.Enabled || !settings.TabExpandsWildcard || doc == null) return null;
            return WildcardEdit(doc, Offset(doc, p["position"]), searchLine: false);
        }

        private JsonObject WildcardEdit(Document doc, int caret, bool searchLine)
        {
            var text = doc.Text;
            var atStar = caret > 0 && caret <= text.Length && text[caret - 1] == '*';
            if (!atStar)
            {
                if (!searchLine) return null;
                // From the lightbulb: a * anywhere on the caret's line.
                var line = doc.LineAt(caret);
                var lineStart = doc.LineStart(line);
                var star = text.IndexOf('*', lineStart, doc.LineEnd(line) - lineStart);
                if (star < 0) return null;
                caret = star + 1;
            }
            var schema = SchemaFor(doc, caret);
            if (schema == null) return null;
            var edit = StarExpander.TryExpand(text, caret, schema, doc.NewLine);
            return edit == null ? null : Edit(doc, edit.Start, edit.Start + edit.Length, edit.NewText);
        }
    }
}
