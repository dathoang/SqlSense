using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using SqlSense.Diagnostics;

namespace SqlSense.App
{
    /// <summary>The working area of one screen in device pixels, and its scaling (device pixels per unit of window size).</summary>
    internal readonly struct ScreenArea
    {
        public ScreenArea(int x, int y, int width, int height, double scaling)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
            Scaling = scaling > 0 ? scaling : 1;
        }

        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }
        public double Scaling { get; }
    }

    /// <summary>Where a window goes: its size, and its position in device pixels (null: wherever the system puts it).</summary>
    internal readonly struct WindowPlacement
    {
        public WindowPlacement(int? x, int? y, double width, double height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public int? X { get; }
        public int? Y { get; }
        public double Width { get; }
        public double Height { get; }
    }

    /// <summary>
    /// What the window remembers between sessions (state.json, next to the log): where it was, which panels were shown
    /// and how wide, the connection last used and the files last opened. Not settings: nothing here is meant to be
    /// edited by hand, and losing the file loses nothing that matters.
    /// </summary>
    internal sealed class UiState
    {
        public const int MaxRecentFiles = 10;
        public const double MinWidth = 480, MinHeight = 320;

        private static readonly JsonSerializerOptions Indented = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        private double? _resultsShare;
        private double? _objectsWidth;

        /// <summary>The window's top-left corner in device pixels, while it was not maximized.</summary>
        public int? X { get; set; }
        public int? Y { get; set; }

        /// <summary>The window's size while it was not maximized.</summary>
        public double? Width { get; set; }
        public double? Height { get; set; }
        public bool Maximized { get; set; }

        /// <summary>Whether the object list was shown; null when never recorded (the setting decides then).</summary>
        public bool? ObjectsShown { get; set; }

        public double? ObjectsWidth
        {
            get => _objectsWidth;
            set => _objectsWidth = value is double v && IsNumber(v) ? Math.Min(Math.Max(v, 120), 1200) : (double?)null;
        }

        /// <summary>The share of a query's height its results take (0.1 to 0.9).</summary>
        public double? ResultsShare
        {
            get => _resultsShare;
            set => _resultsShare = value is double v && IsNumber(v) ? Math.Min(Math.Max(v, 0.1), 0.9) : (double?)null;
        }

        public string LastConnection { get; set; }

        /// <summary>Full paths, the most recent first.</summary>
        public List<string> RecentFiles { get; } = new List<string>();

        /// <summary>state.json in the directory of the log (~/.local/state/sqlsense).</summary>
        public static string DefaultPath => Path.Combine(Path.GetDirectoryName(AppLog.DefaultFilePath), "state.json");

        public void AddRecent(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                path = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is System.Security.SecurityException)
            {
                return;
            }
            RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.Ordinal));
            _gone.Remove(path);
            RecentFiles.Insert(0, path);
            if (RecentFiles.Count > MaxRecentFiles) RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
        }

        /// <summary>Takes a file off the list (it is gone).</summary>
        public void RemoveRecent(string path)
        {
            try
            {
                path = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException || ex is System.Security.SecurityException)
            {
                return;
            }
            RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.Ordinal));
            _gone.Add(path);
        }

        /// <summary>Files taken off the list in this session: another instance's copy of the list doesn't bring them back.</summary>
        private readonly HashSet<string> _gone = new HashSet<string>(StringComparer.Ordinal);

        // ------------------------------------------------------------------ file

        /// <summary>Never fails: a missing, unreadable or damaged file gives an empty state (and a line in the log).</summary>
        public static UiState Load(string path)
        {
            var state = new UiState();
            if (string.IsNullOrEmpty(path)) return state;
            try
            {
                if (!File.Exists(path)) return state;
                if (!(JsonNode.Parse(File.ReadAllText(path), null, new JsonDocumentOptions { AllowDuplicateProperties = false }) is JsonObject root))
                {
                    Log.Info("State not read: " + path + " is not a JSON object.");
                    return state;
                }
                var window = root["window"] as JsonObject;
                var x = Number(window, "x");
                var y = Number(window, "y");
                if (x is double px && y is double py && Math.Abs(px) < 1e6 && Math.Abs(py) < 1e6)
                {
                    state.X = (int)px;
                    state.Y = (int)py;
                }
                var width = Number(window, "width");
                var height = Number(window, "height");
                if (width is double w && height is double h && w >= 1 && h >= 1 && w < 1e5 && h < 1e5)
                {
                    state.Width = w;
                    state.Height = h;
                }
                state.Maximized = Flag(window, "maximized") == true;
                var objects = root["objects"] as JsonObject;
                state.ObjectsShown = Flag(objects, "shown");
                state.ObjectsWidth = Number(objects, "width");
                state.ResultsShare = Number(root, "resultsShare");
                state.LastConnection = Text(root["connection"]);
                if (root["recentFiles"] is JsonArray files)
                    foreach (var file in files)
                    {
                        var name = Text(file);
                        if (string.IsNullOrWhiteSpace(name) || state.RecentFiles.Contains(name)) continue;
                        if (state.RecentFiles.Count < MaxRecentFiles) state.RecentFiles.Add(name);
                    }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is InvalidOperationException || ex is FormatException || ex is ArgumentException)
            {
                Log.Info("State not read (" + path + "): " + ex.Message);
                return new UiState();
            }
            return state;
        }

        /// <summary>Writes the file in one step (a temporary file moved into place), so a crash never leaves half of it.</summary>
        /// <exception cref="IOException" />
        /// <exception cref="UnauthorizedAccessException" />
        public void Save(string path)
        {
            var root = new JsonObject();
            var window = new JsonObject();
            if (X is int x && Y is int y)
            {
                window["x"] = x;
                window["y"] = y;
            }
            if (Width is double w && Height is double h)
            {
                window["width"] = Math.Round(w);
                window["height"] = Math.Round(h);
            }
            window["maximized"] = Maximized;
            root["window"] = window;
            var objects = new JsonObject();
            if (ObjectsShown is bool shown) objects["shown"] = shown;
            if (ObjectsWidth is double ow) objects["width"] = Math.Round(ow);
            root["objects"] = objects;
            if (ResultsShare is double share) root["resultsShare"] = Math.Round(share, 3);
            if (!string.IsNullOrEmpty(LastConnection)) root["connection"] = LastConnection;
            var files = new JsonArray();
            foreach (var file in RecentFiles.Take(MaxRecentFiles)) files.Add((JsonNode)file);
            root["recentFiles"] = files;

            AtomicFile.Write(path, root.ToJsonString(Indented) + Environment.NewLine);
        }

        /// <summary>Adds the files another instance remembered, after this one's own, up to the most there may be.</summary>
        public void MergeRecent(UiState other)
        {
            foreach (var file in other.RecentFiles)
            {
                if (RecentFiles.Count >= MaxRecentFiles) break;
                if (!RecentFiles.Contains(file) && !_gone.Contains(file)) RecentFiles.Add(file);
            }
        }

        private static bool IsNumber(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private static double? Number(JsonObject section, string name) =>
            section?[name] is JsonValue v && v.TryGetValue(out double d) && IsNumber(d) ? d : (double?)null;

        private static bool? Flag(JsonObject section, string name) =>
            section?[name] is JsonValue v && v.TryGetValue(out bool b) ? b : (bool?)null;

        private static string Text(JsonNode node) =>
            node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;

        // ------------------------------------------------------------------ placement

        /// <summary>
        /// Where a window remembered at (<paramref name="x"/>, <paramref name="y"/>) with this size opens on the
        /// screens there are now: on the screen it is mostly on, no larger than that screen's working area and wholly
        /// inside it; centred on the first screen (the caller lists the primary one first) when it would be on none.
        /// Without a remembered position, or without knowing the screens, the system places it.
        /// </summary>
        public static WindowPlacement Place(int? x, int? y, double width, double height, IReadOnlyList<ScreenArea> screens)
        {
            width = Math.Max(width, MinWidth);
            height = Math.Max(height, MinHeight);
            if (screens == null || screens.Count == 0) return new WindowPlacement(null, null, width, height);

            var screen = screens[0];
            var found = false;
            if (x is int left && y is int top)
            {
                long best = 0;
                foreach (var candidate in screens)
                {
                    var overlap = Overlap(left, top, width * candidate.Scaling, height * candidate.Scaling, candidate);
                    if (overlap <= best) continue;
                    best = overlap;
                    screen = candidate;
                    found = true;
                }
            }

            // Never larger than the screen, whether or not the position is known.
            width = Math.Max(Math.Min(width, screen.Width / screen.Scaling), Math.Min(MinWidth, screen.Width / screen.Scaling));
            height = Math.Max(Math.Min(height, screen.Height / screen.Scaling), Math.Min(MinHeight, screen.Height / screen.Scaling));
            if (x == null || y == null) return new WindowPlacement(null, null, width, height);

            var pixelWidth = Math.Min((int)Math.Ceiling(width * screen.Scaling), screen.Width);
            var pixelHeight = Math.Min((int)Math.Ceiling(height * screen.Scaling), screen.Height);
            if (!found)
                return new WindowPlacement(screen.X + (screen.Width - pixelWidth) / 2, screen.Y + (screen.Height - pixelHeight) / 2, width, height);
            return new WindowPlacement(
                Math.Min(Math.Max(x.Value, screen.X), screen.X + screen.Width - pixelWidth),
                Math.Min(Math.Max(y.Value, screen.Y), screen.Y + screen.Height - pixelHeight),
                width, height);
        }

        private static long Overlap(int x, int y, double width, double height, ScreenArea screen)
        {
            var w = Math.Min(x + width, (double)screen.X + screen.Width) - Math.Max(x, screen.X);
            var h = Math.Min(y + height, (double)screen.Y + screen.Height) - Math.Max(y, screen.Y);
            return w <= 0 || h <= 0 ? 0 : (long)(w * h);
        }
    }
}
