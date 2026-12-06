using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using VeloxBoost.Models;

namespace VeloxBoost.Services;

// =====================================================================
//  Serviços do fabricante (ASUS, MSI, Lenovo, HP, Dell, Acer…)
// =====================================================================

public sealed class ServiceItem : Observable
{
    public required string Name { get; init; }
    public required string DisplayName { get; init; }
    public required string Path { get; init; }
    public bool Running { get; init; }
    public long Ram { get; init; }

    public string Detail => Running
        ? L.T($"Rodando · {CleanerService.FormatBytes(Ram)} de RAM · {Name}", $"Running · {CleanerService.FormatBytes(Ram)} of RAM · {Name}")
        : L.T($"Parado agora · {Name}", $"Stopped now · {Name}");

    // Peças que fazem o notebook funcionar direito (touchpad, teclas Fn, ventoinhas, o próprio painel do fabricante).
    static readonly string[] Essential =
        ["ptp", "touchpad", "hotkey", "optimization", "armourycrate", "cert", "audio", "thermal", "fan", "battery",
         "vantage", "power", "keyboard", "hid", "refreshrate"];

    public string? Warning => Essential.Any(e => Name.Contains(e, StringComparison.OrdinalIgnoreCase))
        ? L.T("Usado pelo touchpad, teclas Fn, ventoinhas ou pelo painel do fabricante: deixe ligado.", "Used by the touchpad, Fn keys, fans or the manufacturer panel: keep it on.")
        : null;
    public bool HasWarning => Warning != null;

    bool _isOn;
    /// <summary>Ligado = abre sozinho com o Windows (Automático). Desligado = Manual.</summary>
    public bool IsOn { get => _isOn; set => Set(ref _isOn, value); }

    bool _isIdle = true;
    public bool IsIdle { get => _isIdle; set => Set(ref _isIdle, value); }
}

/// <summary>
/// Passa serviços do fabricante de Automático para Manual: eles só abrem quando algum programa pedir.
/// Nada é desativado nem apagado, e o tipo de início original fica guardado no backup.
/// </summary>
public sealed partial class VendorServices(BackupService backup)
{
    const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";

    // Pasta ou nome do arquivo com a marca (com maiúsculas, para não pegar "Programa" como "ROG").
    [GeneratedRegex(@"\\(ASUS|ASUSTeK[^\\]*|ASUSACCI|asus\w+\.inf\w*|MSI|Lenovo|HP|HP\w+|OMEN|Dell|Alienware|Acer|GIGABYTE|AORUS|Razer)\\|\\(ROG|Armoury)[ \w]*\\",
        RegexOptions.CultureInvariant)]
    private static partial Regex VendorPath();

    [GeneratedRegex(@"^(ASUS|Asus|ROG|Armoury|MSI|Lenovo|HP|OMEN|Dell|Alienware|Acer|GIGABYTE|AORUS|Razer)\b",
        RegexOptions.CultureInvariant)]
    private static partial Regex VendorName();

    public static RegSetting StartSetting(string name, int value)
        => RegSetting.Dword(RegHive.HKLM, $@"{ServicesKey}\{name}", "Start", value, 2);

    public static RegSetting DelayedSetting(string name)
        => RegSetting.Dword(RegHive.HKLM, $@"{ServicesKey}\{name}", "DelayedAutostart", 0, null);

    sealed record Row(string Name, string DisplayName, string PathName, string StartMode, string State, int ProcessId);

    public static bool IsVendor(string displayName, string path)
        => VendorName().IsMatch(displayName) || VendorPath().IsMatch(path);

