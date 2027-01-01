using System;
using System.Text.Json.Nodes;

namespace SqlSense.App
{
    /// <summary>
    /// "app": { "rendering": "auto" | "software" | "glx" | "egl" | "vulkan" } in settings.json: how the window is drawn
    /// on Linux (X11). It is needed before Avalonia starts, so nothing here knows Avalonia or <see cref="AppState"/>.
    /// </summary>
    internal static class RenderingSetting
    {
        public const string Name = "rendering";
        public const string EnvironmentVariable = "SQLSENSE_RENDERING";

        /// <summary>Avalonia's own choice: the graphics card through OpenGL, else the processor.</summary>
        public const string Auto = "auto";

        /// <summary>The values in the order the settings dialog lists them; the first is the default.</summary>
        public static readonly string[] Values = { Auto, "software", "glx", "egl", "vulkan" };

        /// <summary>Only the X11 back-end has the choice: elsewhere the setting does nothing.</summary>
        public static bool Applies => OperatingSystem.IsLinux();

        /// <summary>One of <see cref="Values"/>, or null for anything else (and for nothing).</summary>
        public static string Known(string value)
        {
            var name = (value ?? string.Empty).Trim();
            foreach (var known in Values)
                if (string.Equals(known, name, StringComparison.OrdinalIgnoreCase)) return known;
            return null;
        }

        /// <summary>
        /// What to start with: the environment variable when it names a value ("auto" included: it is the way out
        /// when a driver misbehaves, whatever the file says), else the file's value, else <see cref="Auto"/>.
        /// </summary>
        public static string Effective(string environment, string file) => Known(environment) ?? Known(file) ?? Auto;

        /// <summary>The value of the file's "app" object; <see cref="Auto"/> when it has none or one that isn't known.</summary>
        public static string In(JsonObject app) =>
            app != null && app[Name] is JsonValue value && value.TryGetValue(out string text) ? Known(text) ?? Auto : Auto;

        /// <summary>
        /// The value in the settings file, for start-up: <see cref="Auto"/> for a file that is missing, can't be read or
        /// isn't settings (the app says what is wrong with it once it is up). Never throws.
        /// </summary>
        public static string InFile(string settingsPath) => InFile(() => settingsPath);

        /// <summary>The same, for a path that is itself worked out (from the environment), which can fail as well.</summary>
        public static string InFile(Func<string> settingsPath)
        {
            try
            {
                return In(SettingsFile.Read(settingsPath(), out _)[SettingsFile.AppSection] as JsonObject);
            }
            catch (Exception)
            {
                return Auto;
            }
        }
    }
}
