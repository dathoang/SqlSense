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
                // The self-check looks the same on every run and leaves no trace: with the files named, the state
                // of the user's own sessions is neither read nor written.
                var selfCheck = Array.IndexOf(desktop.Args ?? Array.Empty<string>(), "--screenshot") >= 0;
                var state = selfCheck ? AppState.Load(ConnectionStore.DefaultPath, AppState.DefaultSettingsPath) : AppState.Load();
                desktop.MainWindow = new MainWindow(state, desktop.Args);
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
