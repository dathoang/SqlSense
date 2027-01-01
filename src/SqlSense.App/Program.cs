using System;
using Avalonia;

namespace SqlSense.App
{
    internal static class Program
    {
        // No Avalonia or SynchronizationContext-reliant code before AppMain: things aren't initialized yet.
        [STAThread]
        public static void Main(string[] args)
        {
            AppLog.Start();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        public static AppBuilder BuildAvaloniaApp()
        {
            var builder = AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
            var rendering = X11Rendering(Environment.GetEnvironmentVariable("SQLSENSE_RENDERING"));
            return rendering == null ? builder : builder.With(new X11PlatformOptions { RenderingMode = rendering });
        }

        /// <summary>
        /// SQLSENSE_RENDERING=software|glx|egl|vulkan (Linux): how the window is drawn, instead of Avalonia's own choice
        /// (the graphics card through OpenGL, else the processor). "software" is for a graphics driver that misbehaves;
        /// it also keeps the OpenGL driver out of the process, which is a large part of its memory. Anything else: null.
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
