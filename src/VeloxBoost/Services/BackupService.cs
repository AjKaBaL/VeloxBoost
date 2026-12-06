using System.Text.Json;

namespace VeloxBoost.Services;

/// <summary>Tudo que o VeloxBoost precisa lembrar para desfazer o que fez.</summary>
public sealed class AppState
{
    public Dictionary<string, OriginalValue> Registry { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ExportedKeys { get; set; } = [];
    public bool SafetyAsked { get; set; }
    public DateTime? LastRestorePoint { get; set; }
    public string? OriginalPowerScheme { get; set; }
    public string? CreatedPowerScheme { get; set; }
    public bool? HibernateWasOn { get; set; }
    /// <summary>Placa de rede (GUID) → "dnsIPv4|dnsIPv6" originais ("" = automático).</summary>
    public Dictionary<string, string> OriginalDns { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class BackupService
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Pasta de dados. VELOX_DATA_DIR troca a pasta (usado só pelos testes).</summary>
    public static string DataDir =>
        Environment.GetEnvironmentVariable("VELOX_DATA_DIR") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VeloxBoost");
    public static string BackupRoot => Path.Combine(DataDir, "Backups");
    static string StateFile => Path.Combine(DataDir, "state.json");

    string? _sessionFolder;

    public AppState State { get; }

    public BackupService() => State = Load();

    static AppState Load()
    {
        try
        {
            if (File.Exists(StateFile))
            {
                var s = JsonSerializer.Deserialize<AppState>(File.ReadAllText(StateFile), Json);
                if (s != null)
                {
                    s.Registry = new(s.Registry, StringComparer.OrdinalIgnoreCase);
                    s.OriginalDns = new(s.OriginalDns, StringComparer.OrdinalIgnoreCase);
                    return s;
                }
            }
        }
        catch { /* estado corrompido: começa do zero, os .reg continuam na pasta */ }
        return new AppState();
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        var tmp = StateFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(State, Json));
        File.Move(tmp, StateFile, overwrite: true);
    }

    public int TrackedCount => State.Registry.Count;
    public bool IsTracked(string id) => State.Registry.ContainsKey(id);

    /// <summary>Guarda o valor original (só da primeira vez) e exporta a chave para .reg.</summary>
    public async Task TrackAsync(RegSetting s)
    {
        if (State.Registry.ContainsKey(s.Id)) return;
        await ExportKeyAsync(s.Hive, s.Path);
        State.Registry[s.Id] = Reg.Snapshot(s.Hive, s.Path, s.Name);
        Save();
    }

    public async Task ApplyAsync(RegSetting s)
    {
        await TrackAsync(s);
        Reg.Write(s);
    }

    /// <summary>Volta um valor ao original guardado; se não houver, ao padrão do Windows.</summary>
    public void RevertSetting(RegSetting s)
    {
        if (IsTracked(s.Id)) Restore(s.Id);
        else if (s.Default is null) Reg.Delete(s.Hive, s.Path, s.Name);
        else Reg.Write(s with { Value = s.Default });
    }

    public void Restore(string id)
    {
        if (!State.Registry.TryGetValue(id, out var o)) return;
        Reg.RestoreSnapshot(o);
        State.Registry.Remove(id);
        Save();
    }

    public (int ok, int failed) RestoreAllRegistry()
    {
        int ok = 0, failed = 0;
        foreach (var id in State.Registry.Keys.ToList())
        {
            try { Restore(id); ok++; }
            catch { failed++; }
        }
        State.ExportedKeys.Clear();
        Save();
        return (ok, failed);
    }

    async Task ExportKeyAsync(RegHive hive, string path)
    {
        var full = Reg.FullName(hive, path);
        if (State.ExportedKeys.Contains(full, StringComparer.OrdinalIgnoreCase)) return;
        if (!Reg.KeyExists(hive, path)) return;

        _sessionFolder ??= Path.Combine(BackupRoot, DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
        Directory.CreateDirectory(_sessionFolder);
        var file = Path.Combine(_sessionFolder, SafeName(full) + ".reg");
        var r = await ProcessRunner.ToolAsync("reg.exe", $"export \"{full}\" \"{file}\" /y", 30_000);
        if (r.Ok) State.ExportedKeys.Add(full);
    }

    static string SafeName(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var chars = s.Select(c => bad.Contains(c) || c == ' ' ? '_' : c).ToArray();
        var name = new string(chars);
        return name.Length > 120 ? name[^120..] : name;
    }

    /// <summary>Cria um Ponto de Restauração, contornando o limite de 1 por dia só durante a criação.</summary>
    public async Task<(bool ok, string message)> CreateRestorePointAsync()
    {
        const string script = """
            $k='HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore'
            $old=(Get-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue).SystemRestorePointCreationFrequency
            Set-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -Value 0 -Type DWord -ErrorAction SilentlyContinue
            try {
              Checkpoint-Computer -Description 'VeloxBoost - antes das otimizacoes' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop
              'VELOX_OK'
            } catch {
              'VELOX_ERR ' + $_.Exception.Message
            } finally {
              if ($null -eq $old) { Remove-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -ErrorAction SilentlyContinue }
              else { Set-ItemProperty -Path $k -Name SystemRestorePointCreationFrequency -Value $old -Type DWord }
            }
            """;
        var r = await ProcessRunner.PowerShellAsync(script, 300_000);
        if (r.Output.Contains("VELOX_OK"))
        {
            State.LastRestorePoint = DateTime.Now;
            Save();
            return (true, L.T("Ponto de restauração criado.", "Restore point created."));
        }
        var detail = r.Output.Contains("VELOX_ERR")
            ? r.Output[(r.Output.IndexOf("VELOX_ERR", StringComparison.Ordinal) + 9)..].Trim()
            : r.Text;
        return (false, L.T("Não deu para criar o ponto de restauração. Verifique se a Proteção do Sistema está ligada no disco C: " +
                           "(Painel de Controle › Sistema › Proteção do Sistema). Detalhe: ",
                           "Could not create the restore point. Check that System Protection is on for drive C: " +
                           "(Control Panel › System › System Protection). Detail: ") + detail);
    }
}
