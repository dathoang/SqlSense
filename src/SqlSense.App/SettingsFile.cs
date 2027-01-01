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

        private SettingChange(string section, string name)
        {
            Section = section;
            Name = name;
        }

        public string Section { get; }
        public string Name { get; }

        /// <summary>A new node each time: a node belongs to one document.</summary>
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
            // A settings file that is a link (kept with other dotfiles) stays one: its target is what is replaced.
            if (File.Exists(path)) path = File.ResolveLinkTarget(path, true)?.FullName ?? path;
            AtomicFile.Write(path, root.ToJsonString(Indented) + Environment.NewLine);
        }
    }

    /// <summary>A file written in one step: a temporary file next to it, moved into its place.</summary>
    internal static class AtomicFile
    {
        /// <summary>
        /// The file that is replaced keeps its permissions (a settings file made private stays private), and a failure
        /// leaves the old file as it was and no temporary file behind.
        /// </summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        public static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            var temp = path + ".tmp";
            try
            {
                File.WriteAllText(temp, text);
                if (!OperatingSystem.IsWindows() && File.Exists(path)) File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                try
                {
                    File.Delete(temp);
                }
                catch (Exception cleanup) when (cleanup is IOException || cleanup is UnauthorizedAccessException)
                {
                    // The failure that matters is the one already on its way to the caller.
                }
                throw;
            }
        }
    }
}
