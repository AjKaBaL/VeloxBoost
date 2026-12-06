using System.Text.RegularExpressions;
using System.Windows;

namespace VeloxBoost.Services;

public sealed class PowerPlan
{
    public required string Guid { get; init; }
    public required string Name { get; init; }
    public bool IsActive { get; init; }
    public Visibility ActiveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ButtonVisibility => IsActive ? Visibility.Collapsed : Visibility.Visible;
}

public sealed partial class PowerService(BackupService backup)
{
    public const string UltimateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    const string HighGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";

    const string UsbGroup = "2a737441-1930-4402-8d77-b2bebba308a3";
    const string UsbSelectiveSuspend = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";
    const string PcieGroup = "501a4d13-42af-4429-9fd1-a8218c268e20";
    const string PcieAspm = "ee12f906-d277-404b-b6da-e5fa1a576df5";

    [GeneratedRegex(@"[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}")]
    private static partial Regex GuidRx();

    [GeneratedRegex(@"(?<g>[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12})\s+\((?<n>[^)]*)\)\s*(?<a>\*)?")]
    private static partial Regex LineRx();

    static bool Same(string? a, string? b) => a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static Task<ProcessResult> Pc(string args) => ProcessRunner.ToolAsync("powercfg.exe", args, 30_000);

    const string SchemesKey = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";

    // "Overlays" são os modos de energia do Windows 11, não planos; o Desempenho Máximo original é só um modelo.
    static readonly HashSet<string> NotPlans = new(StringComparer.OrdinalIgnoreCase)
    {
        "3af9b8d9-7c97-431d-ad78-34a8bfea439f", "961cc777-2547-4f9d-8174-7d86181b8a7a",
        "ded574b5-45a0-4f42-8737-46345c09c238", UltimateGuid,
    };

    /// <summary>Existe mesmo? (o "powercfg /list" esconde planos inativos em alguns PCs, então olhamos o registro).</summary>
    public static bool Exists(string? guid) => guid != null && Reg.KeyExists(RegHive.HKLM, $@"{SchemesKey}\{guid}");

