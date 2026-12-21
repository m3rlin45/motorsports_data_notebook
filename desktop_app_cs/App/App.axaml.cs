using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using InfernoAnalyzer.App.Settings;
using InfernoAnalyzer.App.ViewModels;

namespace InfernoAnalyzer.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            CrashLog.InstallForUiThread();
            HangWatch.Start();
            var viewModel = new MainWindowViewModel(settings: new SettingsStore(SettingsStore.DefaultPath()));
            desktop.MainWindow = new MainWindow(viewModel);
            OpenStartupFiles(viewModel, desktop.Args);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void OpenStartupFiles(MainWindowViewModel viewModel, string[]? args)
    {
        var paths = (args ?? Array.Empty<string>()).Where(File.Exists).ToList();
        if (paths.Count == 0)
        {
            return;
        }

        if (paths[0].EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            viewModel.ActiveTab = viewModel.TimeDistance;
            viewModel.TimeDistance.ShowFixture(Fixture.Load(paths[0]));
        }
        else
        {
            _ = viewModel.OpenFilesAsync(paths);
        }
    }
}
