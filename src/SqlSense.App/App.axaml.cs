using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using SqlSense.App.Views;
using SqlSense.Data.Connections;

namespace SqlSense.App
{
    public partial class App : Application
    {
        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            AppLog.WatchUiThread();
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                // The self-check looks the same on every run: with the files named, the state of the user's own
                // sessions (window, recent files) is neither read nor written, and passwords are not moved to the
                // keyring. What it does leave: the picture and its report, lines in the log, and (unless
                // SQLSENSE_SELFCHECK_KEYRING=skip) a keyring entry stored and removed again. Program.Main has
                // already refused a "--screenshot" without a file.
                var selfCheck = Program.ScreenshotPath(desktop.Args) != null;
                var state = selfCheck ? AppState.Load(ConnectionStore.DefaultPath, AppState.DefaultSettingsPath) : AppState.Load();
                var window = new MainWindow(state, desktop.Args);
                desktop.MainWindow = window;
                // The self-check is no one's window to open files in.
                if (!selfCheck) window.TakeFilesFromOutside(RunningApp.DefaultDirectory);
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
