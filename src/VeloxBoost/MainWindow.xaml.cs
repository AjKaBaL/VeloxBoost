using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VeloxBoost.Models;
using VeloxBoost.Services;

namespace VeloxBoost;

public partial class MainWindow : Window
{
    readonly BackupService _backup = new();
    readonly PowerService _power;
    readonly NetworkService _network;
    readonly OptimizerService _optimizer;
    readonly StartupService _startup;
    readonly GamePriorityService _games;
    readonly VendorServices _services;
    readonly CleanerService _cleaner = new();
    readonly SystemMonitor _monitor = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly ScrollViewer[] _pages;
    readonly RadioButton[] _nav;
    bool _busy;

    public MainWindow()
    {
        InitializeComponent();

        _power = new PowerService(_backup);
        _network = new NetworkService(_backup);
        _optimizer = new OptimizerService(_backup, _power, _network);
        _startup = new StartupService(_backup);
        _games = new GamePriorityService(_backup);
        _services = new VendorServices(_backup);

        SystemList.ItemsSource = TweaksOf(TweakSection.Sistema);
        GpuList.ItemsSource = TweaksOf(TweakSection.Gpu);
        DebloatList.ItemsSource = TweaksOf(TweakSection.Debloat);
        PowerList.ItemsSource = TweaksOf(TweakSection.Energia);
        NetworkList.ItemsSource = TweaksOf(TweakSection.Rede);
        CleanList.ItemsSource = _cleaner.Targets;

        _pages = [PageHome, PageSystem, PagePower, PageNetwork, PagePrograms, PageClean];
        _nav = [NavHome, NavSystem, NavPower, NavNetwork, NavPrograms, NavClean];

        AdminText.Text = AdminHelper.IsAdmin ? L.T("● Rodando como administrador", "● Running as administrator") : L.T("● Sem admin: só leitura", "● No admin: read-only");
        if (!AdminHelper.IsAdmin) AdminText.Foreground = (Brush)FindResource("Warn");

        _timer.Tick += (_, _) => UpdateMonitor();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) _timer.Stop();
            else _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
        Loaded += async (_, _) =>
        {
            UpdateMonitor();
            _timer.Start();
            await RefreshAllAsync();
        };

