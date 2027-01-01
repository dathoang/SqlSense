using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SqlSense.App
{
    /// <summary>One value to write: <c>section.name</c>, where section "app" is the app's own and the others are the engine's.</summary>
    internal sealed class SettingChange
    {
        public SettingChange(string section, string name, bool value) : this(section, name) => Value = () => JsonValue.Create(value);
        public SettingChange(string section, string name, int value) : this(section, name) => Value = () => JsonValue.Create(value);
        public SettingChange(string section, string name, string value) : this(section, name) => Value = () => JsonValue.Create(value);

        /// <summary>Takes the value out of the file, so that the default is in effect again.</summary>
        public static SettingChange Remove(string section, string name) => new SettingChange(section, name);

        private SettingChange(string section, string name)
        {
            Section = section;
            Name = name;
        }

        public string Section { get; }
        public string Name { get; }

        /// <summary>A new node each time: a node belongs to one document. Null: the value is removed.</summary>
        public Func<JsonNode> Value { get; }
    }

    /// <summary>
    /// Writing to settings.json without losing what the app doesn't know: the file is read as it is now, only the
    /// values given are set, and everything else (other sections, unknown keys) is written back as it was. Comments
    /// are the exception: a JSON document model has no place for them.
    /// </summary>
    internal static class SettingsFile
    {
        public const string AppSection = "app";

        /// <summary>
        /// settings.json next to connections.json (~/.config/sqlsense, under XDG_CONFIG_HOME when that is set). Here
        /// rather than in <see cref="AppState"/>: Program reads the file before there is one.
        /// </summary>
        public static string DefaultPath =>
            Path.Combine(Path.GetDirectoryName(SqlSense.Data.Connections.ConnectionStore.DefaultPath), "settings.json");

        private static readonly JsonDocumentOptions Lenient = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false };

        private static readonly JsonSerializerOptions Indented = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>The file as an object; an empty one when there is no file.</summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        /// <exception cref="InvalidDataException">Not JSON, or not an object.</exception>
        public static JsonObject Read(string path, out bool hasComments)
        {
            hasComments = false;
            if (!File.Exists(path)) return new JsonObject();
            var bytes = File.ReadAllBytes(path);
            // A byte order mark is not JSON to the parser.
            var json = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? bytes.AsSpan(3) : bytes.AsSpan();
            if (IsBlank(json)) return new JsonObject();
            try
            {
                hasComments = HasComments(json);
                return JsonNode.Parse(json, null, Lenient) as JsonObject
                       ?? throw new InvalidDataException(path + ": expected a JSON object.");
            }
            catch (Exception ex) when (ex is JsonException || ex is ArgumentException)
            {
                // Also a name written twice in one object, which is refused rather than read as either of the two.
                throw new InvalidDataException(path + ": " + ex.Message, ex);
            }
        }

        private static bool IsBlank(ReadOnlySpan<byte> json)
        {
            foreach (var b in json)
                if (b != ' ' && b != '\t' && b != '\r' && b != '\n') return false;
            return true;
        }

        private static bool HasComments(ReadOnlySpan<byte> json)
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true });
            while (reader.Read())
                if (reader.TokenType == JsonTokenType.Comment) return true;
            return false;
        }

        /// <summary>
        /// Where the engine's options are read from: the "sqlSense" object, or the file itself when it has none (the
        /// same choice <see cref="AppState.ReloadSettings"/> makes). For writing, a file that has neither gets a
        /// "sqlSense" object.
        /// </summary>
        public static JsonObject EngineSection(JsonObject root, bool create)
        {
            if (root["sqlSense"] is JsonObject engine) return engine;
            foreach (var name in new[] { "general", "suggestions", "formatting" })
                if (root[name] is JsonObject) return root;
            if (!create) return root;
            engine = new JsonObject();
            root["sqlSense"] = engine;
            return engine;
        }

        /// <summary>Sets the values in <paramref name="root"/>; nothing else in it changes.</summary>
        public static void Apply(JsonObject root, IEnumerable<SettingChange> changes)
        {
            foreach (var change in changes)
            {
                if (change.Value == null)
                {
                    // Nothing is made for the sake of taking a value out of it.
                    var from = change.Section == AppSection ? root : EngineSection(root, false);
                    (from[change.Section] as JsonObject)?.Remove(change.Name);
                    continue;
                }
                var parent = change.Section == AppSection ? root : EngineSection(root, true);
                if (!(parent[change.Section] is JsonObject section))
                {
                    section = new JsonObject();
                    parent[change.Section] = section;
                }
                section[change.Name] = change.Value();
            }
        }

        /// <summary>Applies the changes to the file as it is now and writes it in one step.</summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        /// <exception cref="InvalidDataException">The file can't be read as settings: it is left alone.</exception>
        public static void Save(string path, IEnumerable<SettingChange> changes)
        {
            var root = Read(path, out _);
            Apply(root, changes);
            // A settings file that is a link (kept with other dotfiles) stays one: AtomicFile replaces its target.
            AtomicFile.Write(path, root.ToJsonString(Indented) + Environment.NewLine);
        }
    }
}
