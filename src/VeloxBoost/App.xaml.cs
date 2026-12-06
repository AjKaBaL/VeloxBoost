using System.Windows;

namespace VeloxBoost;

public partial class App : Application
{
    Mutex? _single;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Teste de captura: abre fora da tela, sem foco e sem ícone na barra, salva PNGs e fecha.
        var snapshotDir = Environment.GetEnvironmentVariable("VELOX_SNAPSHOT_DIR");
        if (!string.IsNullOrEmpty(snapshotDir))
        {
            var w = new MainWindow
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000,
                Top = -32000,
            };
            MainWindow = w;
            w.Show();
            await w.SaveSnapshotsAsync(snapshotDir);
            Shutdown();
            return;
        }

        _single = new Mutex(true, @"Local\VeloxBoost.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("O VeloxBoost já está aberto.", "VeloxBoost", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _single?.Dispose();
        base.OnExit(e);
    }
}
