using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using SqlSense.Core.Completion;
using SqlSense.Core.Formatting;

namespace SqlSense.Settings
{
    /// <summary>
    /// Current settings, read from the client's "sqlSense" configuration. The names are the SSMS extension's
    /// Unified Settings monikers (Settings/registration.json in SqlSense.Vsix), minus the ones that only make sense
    /// in SSMS. Read from any thread.
    /// </summary>
    internal sealed class SqlSenseSettings
    {
        public static SqlSenseSettings Current { get; private set; } = new SqlSenseSettings();

        public bool Enabled { get; set; } = true;
        public bool HighlightInsertPairs { get; set; } = true;
        public bool Folding { get; set; } = true;
        public bool FoldStatements { get; set; } = true;
        public bool QuickInfo { get; set; } = true;
        public bool RefreshAfterDdl { get; set; } = true;
        public bool TabExpandsWildcard { get; set; } = true;
        public bool IncludeSystemObjects { get; set; } = true;
        public int SchemaCacheMinutes { get; set; } = 30;
        public string SnippetsFolder { get; set; } = DefaultSnippetsFolder;

        /// <summary>Connection strings by name ("connections"), for clients that can't tell the server a document's connection.</summary>
        public Dictionary<string, string> Connections { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Name in <see cref="Connections"/> used by documents that don't pick one ("connection").</summary>
        public string DefaultConnection { get; set; }

        public CompletionOptions Completion { get; set; } = new CompletionOptions();
        public FormatOptions Format { get; set; } = new FormatOptions();

        public static string DefaultSnippetsFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SqlSense", "Snippets");

        public static void Update(SqlSenseSettings settings) => Current = settings ?? new SqlSenseSettings();

        public SnippetLibrary LoadSnippets()
        {
            var lib = new SnippetLibrary();
            try
            {
                lib.LoadFolder(SnippetsFolder);
            }
            catch (Exception ex)
            {
                Diagnostics.Log.Error("Loading snippets from " + SnippetsFolder, ex);
            }
            return lib;
        }

        /// <summary>Reads the "sqlSense" configuration object; anything missing or of the wrong type keeps its default.</summary>
        public static SqlSenseSettings FromJson(JsonNode root)
        {
            // Sections of the wrong type (a string where an object belongs) count as missing.
            var file = root as JsonObject;
            root = file;
            var general = file?["general"] as JsonObject;
            var suggestions = file?["suggestions"] as JsonObject;
            var formatting = file?["formatting"] as JsonObject;
            var collapse = formatting?["collapse"] as JsonObject;
            var snippets = Get(general, "snippetsFolder", "");
            var settings = new SqlSenseSettings
            {
                Enabled = Get(general, "enabled", true),
                HighlightInsertPairs = Get(general, "highlightInsertPairs", true),
                Folding = Get(general, "folding", true),
                FoldStatements = Get(general, "foldStatements", true),
                QuickInfo = Get(general, "quickInfo", true),
                RefreshAfterDdl = Get(general, "refreshAfterDdl", true),
                SnippetsFolder = string.IsNullOrWhiteSpace(snippets) ? DefaultSnippetsFolder : ExpandHome(snippets),
                SchemaCacheMinutes = Math.Max(1, Get(general, "schemaCacheMinutes", 30)),
                TabExpandsWildcard = Get(suggestions, "tabExpandsWildcard", true),
                IncludeSystemObjects = Get(suggestions, "includeSystemObjects", true),
                Completion = new CompletionOptions
                {
                    AutoAlias = Get(suggestions, "addTableAlias", false),
                    AliasWithAs = Get(suggestions, "aliasAsKeyword", false),
                    AlwaysQualifySchema = Get(suggestions, "alwaysQualifySchema", true),
                    InsertGeneratesColumns = Get(suggestions, "insertGeneratesColumns", true),
                    ExecGeneratesParameters = Get(suggestions, "execGeneratesParameters", true),
                    AlterScriptsDefinition = Get(suggestions, "alterScriptsDefinition", true),
                    SuggestJoinConditions = Get(suggestions, "suggestJoinConditions", true),
                    SuggestSameNameJoins = Get(suggestions, "suggestSameNameJoins", true),
                    UppercaseKeywords = Get(suggestions, "uppercaseKeywords", true),
                    RankRecentlyUsed = Get(suggestions, "rankRecentlyUsed", true),
                },
                Format = new FormatOptions
                {
                    IndentSize = Math.Max(1, Get(formatting, "indentSize", 4)),
                    KeywordCase = GetEnum(formatting, "keywordCase", KeywordCasing.Upper),
                    FunctionCase = GetEnum(formatting, "functionCase", KeywordCasing.Upper),
                    DataTypeCase = GetEnum(formatting, "dataTypeCase", KeywordCasing.Lower),
                    GlobalVariableCase = GetEnum(formatting, "globalVariableCase", KeywordCasing.AsIs),
                    UseObjectDefinitionCase = Get(formatting, "useObjectDefinitionCase", false),
                    LeadingCommas = Get(formatting, "leadingCommas", false),
                    OneItemPerLine = Get(formatting, "oneItemPerLine", true),
                    BreakAfterDistinctTop = Get(formatting, "breakAfterDistinctTop", false),
                    BreakOnAndOr = Get(formatting, "breakOnAndOr", true),
                    IndentJoins = Get(formatting, "indentJoins", true),
                    FirstWhenOnNewLine = GetEnum(formatting, "firstWhenOnNewLine", CaseWhenPlacement.Always),
                    SpaceInsideInLists = Get(formatting, "spaceInsideInLists", false),
                    SubqueryParenStyle = GetEnum(formatting, "subqueryParenStyle", ParenthesisStyle.ExpandedSplit),
                    DdlParenStyle = GetEnum(formatting, "ddlParenStyle", ParenthesisStyle.ExpandedSplit),
                    DdlConstraintsOnNewLines = Get(formatting, "ddlConstraintsOnNewLines", false),
                    ConstraintColumnsOnNewLines = GetEnum(formatting, "constraintColumnsOnNewLines", ListWrap.Never),
                    WrapInsertColumnsLongerThan = Math.Max(0, Get(formatting, "insertColumnsLongerThan", 80)),
                    WrapInListsLongerThan = Math.Max(0, Get(formatting, "inListsLongerThan", 80)),
                    AlignAliases = Get(formatting, "alignAliases", false),
                    AlignComments = Get(formatting, "alignComments", false),
                    AlignMultilineComments = Get(formatting, "alignMultilineComments", false),
                    KeepBlankLinesAfterGo = Get(formatting, "keepBlankLinesAfterGo", true),
                    CollapseStatementsShorterThan = Math.Max(0, Get(collapse, "statementsShorterThan", 0)),
                    CollapseSubqueriesShorterThan = Math.Max(0, Get(collapse, "subqueriesShorterThan", 0)),
                    CollapseCaseShorterThan = Math.Max(0, Get(collapse, "caseShorterThan", 0)),
                    CollapseDdlShorterThan = Math.Max(0, Get(collapse, "ddlShorterThan", 0)),
                },
            };
            settings.DefaultConnection = Get(root, "connection", null);
            if (root?["connections"] is JsonObject connections)
                foreach (var pair in connections)
                    if (pair.Value is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                        settings.Connections[pair.Key] = v.GetValue<string>();
            return settings;
        }

        private static string ExpandHome(string path) =>
            path == "~" || path.StartsWith("~/", StringComparison.Ordinal)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Substring(1).TrimStart('/'))
                : path;

        private static bool Get(JsonNode section, string name, bool fallback) =>
            section?[name] is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;

        private static int Get(JsonNode section, string name, int fallback)
        {
            if (!(section?[name] is JsonValue v)) return fallback;
            if (v.TryGetValue(out int i)) return i;
            return v.TryGetValue(out double d) && d >= int.MinValue && d <= int.MaxValue ? (int)d : fallback;
        }

        private static string Get(JsonNode section, string name, string fallback) =>
            section?[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : fallback;

        private static TEnum GetEnum<TEnum>(JsonNode section, string name, TEnum fallback) where TEnum : struct =>
            Enum.TryParse(Get(section, name, fallback.ToString()), true, out TEnum value) && Enum.IsDefined(typeof(TEnum), value) ? value : fallback;
    }
}
