using System;
using Avalonia;

namespace SqlSense.App
{
    internal static class Program
    {
        // No Avalonia or SynchronizationContext-reliant code before AppMain: things aren't initialized yet.
        [STAThread]
        public static int Main(string[] args)
        {
            if (UsageError(args) is string usage)
            {
                Console.Error.WriteLine(usage);
                return 2;
            }
            // Files for a window that is already open: they are tabs there, and there is nothing to start here.
            if (ScreenshotPath(args) == null && RunningApp.Send(RunningApp.DefaultDirectory, Views.MainWindow.FilesToOpen(args), RunningApp.DefaultTimeout)) return 0;
            AppLog.Start();
            // The reserved words cost some 30 ms the first time: not on the first paint.
            System.Threading.Tasks.Task.Run(SqlSense.Core.Language.SqlVocabulary.Warm);
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        public const string ScreenshotOption = "--screenshot";

        /// <summary>The picture "--screenshot &lt;file&gt;" asks for (the self-check); null when it isn't asked for.</summary>
        internal static string ScreenshotPath(string[] args)
        {
            var at = Array.IndexOf(args ?? Array.Empty<string>(), ScreenshotOption);
            return at >= 0 && at + 1 < args.Length && !args[at + 1].StartsWith("--", StringComparison.Ordinal) && args[at + 1].Length > 0 ? args[at + 1] : null;
        }

        /// <summary>What is wrong with the command line, in one line; null when nothing is.</summary>
        internal static string UsageError(string[] args) =>
            Array.IndexOf(args ?? Array.Empty<string>(), ScreenshotOption) >= 0 && ScreenshotPath(args) == null
                ? "sqlsense-studio: --screenshot needs the file to write the picture to: --screenshot <file.png>"
                : null;

        public static AppBuilder BuildAvaloniaApp()
        {
            var builder = AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
            var rendering = Rendering(RenderingSetting.Applies, Environment.GetEnvironmentVariable(RenderingSetting.EnvironmentVariable), () => SettingsFile.DefaultPath);
            return rendering == null ? builder : builder.With(new X11PlatformOptions { RenderingMode = rendering });
        }

        /// <summary>
        /// What the window is drawn with, null for Avalonia's own choice: the environment variable, else the settings
        /// file (the self-check included: it runs with the user's settings). Only X11 has the choice, and only there
        /// is the file read this early. Never throws: <paramref name="settingsPath"/> is asked for inside the guard.
        /// </summary>
        internal static X11RenderingMode[] Rendering(bool applies, string environment, Func<string> settingsPath) =>
            applies ? X11Rendering(RenderingSetting.Effective(environment, RenderingSetting.InFile(settingsPath))) : null;

        /// <summary>
        /// software|glx|egl|vulkan (Linux; "rendering" in the settings, or SQLSENSE_RENDERING, which wins): how the
        /// window is drawn, instead of Avalonia's own choice (the graphics card through OpenGL, else the processor).
        /// "software" is for a graphics driver that misbehaves; it also keeps the OpenGL driver out of the process,
        /// which is a large part of its memory. Anything else ("auto"): null.
        /// </summary>
        internal static X11RenderingMode[] X11Rendering(string name)
        {
            switch ((name ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "software": return new[] { X11RenderingMode.Software };
                case "glx": return new[] { X11RenderingMode.Glx, X11RenderingMode.Software };
                case "egl": return new[] { X11RenderingMode.Egl, X11RenderingMode.Software };
                case "vulkan": return new[] { X11RenderingMode.Vulkan, X11RenderingMode.Software };
                default: return null;
            }
        }
    }
}