        UpdateBackupInfo();
        SetStatus(L.T("Pronto.", "Ready."));
    }

    List<Tweak> TweaksOf(TweakSection s) => _optimizer.Tweaks.Where(t => t.Section == s).ToList();

    // ================= infraestrutura =================

    async Task RefreshAllAsync()
    {
        try
        {
            await _optimizer.RefreshAsync();
            await RefreshPlansAsync();
            DnsCurrent.Text = NetworkService.CurrentDnsLabel();
            StartupList.ItemsSource = StartupService.List();
            RefreshGames();
            var oem = OemPowerManager.Detect();
            OemWarning.Visibility = oem.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            OemTitle.Text = L.IsEnglish
                ? $"{string.Join(" and ", oem)} {(oem.Count > 1 ? "are open" : "is open")}"
                : $"{string.Join(" e ", oem)} {(oem.Count > 1 ? "estão abertos" : "está aberto")}";
            UpdateActiveCount();
            UpdateBackupInfo();
        }
        catch (Exception ex)
        {
            SetStatus(L.T("Erro ao ler o estado do sistema: ", "Error reading the system state: ") + ex.Message, error: true);
        }
    }

    void SetStatus(string text, bool error = false, bool working = false)
    {
        StatusText.Text = text;
        TimeText.Text = DateTime.Now.ToString("HH:mm:ss");
        StatusDot.Fill = (Brush)FindResource(error ? "Danger" : working ? "Cyan" : "Accent");
    }

    /// <summary>Roda uma ação longa sem travar a janela e sem deixar duas ao mesmo tempo.</summary>
    async Task<bool> RunAsync(string label, Func<Task<string>> work)
    {
        if (_busy) return false;
        _busy = true;
        Pages.IsEnabled = false;
        Mouse.OverrideCursor = Cursors.AppStarting;
        SetStatus(label + "…", working: true);
        try
        {
            var result = await work();
            SetStatus(result);
            History.Add(result);
        }
        catch (UnauthorizedAccessException)
        {
            SetStatus(L.T("Acesso negado: abra o VeloxBoost como administrador.", "Access denied: open VeloxBoost as administrator."), error: true);
            History.Add(L.T($"ERRO em \"{label}\": acesso negado", $"ERROR in \"{label}\": access denied"));
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message, error: true);
            History.Add(L.T($"ERRO em \"{label}\": {ex.Message}", $"ERROR in \"{label}\": {ex.Message}"));
        }
        finally
        {
            _busy = false;
            Pages.IsEnabled = true;
            Mouse.OverrideCursor = null;
            HistoryText.Text = History.Last(12);
        }
        return true;
    }

    /// <summary>Na primeira alteração, oferece criar um Ponto de Restauração.</summary>
    async Task EnsureSafetyNetAsync()
    {
        if (_backup.State.SafetyAsked) return;
        _backup.State.SafetyAsked = true;
        _backup.Save();

        var answer = MessageBox.Show(this,
            L.T("É a primeira otimização. Quer criar um Ponto de Restauração do Windows antes?\n\n" +
                "É recomendado e pode levar até 1 minuto.\n\n" +
                "De qualquer forma, o VeloxBoost sempre guarda os valores originais e um backup .reg de tudo que alterar.",
                "This is the first optimization. Create a Windows Restore Point first?\n\n" +
                "It is recommended and may take up to 1 minute.\n\n" +
                "Either way, VeloxBoost always keeps the original values and a .reg backup of everything it changes."),
            "VeloxBoost", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        SetStatus(L.T("Criando ponto de restauração…", "Creating restore point…"), working: true);
        var (ok, message) = await _backup.CreateRestorePointAsync();
        SetStatus(message, error: !ok);
        if (!ok) MessageBox.Show(this, message, "VeloxBoost", MessageBoxButton.OK, MessageBoxImage.Warning);
        UpdateBackupInfo();
    }

    void UpdateMonitor()
    {
        var cpu = _monitor.SampleCpu();
        CpuText.Text = $"{cpu:0}%";
        CpuBar.Value = cpu;

        var (total, available, load) = MemoryService.GetMemory();
        const double gb = 1024d * 1024 * 1024;
        RamText.Text = $"{available / gb:0.0} GB";
        RamSub.Text = L.T($"de {total / gb:0.0} GB · {load}% em uso", $"of {total / gb:0.0} GB · {load}% in use");
        RamBar.Value = load;
    }

    void UpdateActiveCount()
    {
        int on = _optimizer.Tweaks.Count(t => t.IsOn), all = _optimizer.Tweaks.Count;
        ActiveText.Text = $"{on} / {all}";
        ActiveBar.Value = all == 0 ? 0 : 100.0 * on / all;
    }

    void UpdateBackupInfo()
    {
        var point = _backup.State.LastRestorePoint is { } d
            ? d.ToString(L.T("dd/MM/yyyy HH:mm", "yyyy-MM-dd HH:mm"))
            : L.T("nenhum criado pelo VeloxBoost", "none created by VeloxBoost");
        BackupInfo.Text = L.T($"Valores originais guardados: {_backup.TrackedCount}\n" +
                              $"Último ponto de restauração: {point}\n" +
                              $"Pasta: {BackupService.DataDir}",
                              $"Original values saved: {_backup.TrackedCount}\n" +
                              $"Last restore point: {point}\n" +
                              $"Folder: {BackupService.DataDir}");
        HistoryText.Text = History.Last(12);
    }

    void RefreshGames()
    {
        var games = GamePriorityService.List();
        GameList.ItemsSource = games;
        GameEmpty.Visibility = games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task RefreshPlansAsync()
    {
        var plans = await _power.ListAsync();
        PlanList.ItemsSource = plans;
        PlanText.Text = L.T("Plano: ", "Plan: ") + (plans.FirstOrDefault(p => p.IsActive)?.Name ?? "—");
    }

    // ================= janela =================

    /// <summary>Troca o idioma e reabre o app (os textos são montados ao abrir).</summary>
    void Lang_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        L.Save(L.IsEnglish ? L.Pt : L.En);
        ((App)Application.Current).Restart();
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_pages is null) return; // ainda no InitializeComponent
        int index = Array.IndexOf(_nav, sender);
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        if (sender == NavPrograms && ProcList.ItemsSource is null) _ = LoadProcsAsync();
    }

    // ================= programas =================

    async Task LoadProcsAsync()
    {
        var services = LoadServicesAsync();
        ProcList.ItemsSource = await ProcessService.TopAsync();
        await services;
    }

    async Task LoadServicesAsync()
    {
        try
        {
            var list = await _services.ListAsync();
            ServiceList.ItemsSource = list;
            ServiceEmpty.Text = L.T("Nenhum serviço de fabricante abrindo sozinho com o Windows.", "No manufacturer services starting with Windows.");
            ServiceEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ServiceEmpty.Text = ex.Message;
            ServiceEmpty.Visibility = Visibility.Visible;
        }
    }

    async void Service_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ServiceItem item }) return;
        bool want = item.IsOn;
        item.IsIdle = false;
        await RunAsync(want ? L.T($"Religando {item.DisplayName}", $"Turning {item.DisplayName} back on") : L.T($"Passando {item.DisplayName} para Manual", $"Setting {item.DisplayName} to Manual"), async () =>
        {
            if (!want) await EnsureSafetyNetAsync();
            await _services.SetAutomaticAsync(item.Name, want);
            return want ? L.T($"{item.DisplayName} volta a abrir com o Windows.", $"{item.DisplayName} starts with Windows again.")
                        : L.T($"{item.DisplayName} agora é Manual (só abre quando algum programa pedir).", $"{item.DisplayName} is now Manual (only starts when a program asks for it).");
        });
        item.IsOn = VendorServices.IsAutomatic(item.Name);
        item.IsIdle = true;
        UpdateBackupInfo();
    }

    async void RefreshProcs_Click(object sender, RoutedEventArgs e)
        => await RunAsync(L.T("Lendo programas abertos", "Reading open programs"), async () =>
        {
            await LoadProcsAsync();
            StartupList.ItemsSource = StartupService.List();
            return L.T("Lista de programas atualizada.", "Program list refreshed.");
        });

    async void CloseProcs_Click(object sender, RoutedEventArgs e)
    {
        var selected = (ProcList.ItemsSource as IEnumerable<ProcItem>)?.Where(p => p.IsChecked).ToList() ?? [];
        if (selected.Count == 0)
        {
            SetStatus(L.T("Marque pelo menos um programa para fechar.", "Check at least one program to close."), error: true);
            return;
        }
        var answer = MessageBox.Show(this,
            L.T("Fechar estes programas?\n\n", "Close these programs?\n\n") + string.Join("\n", selected.Select(p => "• " + p.Title)) +
            L.T("\n\nSalve o que estiver aberto neles antes: trabalho não salvo pode ser perdido.", "\n\nSave anything open in them first: unsaved work may be lost."),
            "VeloxBoost", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        await RunAsync(L.T("Fechando programas", "Closing programs"), async () =>
        {
            var before = MemoryService.GetMemory().available;
            var (closed, failed) = await ProcessService.CloseAsync(selected);
            var gained = (long)MemoryService.GetMemory().available - (long)before;
            await LoadProcsAsync();
            UpdateMonitor();
            return L.T("Fechados: ", "Closed: ") + string.Join(", ", selected.Select(p => p.Title)) +
                   (gained > 0 ? L.T($" (+{CleanerService.FormatBytes(gained)} de RAM livre)", $" (+{CleanerService.FormatBytes(gained)} of free RAM)") : "") +
                   (failed > 0 ? L.T($". {failed} processo(s) não deixaram fechar.", $". {failed} process(es) could not be closed.") : ".");
        });
    }

    async void Startup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StartupItem item }) return;
        bool want = item.IsOn;
        item.IsIdle = false;
        await RunAsync(want ? L.T($"Religando {item.Name}", $"Turning {item.Name} back on") : L.T($"Tirando {item.Name} da inicialização", $"Removing {item.Name} from startup"), async () =>
        {
            if (!want) await EnsureSafetyNetAsync();
            await _startup.SetEnabledAsync(item, want);
            return want ? L.T($"{item.Name} volta a abrir com o Windows.", $"{item.Name} opens with Windows again.") : L.T($"{item.Name} não abre mais com o Windows.", $"{item.Name} no longer opens with Windows.");
        });
        item.IsOn = StartupService.IsEnabled(item);
        item.IsIdle = true;
        UpdateBackupInfo();
    }

    void PickGame_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.T("Escolha o .exe do jogo", "Choose the game .exe"),
            Filter = L.T("Programas (*.exe)|*.exe", "Programs (*.exe)|*.exe"),
        };
        if (dialog.ShowDialog(this) == true) GameExeBox.Text = Path.GetFileName(dialog.FileName);
    }

    async void AddGame_Click(object sender, RoutedEventArgs e)
    {
        var text = GameExeBox.Text;
        if (string.IsNullOrWhiteSpace(text))
        {
            SetStatus(L.T("Digite o nome do .exe do jogo (ex.: cs2.exe) ou clique em Escolher .exe.", "Type the game .exe name (e.g. cs2.exe) or click Choose .exe."), error: true);
            return;
        }
        await RunAsync(L.T("Adicionando jogo", "Adding game"), async () =>
        {
            await EnsureSafetyNetAsync();
            var exe = GamePriorityService.Normalize(text);
            await _games.AddAsync(exe);
            GameExeBox.Text = "";
            RefreshGames();
            UpdateBackupInfo();
            return L.T($"{exe} vai abrir sempre com prioridade alta (vale a partir da próxima vez que o jogo abrir).", $"{exe} will always open with high priority (from the next time the game opens).");
        });
    }

    async void RemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string exe }) return;
        await RunAsync(L.T("Removendo jogo", "Removing game"), () =>
        {
            _games.Remove(exe);
            RefreshGames();
            UpdateBackupInfo();
            return Task.FromResult(L.T($"{exe} volta à prioridade normal.", $"{exe} is back to normal priority."));
        });
    }

    void OpenHistory_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(History.FilePath)) History.Add(L.T("Histórico criado.", "History created."));
        Process.Start(new ProcessStartInfo(History.FilePath) { UseShellExecute = true });
    }

    // ================= ajustes =================

    async void Tweak_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Tweak t }) return;
        bool want = t.IsOn; // o clique já inverteu
        t.IsIdle = false;

        await RunAsync(want ? L.T($"Aplicando: {t.Title}", $"Applying: {t.Title}") : L.T($"Desfazendo: {t.Title}", $"Undoing: {t.Title}"), async () =>
        {
            if (want) await EnsureSafetyNetAsync();
            if (want) await _optimizer.ApplyAsync(t);
            else await _optimizer.RevertAsync(t);
            return want ? L.T($"Aplicado: {t.Title}.", $"Applied: {t.Title}.") : L.T($"Desfeito: {t.Title}.", $"Undone: {t.Title}.");
        });

        t.IsOn = await OptimizerService.IsAppliedAsync(t); // sempre mostra o estado real
        t.IsIdle = true;
        UpdateActiveCount();
        UpdateBackupInfo();
        if (t.Section == TweakSection.Energia) await RefreshPlansAsync();
    }

    async void Boost_Click(object sender, RoutedEventArgs e)
    {
        await RunAsync(L.T("Otimizando", "Optimizing"), async () =>
        {
            await EnsureSafetyNetAsync();
            var log = new List<string>();

            foreach (var t in _optimizer.Tweaks.Where(t => t.Recommended))
            {
                SetStatus(L.T($"Aplicando: {t.Title}…", $"Applying: {t.Title}…"), working: true);
                try
                {
                    if (await OptimizerService.IsAppliedAsync(t)) log.Add(L.T($"•  {t.Title} (já estava ativo)", $"•  {t.Title} (was already on)"));
                    else
                    {
                        await _optimizer.ApplyAsync(t);
                        log.Add($"✓  {t.Title}");
                    }
                }
                catch (Exception ex) { log.Add($"✗  {t.Title}: {ex.Message}"); }
                t.IsOn = await OptimizerService.IsAppliedAsync(t);
            }

            SetStatus(L.T("Limpando temporários…", "Cleaning temp files…"), working: true);
            var clean = await CleanerService.CleanAsync(_cleaner.Targets.Where(x => x.Id is "temp-user" or "temp-win"));
            log.Add(L.T($"✓  Temporários: {CleanerService.FormatBytes(clean.Freed)} liberados " +
                        $"({clean.Files} arquivos, {clean.Skipped} em uso ignorados)",
                        $"✓  Temp files: {CleanerService.FormatBytes(clean.Freed)} freed " +
                        $"({clean.Files} files, {clean.Skipped} in use skipped)"));

            SetStatus(L.T("Liberando memória em espera…", "Freeing standby memory…"), working: true);
            var (ok, freed, error) = await MemoryService.PurgeStandbyAsync();
            log.Add(ok ? L.T($"✓  Memória em espera liberada (+{CleanerService.FormatBytes(freed)} livres)", $"✓  Standby memory freed (+{CleanerService.FormatBytes(freed)} free)")
                       : L.T($"✗  Memória em espera: {error}", $"✗  Standby memory: {error}"));

            try
            {
                await NetworkService.FlushDnsAsync();
                log.Add(L.T("✓  Cache DNS limpo", "✓  DNS cache flushed"));
            }
            catch (Exception ex) { log.Add("✗  " + ex.Message); }

            BoostLog.Text = string.Join("\n", log);
            BoostLogCard.Visibility = Visibility.Visible;
            UpdateActiveCount();
            UpdateBackupInfo();
            await RefreshPlansAsync();
            return L.T("Otimização concluída. Reinicie o PC para que todos os ajustes valham.", "Optimization done. Restart the PC so every setting takes effect.");
        });
    }

    // ================= energia =================

    async void PlanActivate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string guid }) return;
        await RunAsync(L.T("Trocando o plano de energia", "Switching power plan"), async () =>
        {
            await _power.ActivateAsync(guid);
            await RefreshPlansAsync();
            await _optimizer.RefreshAsync();
            UpdateActiveCount();
            return L.T("Plano de energia trocado.", "Power plan switched.");
        });
    }

    async void RefreshPlans_Click(object sender, RoutedEventArgs e)
        => await RunAsync(L.T("Lendo planos de energia", "Reading power plans"), async () =>
        {
            await RefreshPlansAsync();
            return L.T("Lista de planos atualizada.", "Plan list refreshed.");
        });

    // ================= rede =================

    async void Dns_Click(object sender, RoutedEventArgs e)
    {
        var preset = (sender as FrameworkElement)?.Tag switch
        {
            "cloudflare" => DnsPreset.Cloudflare,
            "google" => DnsPreset.Google,
            _ => DnsPreset.Automatic,
        };
        await RunAsync(L.T("Trocando o DNS", "Changing DNS"), async () =>
        {
            await EnsureSafetyNetAsync();
            await _network.SetDnsAsync(preset);
            DnsCurrent.Text = NetworkService.CurrentDnsLabel();
            return L.T("DNS trocado: ", "DNS changed: ") + DnsCurrent.Text + ".";
        });
    }

    async void FlushDns_Click(object sender, RoutedEventArgs e)
        => await RunAsync(L.T("Limpando o cache DNS", "Flushing DNS cache"), async () =>
        {
            await NetworkService.FlushDnsAsync();
            return L.T("Cache DNS limpo.", "DNS cache flushed.");
        });

    async void RenewIp_Click(object sender, RoutedEventArgs e)
        => await RunAsync(L.T("Renovando o IP (a internet cai por alguns segundos)", "Renewing IP (internet drops for a few seconds)"), async () =>
        {
            await NetworkService.RenewIpAsync();
            DnsCurrent.Text = NetworkService.CurrentDnsLabel();
            return L.T("IP renovado.", "IP renewed.");
        });

    async void Winsock_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            L.T("Resetar o Winsock corrige problemas de conexão, mas só vale depois de reiniciar o PC. Continuar?", "Resetting Winsock fixes connection problems, but only takes effect after restarting the PC. Continue?"),
            "VeloxBoost", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        await RunAsync(L.T("Resetando o Winsock", "Resetting Winsock"), async () =>
        {
            await NetworkService.ResetWinsockAsync();
            return L.T("Winsock resetado. Reinicie o PC.", "Winsock reset. Restart the PC.");
        });
    }

    async void Ping_Click(object sender, RoutedEventArgs e)
        => await RunAsync(L.T("Medindo o ping", "Measuring ping"), async () =>
        {
            var report = await NetworkService.PingReportAsync();
            PingResult.Text = report;
            BoostLog.Text = L.T("Ping (média de 4):\n", "Ping (average of 4):\n") + report;
            BoostLogCard.Visibility = Visibility.Visible;
            return L.T("Ping medido.", "Ping measured.");
        });

    // ================= limpeza e memória =================

    async void Analyze_Click(object sender, RoutedEventArgs e)
        => await RunAsync(L.T("Analisando", "Analyzing"), async () =>
        {
            long total = 0;
            foreach (var t in _cleaner.Targets)
            {
                var size = await CleanerService.MeasureAsync(t);
                t.SizeText = CleanerService.FormatBytes(size);
                if (t.IsChecked) total += size;
            }
            CleanResultText.Text = L.T($"Selecionados: {CleanerService.FormatBytes(total)} para limpar.", $"Selected: {CleanerService.FormatBytes(total)} to clean.");
            return L.T("Análise concluída.", "Analysis done.");
        });

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var selected = _cleaner.Targets.Where(t => t.IsChecked).ToList();
        if (selected.Count == 0)
        {
            SetStatus(L.T("Marque pelo menos um item para limpar.", "Check at least one item to clean."), error: true);
            return;
        }
        await RunAsync(L.T("Limpando", "Cleaning"), async () =>
        {
            var r = await CleanerService.CleanAsync(selected);
            foreach (var t in _cleaner.Targets)
                t.SizeText = CleanerService.FormatBytes(await CleanerService.MeasureAsync(t));
            CleanResultText.Text = L.T($"{CleanerService.FormatBytes(r.Freed)} liberados · {r.Files} arquivos apagados · " +
                                       $"{r.Skipped} em uso foram ignorados.",
                                       $"{CleanerService.FormatBytes(r.Freed)} freed · {r.Files} files deleted · " +
                                       $"{r.Skipped} in use were skipped.");
            return L.T($"Limpeza concluída: {CleanerService.FormatBytes(r.Freed)} liberados.", $"Cleanup done: {CleanerService.FormatBytes(r.Freed)} freed.");
        });
    }

    async void Memory_Click(object sender, RoutedEventArgs e)
        => await RunAsync(L.T("Liberando memória em espera", "Freeing standby memory"), async () =>
        {
            var (ok, freed, error) = await MemoryService.PurgeStandbyAsync();
            UpdateMonitor();
            if (!ok) throw new InvalidOperationException(L.T("Não deu para liberar a memória: ", "Could not free memory: ") + error);
            return L.T($"Memória em espera liberada: +{CleanerService.FormatBytes(freed)} livres.", $"Standby memory freed: +{CleanerService.FormatBytes(freed)} free.");
        });

    // ================= backup =================

    async void RestorePoint_Click(object sender, RoutedEventArgs e)
        => await RunAsync(L.T("Criando ponto de restauração (pode levar até 1 minuto)", "Creating restore point (may take up to 1 minute)"), async () =>
        {
            var (ok, message) = await _backup.CreateRestorePointAsync();
            UpdateBackupInfo();
            if (!ok) throw new InvalidOperationException(message);
            return message;
        });

    void OpenBackups_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(BackupService.DataDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{BackupService.DataDir}\"") { UseShellExecute = true });
    }

    async void RestoreDefaults_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            L.T("Isso desfaz tudo que o VeloxBoost mudou: registro, plano de energia, hibernação, telemetria, DNS, placa de rede, inicialização, serviços e prioridades de jogo voltam a " +
                "ser como eram antes.\n\nContinuar?",
                "This undoes everything VeloxBoost changed: registry, power plan, hibernation, telemetry, DNS, network adapter, startup, services and game priorities go back " +
                "to how they were before.\n\nContinue?"),
            L.T("Restaurar padrões do Windows", "Restore Windows defaults"), MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        await RunAsync(L.T("Restaurando padrões", "Restoring defaults"), async () =>
        {
            var message = await _optimizer.RestoreDefaultsAsync();
            await RefreshAllAsync();
            if (ServiceList.ItemsSource != null) await LoadServicesAsync();
            return message;
        });
    }

    // ================= teste de captura (VELOX_SNAPSHOT_DIR) =================

    public async Task SaveSnapshotsAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        await Task.Delay(2500); // deixa o Loaded ler o estado do sistema
        string[] names = ["1-inicio", "2-sistema", "3-energia", "4-rede", "5-programas", "6-limpeza"];
        for (int i = 0; i < _nav.Length; i++)
        {
            _nav[i].IsChecked = true;
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(_pages[i] == PagePrograms ? 5000 : 300);
            await SaveShotAsync(folder, names[i]);

            if (_pages[i] == PagePrograms)
            {
                // Segunda captura rolada até a lista de serviços do fabricante.
                var pos = ServiceList.TransformToAncestor((Visual)PagePrograms.Content).Transform(new Point(0, 0));
                PagePrograms.ScrollToVerticalOffset(pos.Y - 120);
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                await Task.Delay(300);
                await SaveShotAsync(folder, names[i] + "-servicos");
                PagePrograms.ScrollToTop();
            }
        }
    }

    Task SaveShotAsync(string folder, string name) => SaveShotAsync(this, folder, name);

    internal static async Task SaveShotAsync(Window window, string folder, string name)
    {
        if (window.Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(window);
        var bmp = new RenderTargetBitmap(
            (int)(root.ActualWidth * dpi.DpiScaleX), (int)(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        await using var fs = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(fs);
    }
}
