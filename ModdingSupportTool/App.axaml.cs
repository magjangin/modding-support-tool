using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ModdingSupportTool.ViewModels;
using ModdingSupportTool.Views;

namespace ModdingSupportTool;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainViewModel(),
            };
            desktop.Exit += (_, _) => (desktop.MainWindow?.DataContext as IDisposable)?.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}