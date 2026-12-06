using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace VeloxBoost.Services;

public sealed record Adapter(string Id, string Name, int Index, IReadOnlyList<IPAddress> Dns, IPAddress Gateway);

public enum DnsPreset { Automatic, Cloudflare, Google }

public sealed class NetworkService(BackupService backup)
{
    public const string InterfacesKey = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
    const string Interfaces6Key = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces";

    /// <summary>Placas ligadas, com IPv4 e com roteador (ou seja, as que levam à internet).</summary>
    public static IReadOnlyList<Adapter> GetActiveAdapters()
    {
        var list = new List<Adapter>();
        foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (n.OperationalStatus != OperationalStatus.Up) continue;
            if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                var p = n.GetIPProperties();
                var v4 = p.GetIPv4Properties();
                var gw = p.GatewayAddresses.Select(g => g.Address)
                    .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                if (v4 == null || gw == null) continue;
                list.Add(new Adapter(n.Id, n.Name, v4.Index, p.DnsAddresses.ToList(), gw));
            }
            catch { /* placa sem IPv4 */ }
        }
        return list;
    }

    /// <summary>Valores de registro do ajuste "Nagle desligado" para as placas ativas.</summary>
    public static IReadOnlyList<RegSetting> NagleSettings()
    {
        var list = new List<RegSetting>();
        foreach (var a in GetActiveAdapters())
        {
            var key = $@"{InterfacesKey}\{a.Id}";
            if (!Reg.KeyExists(RegHive.HKLM, key)) continue;
            list.Add(RegSetting.Dword(RegHive.HKLM, key, "TcpAckFrequency", 1, null));
            list.Add(RegSetting.Dword(RegHive.HKLM, key, "TCPNoDelay", 1, null));
        }
        return list;
    }

    public static bool OwnsNagleId(string id)
        => id.Contains(@"\Tcpip\Parameters\Interfaces\", StringComparison.OrdinalIgnoreCase) &&
           (id.EndsWith("|TcpAckFrequency", StringComparison.OrdinalIgnoreCase) ||
            id.EndsWith("|TCPNoDelay", StringComparison.OrdinalIgnoreCase));

    // ----- Economia de energia da placa de rede (EEE / Green Ethernet) -----

    const string NetClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    /// <summary>Opções avançadas do driver que desligam o link para economizar energia (nomes usados por Realtek, Intel, Killer…).</summary>
    static readonly string[] PowerSavingKeywords =
        ["*EEE", "AdvancedEEE", "EEELinkAdvertisement", "EnableGreenEthernet", "GreenEthernet", "GigaLite", "PowerSavingMode"];

    /// <summary>Placas físicas (registro do driver), ligadas ou não à internet agora: GUID → subchave da classe.</summary>
    static IEnumerable<(string guid, string key)> PhysicalAdapters()
    {
        using var root = Reg.Base(RegHive.HKLM).OpenSubKey(NetClassKey);
        foreach (var sub in root?.GetSubKeyNames() ?? [])
        {
            if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
            var key = $@"{NetClassKey}\{sub}";
            if (Reg.Read(RegHive.HKLM, key, "NetCfgInstanceId") is not string guid) continue;
            if (Reg.Read(RegHive.HKLM, key, "Characteristics") is not int ch || (ch & 0x4) == 0) continue; // NCF_PHYSICAL
            yield return (guid, key);
        }
    }

    /// <summary>Valores de registro do ajuste "economia de energia da placa desligada".</summary>
    public static IReadOnlyList<RegSetting> PowerSavingSettings()
    {
        var list = new List<RegSetting>();
        foreach (var (_, key) in PhysicalAdapters())
        {
            foreach (var kw in PowerSavingKeywords)
            {
                var param = $@"{key}\Ndi\Params\{kw}";
                if (!Reg.KeyExists(RegHive.HKLM, param)) continue;
                var off = DisabledValue(param);
                if (off == null) continue;
                var def = Reg.Read(RegHive.HKLM, param, "default")?.ToString()?.Trim();
                list.Add(RegSetting.Str(RegHive.HKLM, key, kw, off, string.IsNullOrEmpty(def) ? null : def));
            }
        }
        return list;
    }

    /// <summary>Qual valor do driver significa "Desativado" (lido da lista de opções do próprio driver).</summary>
    static string? DisabledValue(string paramKey)
    {
        using var e = Reg.Base(RegHive.HKLM).OpenSubKey(paramKey + @"\Enum");
        if (e == null) return null;
        foreach (var name in e.GetValueNames())
        {
            var label = e.GetValue(name)?.ToString() ?? "";
            if (label.Contains("Disab", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Desa", StringComparison.OrdinalIgnoreCase) ||
                label.Equals("Off", StringComparison.OrdinalIgnoreCase))
                return name;
        }
        return e.GetValueNames().Contains("0") ? "0" : null;
    }

    public static bool OwnsPowerSavingId(string id)
        => id.Contains(@"\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\", StringComparison.OrdinalIgnoreCase) &&
           PowerSavingKeywords.Any(kw => id.EndsWith("|" + kw, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reinicia as placas que têm essas opções, para o driver ler o novo valor (a internet cai por alguns segundos).</summary>
    public static async Task RestartPowerSavingAdaptersAsync()
    {
        var guids = PhysicalAdapters()
            .Where(a => PowerSavingKeywords.Any(kw => Reg.KeyExists(RegHive.HKLM, $@"{a.key}\Ndi\Params\{kw}")))
            .Select(a => a.guid)
            .ToList();
        if (guids.Count == 0) return;

        bool Online(string g) => GetActiveAdapters().Any(a => string.Equals(a.Id, g, StringComparison.OrdinalIgnoreCase));
        var wereOnline = guids.Where(Online).ToList();

        var list = string.Join(",", guids.Select(g => $"'{g}'"));
        await ProcessRunner.PowerShellAsync(
            $"Get-NetAdapter | Where-Object {{ @({list}) -contains $_.InterfaceGuid -and $_.Status -ne 'Disabled' }} | Restart-NetAdapter -Confirm:$false",
            90_000);

        // Espera a internet voltar nessas placas (até 40 s), para o resto do app achar a conexão de novo.
        for (int i = 0; i < 40 && !wereOnline.All(Online); i++) await Task.Delay(1000);
        if (wereOnline.Count > 0) await Task.Delay(1500);
    }

    public static string CurrentDnsLabel()
    {
        var a = GetActiveAdapters().FirstOrDefault();
        if (a == null) return L.T("Sem conexão ativa", "No active connection");
        var v4 = a.Dns.Where(d => d.AddressFamily == AddressFamily.InterNetwork).Select(d => d.ToString()).ToList();
        if (v4.Contains("1.1.1.1")) return "Cloudflare (1.1.1.1)";
        if (v4.Contains("8.8.8.8")) return "Google (8.8.8.8)";
        return v4.Count == 0 ? L.T("Automático", "Automatic") : L.T($"Automático / provedor ({string.Join(", ", v4)})", $"Automatic / provider ({string.Join(", ", v4)})");
    }

    public async Task SetDnsAsync(DnsPreset preset)
    {
        var adapters = GetActiveAdapters();
        if (adapters.Count == 0) throw new InvalidOperationException(L.T("Nenhuma conexão de internet ativa encontrada.", "No active internet connection found."));

        foreach (var a in adapters)
        {
            // Guarda os valores crus do registro para devolver idênticos (o Windows grava "" em vez de apagar).
            foreach (var s in NameServerSettings(a.Id))
                if (Reg.KeyExists(s.Hive, s.Path)) await backup.TrackAsync(s);

            if (backup.State.OriginalDns.ContainsKey(a.Id)) continue;
            var v4 = Reg.Read(RegHive.HKLM, $@"{InterfacesKey}\{a.Id}", "NameServer") as string ?? "";
            var v6 = Reg.Read(RegHive.HKLM, $@"{Interfaces6Key}\{a.Id}", "NameServer") as string ?? "";
            backup.State.OriginalDns[a.Id] = $"{v4.Trim()}|{v6.Trim()}";
        }
        backup.Save();

        var (v4s, v6s) = preset switch
        {
            DnsPreset.Cloudflare => (new[] { "1.1.1.1", "1.0.0.1" }, new[] { "2606:4700:4700::1111", "2606:4700:4700::1001" }),
            DnsPreset.Google => (new[] { "8.8.8.8", "8.8.4.4" }, new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" }),
            _ => (Array.Empty<string>(), Array.Empty<string>()),
        };

        var script = string.Join("\n", adapters.Select(a => DnsScript(a.Index, v4s, v6s))) + "\n'VELOX_OK'";
        var r = await ProcessRunner.PowerShellAsync("$ErrorActionPreference='Stop'\n" + script);
        if (!r.Output.Contains("VELOX_OK"))
            throw new InvalidOperationException(L.T("Falha ao trocar o DNS: ", "Failed to change DNS: ") + r.Text);
        await FlushDnsAsync();
    }

    static string Quote(IEnumerable<string> items) => "@(" + string.Join(",", items.Select(i => $"'{i}'")) + ")";

    static string DnsScript(int index, string[] v4, string[] v6)
    {
        if (v4.Length == 0)
            return $"Set-DnsClientServerAddress -InterfaceIndex {index} -ResetServerAddresses";
        return $$"""
            try { Set-DnsClientServerAddress -InterfaceIndex {{index}} -ServerAddresses {{Quote(v4.Concat(v6))}} }
            catch { Set-DnsClientServerAddress -InterfaceIndex {{index}} -ServerAddresses {{Quote(v4)}} }
            """;
    }

    /// <summary>Devolve o DNS que cada placa tinha antes do VeloxBoost.</summary>
    public async Task RestoreDnsAsync()
    {
        if (backup.State.OriginalDns.Count == 0) return;
        var all = NetworkInterface.GetAllNetworkInterfaces();
        var lines = new List<string>();
        foreach (var (id, saved) in backup.State.OriginalDns)
        {
            var nic = all.FirstOrDefault(n => string.Equals(n.Id, id, StringComparison.OrdinalIgnoreCase));
            int? index = null;
            try { index = nic?.GetIPProperties().GetIPv4Properties()?.Index; } catch { }
            if (index == null) continue;

            var parts = saved.Split('|');
            var v4 = Split(parts.ElementAtOrDefault(0));
            var v6 = Split(parts.ElementAtOrDefault(1));
            lines.Add($"try {{ Set-DnsClientServerAddress -InterfaceIndex {index} -ResetServerAddresses }} catch {{}}");
            if (v4.Length + v6.Length > 0)
                lines.Add($"try {{ Set-DnsClientServerAddress -InterfaceIndex {index} -ServerAddresses {Quote(v4.Concat(v6))} }} catch {{}}");
        }
        if (lines.Count > 0) await ProcessRunner.PowerShellAsync(string.Join("\n", lines));
        foreach (var id in backup.State.OriginalDns.Keys.SelectMany(NameServerSettings).Select(s => s.Id).ToList())
            backup.Restore(id);
        backup.State.OriginalDns.Clear();
        backup.Save();
        await FlushDnsAsync();
    }

    static IEnumerable<RegSetting> NameServerSettings(string adapterId) =>
    [
        RegSetting.Str(RegHive.HKLM, $@"{InterfacesKey}\{adapterId}", "NameServer", "", null),
        RegSetting.Str(RegHive.HKLM, $@"{Interfaces6Key}\{adapterId}", "NameServer", "", null),
    ];

    static string[] Split(string? s)
        => (s ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static async Task FlushDnsAsync()
    {
        var r = await ProcessRunner.ToolAsync("ipconfig.exe", "/flushdns", 30_000);
        if (!r.Ok) throw new InvalidOperationException(L.T("Falha ao limpar o cache DNS: ", "Failed to flush the DNS cache: ") + r.Text);
    }

    public static async Task RenewIpAsync()
    {
        await ProcessRunner.ToolAsync("ipconfig.exe", "/release", 60_000);
        var r = await ProcessRunner.ToolAsync("ipconfig.exe", "/renew", 90_000);
        if (!r.Ok) throw new InvalidOperationException(L.T("O IP não foi renovado: ", "The IP was not renewed: ") + r.Text);
    }

    public static async Task ResetWinsockAsync()
    {
        var r = await ProcessRunner.ToolAsync("netsh.exe", "winsock reset", 60_000);
        if (!r.Ok) throw new InvalidOperationException(L.T("Falha ao resetar o Winsock: ", "Failed to reset Winsock: ") + r.Text);
    }

    public static async Task<long?> PingAsync(string host)
    {
        using var ping = new Ping();
        var times = new List<long>();
        for (int i = 0; i < 4; i++)
        {
            try
            {
                var r = await ping.SendPingAsync(host, 1000);
                if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime);
            }
            catch { /* sem resposta */ }
        }
        return times.Count == 0 ? null : (long)Math.Round(times.Average());
    }

    public static async Task<string> PingReportAsync()
    {
        var gw = GetActiveAdapters().FirstOrDefault()?.Gateway.ToString();
        var targets = new List<(string label, string host)>();
        if (gw != null) targets.Add((L.T("Roteador", "Router"), gw));
        targets.Add(("Cloudflare", "1.1.1.1"));
        targets.Add(("Google", "8.8.8.8"));

        var results = await Task.WhenAll(targets.Select(async t => (t.label, t.host, ms: await PingAsync(t.host))));
        return string.Join("\n", results.Select(r =>
            $"{r.label,-11} {r.host,-16} {(r.ms is { } ms ? ms + " ms" : L.T("sem resposta", "no reply"))}"));
    }
}
