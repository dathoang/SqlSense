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

        public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
    }
}
