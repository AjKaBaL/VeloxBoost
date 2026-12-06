using System.Diagnostics;
using Microsoft.Win32;
using VeloxBoost.Models;

namespace VeloxBoost.Services;

// =====================================================================
//  Programas que iniciam com o Windows
// =====================================================================

public sealed class StartupItem : Observable
{
    public required string Name { get; init; }
    public required string Command { get; init; }
    public required string Source { get; init; }
    public required RegHive ApprovedHive { get; init; }
    public required string ApprovedPath { get; init; }

    static readonly string[] Essential = ["vanguard", "faceit", "easyanticheat", "battleye", "securityhealth", "windowsdefender"];

    /// <summary>Anti-cheat e antivírus: desligar quebra jogos ou a proteção do PC.</summary>
    public string? Warning => Essential.Any(e => (Name + " " + Command).Contains(e, StringComparison.OrdinalIgnoreCase))
        ? L.T("Anti-cheat ou segurança: deixe ligado (sem ele o jogo ou a proteção do PC não funcionam).", "Anti-cheat or security: keep it on (without it the game or the PC protection will not work).")
        : null;
    public bool HasWarning => Warning != null;

    bool _isOn;
    public bool IsOn { get => _isOn; set => Set(ref _isOn, value); }

    bool _isIdle = true;
    public bool IsIdle { get => _isIdle; set => Set(ref _isIdle, value); }
}

/// <summary>
/// Liga/desliga itens de inicialização do mesmo jeito que o Gerenciador de Tarefas (chaves StartupApproved):
/// o item continua lá, só não abre. Tudo é guardado no backup e volta com "Restaurar padrões".
/// </summary>
public sealed class StartupService(BackupService backup)
{
    const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Run32Path = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public static List<StartupItem> List()
    {
        var items = new List<StartupItem>();
        AddRun(items, RegHive.HKCU, RunPath, $@"{Approved}\Run", L.T("Usuário", "Current user"));
        AddRun(items, RegHive.HKLM, RunPath, $@"{Approved}\Run", L.T("Todos os usuários", "All users"));
        AddRun(items, RegHive.HKLM, Run32Path, $@"{Approved}\Run32", L.T("Todos os usuários (32 bits)", "All users (32-bit)"));
        AddFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.Startup), RegHive.HKCU, L.T("Pasta Inicializar", "Startup folder"));
        AddFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), RegHive.HKLM, L.T("Pasta Inicializar (todos)", "Startup folder (all users)"));
        return items.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static void AddRun(List<StartupItem> items, RegHive hive, string runPath, string approvedPath, string source)
    {
        using var key = Reg.Base(hive).OpenSubKey(runPath);
        if (key == null) return;
        foreach (var name in key.GetValueNames().Where(n => n.Length > 0))
        {
            items.Add(new StartupItem
            {
                Name = name,
                Command = key.GetValue(name)?.ToString() ?? "",
                Source = source,
                ApprovedHive = hive,
                ApprovedPath = approvedPath,
                IsOn = IsEnabled(hive, approvedPath, name),
            });
        }
    }

    static void AddFolder(List<StartupItem> items, string folder, RegHive hive, string source)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(file);
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            items.Add(new StartupItem
            {
                Name = name,
                Command = file,
                Source = source,
                ApprovedHive = hive,
                ApprovedPath = $@"{Approved}\StartupFolder",
                IsOn = IsEnabled(hive, $@"{Approved}\StartupFolder", name),
            });
        }
    }

    /// <summary>Sem marca = ligado. Primeiro byte ímpar (0x03) = desligado pelo usuário.</summary>
    static bool IsEnabled(RegHive hive, string approvedPath, string name)
        => Reg.Read(hive, approvedPath, name) is not byte[] { Length: > 0 } data || (data[0] & 1) == 0;

    public static bool IsEnabled(StartupItem item) => IsEnabled(item.ApprovedHive, item.ApprovedPath, item.Name);

    public async Task SetEnabledAsync(StartupItem item, bool enabled)
    {
        // Religando algo que o VeloxBoost desligou: volta exatamente ao que estava antes.
        var id = new RegSetting(item.ApprovedHive, item.ApprovedPath, item.Name, RegistryValueKind.Binary, Array.Empty<byte>(), null).Id;
        if (enabled && backup.IsTracked(id))
        {
            backup.Restore(id);
            if (IsEnabled(item)) return;
        }

        var data = new byte[12];
        data[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        await backup.ApplyAsync(new RegSetting(item.ApprovedHive, item.ApprovedPath, item.Name, RegistryValueKind.Binary, data, null));
    }
}

