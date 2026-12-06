using System.Diagnostics;
using System.Windows;
using VeloxBoost.Services;

namespace VeloxBoost;

public partial class App : Application
{
    Mutex? _single;

    // Sem async aqui: a cultura (formato de números) trocada dentro de um método async voltaria ao sair dele.
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Teste de captura: abre fora da tela, sem foco e sem ícone na barra, salva PNGs e fecha.
        var snapshotDir = Environment.GetEnvironmentVariable("VELOX_SNAPSHOT_DIR");
        if (!string.IsNullOrEmpty(snapshotDir))
        {
            ApplyCulture();
            _ = SnapshotAsync(snapshotDir);
            return;
        }

        _single = new Mutex(true, @"Local\VeloxBoost.SingleInstance", out bool first);
        if (!first && !WaitForPreviousInstance(e.Args))
        {
            MessageBox.Show(L.T("O VeloxBoost já está aberto.", "VeloxBoost is already open."), "VeloxBoost",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // Primeira vez: pergunta o idioma (Português já marcado).
        if (!L.IsChosen)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            new LanguageWindow().ShowDialog();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
        }

        ApplyCulture();
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    static Window OffScreen(Window w)
    {
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -32000;
        w.Top = -32000;
        return w;
    }

    async Task SnapshotAsync(string folder)
    {
        var w = (MainWindow)OffScreen(new MainWindow());
        MainWindow = w;
        w.Show();
        await w.SaveSnapshotsAsync(folder);

        // Também a janela de escolha do idioma (primeira vez que o app abre).
        var lang = OffScreen(new LanguageWindow());
        lang.Show();
        await Task.Delay(300);
        await VeloxBoost.MainWindow.SaveShotAsync(lang, folder, "0-idioma");
        lang.Close();
        Shutdown();
    }

    /// <summary>Em inglês, números e datas no formato americano (8.5 GB em vez de 8,5 GB).</summary>
    static void ApplyCulture()
    {
        if (!L.IsEnglish) return;
        var en = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = en;
        System.Globalization.CultureInfo.CurrentCulture = en;
    }

    /// <summary>Depois de trocar o idioma, a cópia nova espera a antiga fechar.</summary>
    bool WaitForPreviousInstance(string[] args)
    {
        if (!args.Contains("--restart") || _single is null) return false;
        try { return _single.WaitOne(TimeSpan.FromSeconds(10)); }
        catch (AbandonedMutexException) { return true; }
    }

    /// <summary>Reabre o app (usado ao trocar o idioma).</summary>
    public void Restart()
    {
        if (Environment.ProcessPath is { } exe)
            Process.Start(new ProcessStartInfo(exe, "--restart") { UseShellExecute = false });
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _single?.ReleaseMutex(); } catch { /* não era dono */ }
        _single?.Dispose();
        base.OnExit(e);
    }
}
