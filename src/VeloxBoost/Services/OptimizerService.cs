using VeloxBoost.Models;
using static VeloxBoost.Services.RegSetting;

namespace VeloxBoost.Services;

/// <summary>Lista de ajustes, aplicar/desfazer cada um e restaurar tudo.</summary>
public sealed class OptimizerService
{
    const string SystemProfile = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    const string GamesTask = SystemProfile + @"\Tasks\Games";
    const string DiagTrackKey = @"SYSTEM\CurrentControlSet\Services\DiagTrack";
    const string PowerKey = @"SYSTEM\CurrentControlSet\Control\Power";
    const string GameBarKey = @"Software\Microsoft\GameBar";

    readonly BackupService _backup;
    readonly PowerService _power;
    readonly NetworkService _network;

    public IReadOnlyList<Tweak> Tweaks { get; }

    public OptimizerService(BackupService backup, PowerService power, NetworkService network)
    {
        _backup = backup;
        _power = power;
        _network = network;
        Tweaks = BuildTweaks();
    }

    static Func<IReadOnlyList<RegSetting>> Fixed(params RegSetting[] s) => () => s;

    List<Tweak> BuildTweaks() =>
    [
        // ---------------- Sistema & FPS ----------------
        new Tweak
        {
            Id = "mmcss", Section = TweakSection.Sistema, Recommended = true,
            Title = "Prioridade de jogos (MMCSS)",
            Description = "O agendador multimídia do Windows reserva menos CPU para tarefas de fundo e dá prioridade " +
                          "alta de CPU, GPU e disco aos jogos.",
            Warning = "Vale por completo depois de reiniciar o PC.",
            Settings = Fixed(
                Dword(RegHive.HKLM, SystemProfile, "SystemResponsiveness", 0, 20),
                Dword(RegHive.HKLM, GamesTask, "GPU Priority", 8, 8),
                Dword(RegHive.HKLM, GamesTask, "Priority", 6, 2),
                Str(RegHive.HKLM, GamesTask, "Scheduling Category", "High", "Medium"),
                Str(RegHive.HKLM, GamesTask, "SFIO Priority", "High", "Normal")),
        },
        new Tweak
        {
            Id = "gamedvr", Section = TweakSection.Sistema, Recommended = true,
            Title = "Desligar Game DVR (gravação em segundo plano)",
            Description = "Para a gravação automática da Xbox Game Bar, que fica capturando a tela enquanto você joga.",
            Settings = Fixed(
                Dword(RegHive.HKCU, @"System\GameConfigStore", "GameDVR_Enabled", 0, 1),
                Dword(RegHive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, null),
                Dword(RegHive.HKLM, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0, null)),
        },
        new Tweak
        {
            Id = "gamemode", Section = TweakSection.Sistema, Recommended = true,
            Title = "Modo de Jogo do Windows ligado",
            Description = "Quando um jogo está aberto, o Windows segura atualizações e dá preferência ao jogo. " +
                          "Já vem ligado na maioria dos PCs.",
            // Sem o valor no registro, o Windows considera o Modo de Jogo ligado.
            CheckCustom = () => Task.FromResult(Reg.Read(RegHive.HKCU, GameBarKey, "AutoGameModeEnabled") is not 0),
            ApplyCustom = () => _backup.ApplyAsync(Dword(RegHive.HKCU, GameBarKey, "AutoGameModeEnabled", 1, null)),
            RevertCustom = () => _backup.ApplyAsync(Dword(RegHive.HKCU, GameBarKey, "AutoGameModeEnabled", 0, null)),
        },
        new Tweak
        {
            Id = "mouse", Section = TweakSection.Sistema, Recommended = true,
            Title = "Mouse 1:1 (sem aceleração)",
            Description = "Desliga \"Aumentar precisão do ponteiro\": o cursor anda sempre a mesma distância para o mesmo " +
                          "movimento da mão. Vale na hora.",
            Settings = Fixed(
                Str(RegHive.HKCU, @"Control Panel\Mouse", "MouseSpeed", "0", "1"),
                Str(RegHive.HKCU, @"Control Panel\Mouse", "MouseThreshold1", "0", "6"),
                Str(RegHive.HKCU, @"Control Panel\Mouse", "MouseThreshold2", "0", "10")),
            AfterApply = LiveSettings.ApplyMouseFromRegistry,
            AfterRevert = LiveSettings.ApplyMouseFromRegistry,
        },
        new Tweak
        {
            Id = "priosep", Section = TweakSection.Sistema, Recommended = true,
            Title = "Prioridade para a janela em primeiro plano",
            Description = "Win32PrioritySeparation = 0x26: fatias de tempo curtas e mais CPU para o programa que está na " +
                          "frente (o jogo). Vale na hora.",
            Settings = Fixed(Dword(RegHive.HKLM, @"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation", 0x26, 2)),
        },

        // ---------------- Placa de vídeo ----------------
        new Tweak
        {
            Id = "windowed", Section = TweakSection.Gpu, Recommended = true,
            Title = "Otimizações para jogos em janela",
            Description = "Opção oficial do Windows: jogos em janela ou tela cheia sem bordas usam o mesmo caminho rápido " +
                          "da tela cheia, com menos atraso de imagem.",
            CheckCustom = () => Task.FromResult(DxValue("SwapEffectUpgradeEnable") == "1"),
            ApplyCustom = () => SetDxAsync("SwapEffectUpgradeEnable", "1"),
            RevertCustom = () => RevertDxAsync("SwapEffectUpgradeEnable"),
        },
        new Tweak
        {
            Id = "hags", Section = TweakSection.Gpu,
            Title = "Agendamento de GPU acelerado por hardware (HAGS)",
            Description = "A placa de vídeo organiza o próprio trabalho, tirando carga do processador. É obrigatório para " +
                          "o Frame Generation da NVIDIA (DLSS 3).",
            Warning = "Precisa reiniciar. Só funciona em placas compatíveis (NVIDIA GTX 1000+, AMD RX 5000+, Intel Arc). " +
                      "Em alguns jogos pode piorar: teste com e sem.",
            Settings = Fixed(Dword(RegHive.HKLM, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2, null)),
        },

        // ---------------- Debloat seguro ----------------
        new Tweak
        {
            Id = "telemetry", Section = TweakSection.Debloat,
            Title = "Desligar telemetria (DiagTrack)",
            Description = "Para e desativa o serviço que envia dados de uso para a Microsoft.",
            Settings = Fixed(
                Dword(RegHive.HKLM, DiagTrackKey, "Start", 4, 2),
                Dword(RegHive.HKLM, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0, null)),
            AfterApply = async () => await ProcessRunner.ToolAsync("sc.exe", "stop DiagTrack", 30_000),
            AfterRevert = StartDiagTrackIfAutomatic,
        },
        new Tweak
        {
            Id = "hibernate", Section = TweakSection.Debloat,
            Title = "Desligar hibernação",
            Description = "Apaga o arquivo hiberfil.sys e libera vários GB no disco C:.",
            Warning = "Também desliga a Inicialização Rápida do Windows.",
            CheckCustom = () => Task.FromResult(Reg.Read(RegHive.HKLM, PowerKey, "HibernateEnabled") is 0),
            ApplyCustom = DisableHibernateAsync,
            RevertCustom = EnableHibernateAsync,
        },
        new Tweak
        {
            Id = "visual", Section = TweakSection.Debloat,
            Title = "Desligar transparência e animações de janela",
            Description = "Menos trabalho para a GPU na área de trabalho. Vale na hora.",
            Settings = Fixed(
                Dword(RegHive.HKCU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0, 1),
                Str(RegHive.HKCU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "0", "1")),
            AfterApply = LiveSettings.ApplyVisualFromRegistry,
            AfterRevert = LiveSettings.ApplyVisualFromRegistry,
        },

        // ---------------- Energia ----------------
        new Tweak
        {
            Id = "power", Section = TweakSection.Energia, Recommended = true,
            Title = "Plano Desempenho Máximo",
            Description = "Cria e ativa o plano oculto \"Desempenho Máximo\" do Windows, sem suspensão seletiva de USB e sem " +
                          "economia de energia no PCI Express. Desligar volta ao plano que você usava.",
            Warning = "Em notebook, gasta mais bateria. Use na tomada.",
            CheckCustom = _power.IsMaxPerformanceActiveAsync,
            ApplyCustom = _power.EnableMaxPerformanceAsync,
            RevertCustom = _power.RestoreAsync,
        },

        // ---------------- Rede ----------------
        new Tweak
        {
            Id = "nagle", Section = TweakSection.Rede, Recommended = true,
            Title = "Desligar o algoritmo de Nagle",
            Description = "TcpAckFrequency = 1 e TCPNoDelay = 1 nas placas de rede ativas: pacotes TCP saem na hora, sem " +
                          "esperar juntar.",
            Warning = "Só afeta jogos que usam TCP. A maioria dos jogos de tiro usa UDP.",
            Settings = NetworkService.NagleSettings,
            Owns = NetworkService.OwnsNagleId,
        },
        new Tweak
        {
            Id = "throttle", Section = TweakSection.Rede, Recommended = true,
            Title = "Sem limite de rede para multimídia",
            Description = "NetworkThrottlingIndex = desligado: o Windows para de limitar o tráfego de rede enquanto toca " +
                          "áudio ou vídeo.",
            Warning = "Vale por completo depois de reiniciar o PC.",
            Settings = Fixed(Dword(RegHive.HKLM, SystemProfile, "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), 10)),
        },
        new Tweak
        {
            Id = "eee", Section = TweakSection.Rede,
            Title = "Desligar economia de energia da placa de rede",
            Description = "Desliga Energy-Efficient Ethernet, Green Ethernet e parecidos no driver da placa: o cabo fica sempre " +
                          "em velocidade cheia, sem \"cochilar\" entre pacotes, o que pode causar pequenos picos de ping.",
            Warning = "A internet cai por alguns segundos enquanto a placa reinicia. Só existe em placas com cabo.",
            Settings = NetworkService.PowerSavingSettings,
            Owns = NetworkService.OwnsPowerSavingId,
            AfterApply = NetworkService.RestartPowerSavingAdaptersAsync,
            AfterRevert = NetworkService.RestartPowerSavingAdaptersAsync,
        },
        new Tweak
        {
            Id = "delivery", Section = TweakSection.Rede, Recommended = true,
            Title = "Não enviar atualizações para outros PCs",
            Description = "Desliga o compartilhamento da Otimização de Entrega: o Windows Update para de usar a sua internet " +
                          "para mandar pedaços de atualização a outros computadores. As suas atualizações continuam normais.",
            Settings = Fixed(Dword(RegHive.HKLM, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0, null)),
        },
    ];

    // ----- DirectXUserGlobalSettings é uma lista "Chave=valor;Chave=valor;" compartilhada com o Windows -----
    const string DxKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
    const string DxName = "DirectXUserGlobalSettings";

    static Dictionary<string, string> ParseDx() =>
        ((Reg.Read(RegHive.HKCU, DxKey, DxName) as string) ?? "")
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.Split('=', 2))
        .Where(p => p.Length == 2)
        .GroupBy(p => p[0], StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.Last()[1], StringComparer.OrdinalIgnoreCase);

    static string JoinDx(Dictionary<string, string> d) => string.Concat(d.Select(kv => $"{kv.Key}={kv.Value};"));

    static string? DxValue(string name) => ParseDx().GetValueOrDefault(name);

    static RegSetting DxSetting(string value) => Str(RegHive.HKCU, DxKey, DxName, value, null);

    async Task SetDxAsync(string name, string value)
    {
        var d = ParseDx();
        d[name] = value;
        await _backup.ApplyAsync(DxSetting(JoinDx(d)));
    }

    Task RevertDxAsync(string name)
    {
        var setting = DxSetting("");
        if (_backup.IsTracked(setting.Id))
        {
            _backup.Restore(setting.Id);
            return Task.CompletedTask;
        }
        var d = ParseDx();
        d.Remove(name);
        if (d.Count == 0) Reg.Delete(RegHive.HKCU, DxKey, DxName);
        else Reg.Write(DxSetting(JoinDx(d)));
        return Task.CompletedTask;
    }

    static async Task StartDiagTrackIfAutomatic()
    {
        if (Reg.Read(RegHive.HKLM, DiagTrackKey, "Start") is 2)
            await ProcessRunner.ToolAsync("sc.exe", "start DiagTrack", 30_000);
    }

    static readonly RegSetting HibernateValue = Dword(RegHive.HKLM, PowerKey, "HibernateEnabled", 0, null);

    async Task DisableHibernateAsync()
    {
        if (_backup.State.HibernateWasOn is null)
        {
            _backup.State.HibernateWasOn = Reg.Read(RegHive.HKLM, PowerKey, "HibernateEnabled") is not 0;
            _backup.Save();
        }
        await _backup.TrackAsync(HibernateValue); // para voltar o registro exatamente como era
        var r = await ProcessRunner.ToolAsync("powercfg.exe", "/hibernate off", 60_000);
        if (!r.Ok) throw new InvalidOperationException("Falha ao desligar a hibernação: " + r.Text);
    }

    async Task EnableHibernateAsync()
    {
        var r = await ProcessRunner.ToolAsync("powercfg.exe", "/hibernate on", 60_000);
        if (!r.Ok) throw new InvalidOperationException("Falha ao ligar a hibernação: " + r.Text);
        _backup.Restore(HibernateValue.Id);
        _backup.State.HibernateWasOn = null;
        _backup.Save();
    }

    public static async Task<bool> IsAppliedAsync(Tweak t)
    {
        try
        {
            if (t.CheckCustom != null) return await t.CheckCustom();
            var s = t.Settings();
            return s.Count > 0 && s.All(Reg.Matches);
        }
        catch { return false; }
    }

    public async Task RefreshAsync()
    {
        foreach (var t in Tweaks) t.IsOn = await IsAppliedAsync(t);
    }

    public async Task ApplyAsync(Tweak t)
    {
        if (t.ApplyCustom != null)
        {
            await t.ApplyCustom();
            return;
        }
        var settings = t.Settings();
        if (settings.Count == 0)
            throw new InvalidOperationException("Este ajuste não se aplica a este PC (nenhuma placa de rede compatível encontrada).");
        foreach (var s in settings) await _backup.ApplyAsync(s);
        if (t.AfterApply != null) await t.AfterApply();
    }

    public async Task RevertAsync(Tweak t)
    {
        if (t.RevertCustom != null)
        {
            await t.RevertCustom();
            return;
        }
        foreach (var s in t.Settings()) _backup.RevertSetting(s);
        if (t.Owns != null)
            foreach (var id in _backup.State.Registry.Keys.Where(t.Owns).ToList()) _backup.Restore(id);
        if (t.AfterRevert != null) await t.AfterRevert();
    }

    /// <summary>Desfaz tudo que o VeloxBoost mudou, usando os valores originais guardados.</summary>
    public async Task<string> RestoreDefaultsAsync()
    {
        var notes = new List<string>();

        // Primeiro o que usa ferramentas do Windows (elas reescrevem o registro); depois os valores guardados.
        if (_backup.State.HibernateWasOn == true)
        {
            await EnableHibernateAsync();
            notes.Add("hibernação religada");
        }
        else if (_backup.State.HibernateWasOn == false)
        {
            _backup.State.HibernateWasOn = null;
            _backup.Save();
        }

        if (_backup.State.CreatedPowerScheme != null || _backup.State.OriginalPowerScheme != null)
        {
            await _power.RestoreAsync();
            notes.Add("plano de energia anterior");
        }

        if (_backup.State.OriginalDns.Count > 0)
        {
            await _network.RestoreDnsAsync();
            notes.Add("DNS original");
        }

        int services = await VendorServices.RestoreAllAsync(_backup);
        if (services > 0) notes.Add($"{services} serviço(s) com o início original");

        bool adapters = _backup.State.Registry.Keys.Any(NetworkService.OwnsPowerSavingId);

        var (ok, failed) = _backup.RestoreAllRegistry();
        notes.Insert(0, $"{ok} valores de registro restaurados" + (failed > 0 ? $" ({failed} falharam)" : ""));

        if (adapters)
        {
            await NetworkService.RestartPowerSavingAdaptersAsync();
            notes.Add("economia de energia da placa de rede");
        }

        await LiveSettings.ApplyMouseFromRegistry();
        await LiveSettings.ApplyVisualFromRegistry();
        await StartDiagTrackIfAutomatic();

        await RefreshAsync();
        return "Padrões restaurados: " + string.Join(", ", notes) + ". Reinicie o PC para concluir.";
    }
}