// =====================================================================
//  Programas pesados abertos agora
// =====================================================================

public sealed class ProcItem : Observable
{
    public required string ProcessName { get; init; }
    public required string Title { get; init; }
    public required IReadOnlyList<int> Pids { get; init; }
    public long Ram { get; init; }
    public double Cpu { get; init; }
    public string RamText => CleanerService.FormatBytes(Ram);
    public string CpuText => $"{Cpu:0.0}% CPU";
    public string Detail => Pids.Count > 1 ? L.T($"{ProcessName}.exe · {Pids.Count} processos", $"{ProcessName}.exe · {Pids.Count} processes") : $"{ProcessName}.exe";

    bool _isChecked;
    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }
}

public static class ProcessService
{
    // Partes do Windows e drivers que nunca devem aparecer na lista.
    static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry", "Secure System", "Memory Compression", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "LsaIso", "svchost", "fontdrvhost", "dwm", "explorer", "sihost", "ctfmon", "conhost",
        "dllhost", "taskhostw", "RuntimeBroker", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
        "SearchApp", "SearchIndexer", "TextInputHost", "SecurityHealthSystray", "SecurityHealthService", "MsMpEng",
        "NisSrv", "audiodg", "spoolsv", "WmiPrvSE", "WUDFHost", "dasHost", "smartscreen", "ApplicationFrameHost",
        "SystemSettings", "LockApp", "UserOOBEBroker", "backgroundTaskHost", "msedgewebview2", "nvcontainer",
        "NVDisplay.Container", "atieclxx", "atiesrxx", "amdfendrsr", "igfxEM", "AggregatorHost", "MoUsoCoreWorker",
        "SgrmBroker", "vmmem", "vmmemWSL", "CompPkgSrv", "VeloxBoost", "SearchProtocolHost", "SearchFilterHost",
        "ShellHost", "Widgets", "WidgetService", "CrossDeviceResume", "SystemSettingsBroker",
    };

    /// <summary>Programas do usuário que mais usam RAM, agrupados por nome (ex.: todos os chrome.exe juntos).</summary>
    public static Task<List<ProcItem>> TopAsync(int take = 15) => Task.Run(async () =>
    {
        int session, self;
        using (var me = Process.GetCurrentProcess()) { session = me.SessionId; self = me.Id; }
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        var first = new Dictionary<int, TimeSpan>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.SessionId != session || p.Id == self || Protected.Contains(p.ProcessName)) continue;
                try { first[p.Id] = p.TotalProcessorTime; } catch { /* sem acesso */ }
            }
        }

        var sw = Stopwatch.StartNew();
        await Task.Delay(1000);
        double elapsedMs = sw.Elapsed.TotalMilliseconds * Environment.ProcessorCount;

        var rows = new List<(string name, string title, int pid, long ram, double cpu)>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (!first.TryGetValue(p.Id, out var t0)) continue;
                try
                {
                    var path = p.MainModule?.FileName ?? "";
                    if (path.StartsWith(windowsDir, StringComparison.OrdinalIgnoreCase)) continue;
                    var title = p.MainModule?.FileVersionInfo.FileDescription;
                    double cpu = (p.TotalProcessorTime - t0).TotalMilliseconds / elapsedMs * 100;
                    rows.Add((p.ProcessName, string.IsNullOrWhiteSpace(title) ? p.ProcessName : title.Trim(), p.Id,
                        p.WorkingSet64, cpu));
                }
                catch { /* fechou no meio ou sem acesso */ }
            }
        }

        return rows.GroupBy(r => r.name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcItem
            {
                ProcessName = g.Key,
                Title = g.First().title,
                Pids = g.Select(r => r.pid).ToList(),
                Ram = g.Sum(r => r.ram),
                Cpu = Math.Clamp(g.Sum(r => r.cpu), 0, 100),
            })
            .OrderByDescending(i => i.Ram)
            .Take(take)
            .ToList();
    });

    /// <summary>Pede para fechar (como clicar no X); quem não fechar em 4 s é encerrado.</summary>
    public static async Task<(int closed, int failed)> CloseAsync(IEnumerable<ProcItem> items)
    {
        var pids = items.SelectMany(i => i.Pids).ToList();
        foreach (var pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow();
            }
            catch { /* já fechou */ }
        }
        await Task.Delay(4000);

        int closed = 0, failed = 0;
        foreach (var pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000);
                closed++;
            }
            catch (ArgumentException) { closed++; } // já tinha fechado
            catch { failed++; }
        }
        return (closed, failed);
    }
}