    static string FriendlyName(string guid, string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return guid;
        if (!raw.StartsWith('@')) return raw;
        var parts = raw.Split(',');
        if (parts.Length >= 2)
        {
            var sb = new System.Text.StringBuilder(256);
            if (Native.NativeMethods.SHLoadIndirectString(parts[0] + "," + parts[1], sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0)
                return sb.ToString();
        }
        return parts[^1];
    }

    public async Task<List<PowerPlan>> ListAsync()
    {
        var active = await GetActiveAsync();
        var plans = new Dictionary<string, PowerPlan>(StringComparer.OrdinalIgnoreCase);

        // Todos os planos do registro (inclusive os que o powercfg /list esconde)…
        using (var root = Reg.Base(RegHive.HKLM).OpenSubKey(SchemesKey))
        {
            foreach (var guid in root?.GetSubKeyNames() ?? [])
            {
                if (NotPlans.Contains(guid) || !GuidRx().IsMatch(guid)) continue;
                var raw = Reg.Read(RegHive.HKLM, $@"{SchemesKey}\{guid}", "FriendlyName") as string;
                if (raw != null && raw.Contains("Overlay", StringComparison.OrdinalIgnoreCase)) continue;
                plans[guid] = new PowerPlan { Guid = guid.ToLowerInvariant(), Name = FriendlyName(guid, raw), IsActive = Same(guid, active) };
            }
        }

        // …mais os nomes já traduzidos que o powercfg mostra.
        var r = await Pc("/list");
        foreach (Match m in LineRx().Matches(r.Output))
        {
            var guid = m.Groups["g"].Value.ToLowerInvariant();
            plans[guid] = new PowerPlan { Guid = guid, Name = m.Groups["n"].Value.Trim(), IsActive = Same(guid, active) };
        }

        return plans.Values.OrderByDescending(p => p.IsActive).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<string?> GetActiveAsync()
    {
        var r = await Pc("/getactivescheme");
        var m = GuidRx().Match(r.Output);
        return m.Success ? m.Value.ToLowerInvariant() : null;
    }

    public async Task<bool> IsMaxPerformanceActiveAsync()
    {
        var active = await GetActiveAsync();
        return Same(active, backup.State.CreatedPowerScheme) || Same(active, UltimateGuid);
    }

    public async Task ActivateAsync(string guid)
    {
        var r = await Pc($"/setactive {guid}");
        if (!r.Ok) throw new InvalidOperationException(L.T("O Windows não aceitou trocar o plano: ", "Windows did not accept switching the plan: ") + r.Text);
    }

    /// <summary>
    /// Cria (uma vez) uma cópia do plano Desempenho Máximo, desliga nela a economia de USB e PCIe e ativa.
    /// Os ajustes ficam só nesse plano: voltar ao plano anterior desfaz tudo.
    /// </summary>
    public async Task EnableMaxPerformanceAsync()
    {
        var active = await GetActiveAsync();

        var guid = backup.State.CreatedPowerScheme;
        if (!Exists(guid)) guid = null;

        if (backup.State.OriginalPowerScheme is null && active != null && !Same(active, guid))
        {
            backup.State.OriginalPowerScheme = active;
            backup.Save();
        }

        if (guid == null)
        {
            foreach (var source in new[] { UltimateGuid, HighGuid })
            {
                var r = await Pc($"/duplicatescheme {source}");
                var created = GuidRx().Matches(r.Output).Select(x => x.Value).FirstOrDefault(g => !Same(g, source));
                if (r.Ok && created != null) { guid = created.ToLowerInvariant(); break; }
            }
            if (guid == null)
                throw new InvalidOperationException(
                    L.T("Este PC não deixou criar o plano Desempenho Máximo (comum em notebooks com Modern Standby).", "This PC did not allow creating the Ultimate Performance plan (common on laptops with Modern Standby)."));

            backup.State.CreatedPowerScheme = guid;
            backup.Save();
            await Pc($"/changename {guid} \"VeloxBoost Ultimate\" \"Desempenho maximo, sem economia de energia em USB e PCIe\"");
        }

        foreach (var cmd in new[] { "/setacvalueindex", "/setdcvalueindex" })
        {
            await Pc($"{cmd} {guid} {UsbGroup} {UsbSelectiveSuspend} 0");
            await Pc($"{cmd} {guid} {PcieGroup} {PcieAspm} 0");
        }
        await ActivateAsync(guid);

        // Programas do fabricante (Armoury Crate etc.) às vezes trocam o plano logo depois.
        await Task.Delay(3000);
        if (!Same(await GetActiveAsync(), guid))
        {
            var oem = OemPowerManager.Detect();
            var who = oem.Count > 0 ? string.Join(" / ", oem) : L.T("outro programa", "another program");
            throw new InvalidOperationException(
                L.T($"O plano foi ativado, mas {who} trocou de volta em seguida. Escolha o modo Turbo/Desempenho nele também.", $"The plan was activated, but {who} switched it back right after. Pick Turbo/Performance mode in it too."));
        }
    }

    /// <summary>Volta ao plano que estava antes e apaga o plano criado pelo VeloxBoost.</summary>
    public async Task RestoreAsync()
    {
        var original = backup.State.OriginalPowerScheme;
        var created = backup.State.CreatedPowerScheme;

        var target = Exists(original) && !Same(original, created) ? original! : BalancedGuid;
        var active = await GetActiveAsync();
        if (!Same(active, target) && (Same(active, created) || Same(active, UltimateGuid) || original != null))
        {
            var r = await Pc($"/setactive {target}");
            if (!r.Ok) throw new InvalidOperationException(L.T("Não deu para voltar ao plano anterior: ", "Could not go back to the previous plan: ") + r.Text);
        }

        if (Exists(created) && !Same(created, target))
            await Pc($"/delete {created}");

        backup.State.OriginalPowerScheme = null;
        backup.State.CreatedPowerScheme = null;
        backup.Save();
    }
}