    /// <summary>Serviços do fabricante que abrem com o Windows, mais os que o VeloxBoost passou para Manual.</summary>
    public async Task<List<ServiceItem>> ListAsync()
    {
        const string script =
            "$l=@(Get-CimInstance Win32_Service | Select-Object Name,DisplayName,PathName,StartMode,State,ProcessId);" +
            "ConvertTo-Json -InputObject $l -Compress";
        var r = await ProcessRunner.PowerShellAsync(script, 60_000);
        var json = r.Output.Trim();
        if (json.Length == 0) throw new InvalidOperationException(L.T("Não deu para ler os serviços do Windows: ", "Could not read Windows services: ") + r.Text);

        var rows = JsonSerializer.Deserialize<List<Row>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
        var items = new List<ServiceItem>();
        foreach (var row in rows)
        {
            if (string.IsNullOrEmpty(row.Name)) continue;
            var display = row.DisplayName ?? row.Name;
            var path = row.PathName ?? "";
            if (!IsVendor(display, path)) continue;

            bool auto = string.Equals(row.StartMode, "Auto", StringComparison.OrdinalIgnoreCase);
            bool ours = backup.IsTracked(StartSetting(row.Name, 0).Id);
            if (!auto && !ours) continue; // já era Manual/Desativado: nada a ganhar

            bool running = string.Equals(row.State, "Running", StringComparison.OrdinalIgnoreCase);
            items.Add(new ServiceItem
            {
                Name = row.Name,
                DisplayName = display,
                Path = path,
                Running = running,
                Ram = running ? RamOf(row.ProcessId) : 0,
                IsOn = auto,
            });
        }
        return items
            .OrderBy(i => i.HasWarning)
            .ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    static long RamOf(int pid)
    {
        if (pid <= 0) return 0;
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.WorkingSet64;
        }
        catch { return 0; }
    }

    public static bool IsAutomatic(string name) => Reg.Read(RegHive.HKLM, $@"{ServicesKey}\{name}", "Start") is 2;

    /// <summary>Liga (volta ao tipo de início original) ou passa para Manual e para o serviço.</summary>
    public async Task SetAutomaticAsync(string name, bool automatic)
    {
        if (!Reg.KeyExists(RegHive.HKLM, $@"{ServicesKey}\{name}"))
            throw new InvalidOperationException(L.T($"O serviço {name} não existe mais.", $"The service {name} no longer exists."));

        if (automatic)
        {
            await RestoreAsync(name);
            return;
        }

        await backup.TrackAsync(StartSetting(name, 3));
        await backup.TrackAsync(DelayedSetting(name));
        var r = await ProcessRunner.ToolAsync("sc.exe", $"config \"{name}\" start= demand", 30_000);
        if (!r.Ok) throw new InvalidOperationException(L.T($"O Windows não deixou mudar {name}: {r.Text}", $"Windows did not allow changing {name}: {r.Text}"));
        await ProcessRunner.ToolAsync("sc.exe", $"stop \"{name}\"", 30_000); // se não parar, para no próximo reinício
    }

    /// <summary>Volta um serviço ao que era antes (ou a Automático, se não houver nada guardado).</summary>
    async Task RestoreAsync(string name)
    {
        var startId = StartSetting(name, 0).Id;
        var delayedId = DelayedSetting(name).Id;
        backup.State.Registry.TryGetValue(startId, out var start);
        backup.State.Registry.TryGetValue(delayedId, out var delayed);

        int original = start is { Exists: true, Number: { } n } ? (int)n : 2;
        bool wasDelayed = delayed is { Exists: true, Number: 1 };
        var mode = original switch
        {
            2 when wasDelayed => "delayed-auto",
            2 => "auto",
            3 => "demand",
            4 => "disabled",
            0 => "boot",
            1 => "system",
            _ => "auto",
        };
        var r = await ProcessRunner.ToolAsync("sc.exe", $"config \"{name}\" start= {mode}", 30_000);
        if (!r.Ok) throw new InvalidOperationException(L.T($"O Windows não deixou religar {name}: {r.Text}", $"Windows did not allow turning {name} back on: {r.Text}"));

        // Deixa o registro idêntico ao de antes (o sc grava DelayedAutostart mesmo quando não existia).
        backup.Restore(startId);
        backup.Restore(delayedId);
        if (original == 2) await ProcessRunner.ToolAsync("sc.exe", $"start \"{name}\"", 30_000);
    }

    /// <summary>Usado por "Restaurar padrões": devolve todos os serviços que o VeloxBoost mexeu.</summary>
    public static async Task<int> RestoreAllAsync(BackupService backup)
    {
        var prefix = $@"{RegHive.HKLM}\{ServicesKey}\"; // mesmo formato de RegSetting.Id
        var names = backup.State.Registry.Keys
            .Where(id => id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && id.EndsWith("|Start", StringComparison.OrdinalIgnoreCase))
            .Select(id => id[prefix.Length..^"|Start".Length])
            .Where(n => !n.Contains('\\'))
            .ToList();

        var me = new VendorServices(backup);
        int count = 0;
        foreach (var name in names)
        {
            try
            {
                if (Reg.KeyExists(RegHive.HKLM, $@"{ServicesKey}\{name}")) await me.RestoreAsync(name);
                count++;
            }
            catch { /* o resto do registro ainda é restaurado depois */ }
        }
        return count;
    }
}