// =====================================================================
//  Prioridade alta por jogo (Image File Execution Options)
// =====================================================================

public sealed class GamePriorityService(BackupService backup)
{
    const string Ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    const int High = 3;

    static RegSetting SettingFor(string exe)
        => RegSetting.Dword(RegHive.HKLM, $@"{Ifeo}\{exe}\PerfOptions", "CpuPriorityClass", High, null);

    public static List<string> List()
    {
        using var root = Reg.Base(RegHive.HKLM).OpenSubKey(Ifeo);
        if (root == null) return [];
        return root.GetSubKeyNames()
            .Where(n => Reg.Read(RegHive.HKLM, $@"{Ifeo}\{n}\PerfOptions", "CpuPriorityClass") is High)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string Normalize(string input)
    {
        var exe = Path.GetFileName(input.Trim().Trim('"'));
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe += ".exe";
        if (exe.Length < 5 || exe.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException(L.T("Nome de programa inválido. Use algo como cs2.exe.", "Invalid program name. Use something like cs2.exe."));
        return exe.ToLowerInvariant();
    }

    public async Task AddAsync(string input) => await backup.ApplyAsync(SettingFor(Normalize(input)));

    public void Remove(string exe) => backup.RevertSetting(SettingFor(exe));
}

// =====================================================================
//  Programas do fabricante que mexem no modo de energia
// =====================================================================

public static class OemPowerManager
{
    static readonly (string process, string name)[] Known =
    [
        ("ArmouryCrate", "ASUS Armoury Crate"),
        ("ArmouryCrate.Service", "ASUS Armoury Crate"),
        ("AsusOptimization", "ASUS Optimization"),
        ("MSI.CentralServer", "MSI Center"),
        ("LenovoVantageService", "Lenovo Vantage"),
        ("OmenCommandCenterBackground", "HP OMEN Gaming Hub"),
        ("AWCC", "Alienware Command Center"),
    ];

    public static List<string> Detect()
    {
        var found = new List<string>();
        foreach (var (process, name) in Known)
        {
            var list = Process.GetProcessesByName(process);
            if (list.Length > 0 && !found.Contains(name)) found.Add(name);
            foreach (var p in list) p.Dispose();
        }
        return found;
    }
}

// =====================================================================
//  Histórico de ações
// =====================================================================

public static class History
{
    public static string FilePath => Path.Combine(BackupService.DataDir, "historico.log");

    public static void Add(string text)
    {
        try
        {
            Directory.CreateDirectory(BackupService.DataDir);
            File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text.Replace('\n', ' ')}{Environment.NewLine}");
        }
        catch { /* o histórico nunca pode quebrar uma ação */ }
    }

    public static string Last(int lines)
    {
        try
        {
            if (!File.Exists(FilePath)) return L.T("Nada ainda.", "Nothing yet.");
            var all = File.ReadAllLines(FilePath);
            return string.Join("\n", all.Skip(Math.Max(0, all.Length - lines)).Reverse());
        }
        catch { return L.T("Não deu para ler o histórico.", "Could not read the history."); }
    }
}
