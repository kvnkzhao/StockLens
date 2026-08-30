using System.Windows;

namespace StockLens;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "StockLens error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var settingsService = new SettingsService();
        var settings = settingsService.LoadOrMigrate();
        if (!settings.FirstRunComplete)
        {
            var setup = new SettingsWindow(settingsService, settings, true);
            if (setup.ShowDialog() != true)
            {
                Shutdown();
                return;
            }
            settings = settingsService.Load();
        }

        MainWindow = new MainWindow(settingsService, settings);
        MainWindow.Show();
    }
}
