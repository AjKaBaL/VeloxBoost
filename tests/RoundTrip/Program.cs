using System.IO;
using System.Text;
using VeloxBoost.Models;
using VeloxBoost.Services;

// Teste de ida e volta (ALTERA o sistema e depois desfaz). Uso: RoundTrip.exe <arquivo-de-relatorio>
// 1ª rodada: aplica tudo, desfaz ajuste por ajuste e compara com o "antes".
// 2ª rodada: aplica tudo de novo, usa "Restaurar padrões do Windows" e compara com o "antes".

var report = new StringBuilder();
int failures = 0;
void Log(string s) { Console.WriteLine(s); report.AppendLine(s); }
void Check(string name, bool ok, string detail = "")
{
    Log($"{(ok ? "OK   " : "FALHA")} {name} {detail}".TrimEnd());
    if (!ok) failures++;
}

var reportPath = args.Length > 0 ? args[0] : "roundtrip-relatorio.txt";
var dataDir = Path.Combine(Path.GetTempPath(), "VeloxBoostRoundTrip-" + Guid.NewGuid().ToString("N")[..8]);
Environment.SetEnvironmentVariable("VELOX_DATA_DIR", dataDir);

const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
const string ApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
const string Ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
const string FakeStartup = "VeloxBoostTeste";
const string FakeGame = "velox-teste.exe";
const string FakeService = "VeloxBoostTeste";
const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";

try
{
    Log($"Teste de ida e volta — {DateTime.Now:dd/MM/yyyy HH:mm:ss}");
    if (!AdminHelper.IsAdmin)
    {
        Log("FALHA: precisa rodar como administrador.");
        return 2;
    }

    // Item de inicialização falso (aponta para um arquivo que não existe; é apagado no fim).
    using (var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey, true))
        run.SetValue(FakeStartup, @"C:\naoexiste\velox-teste.exe");

    // Serviço falso (Automático atrasado, aponta para um arquivo que não existe; é apagado no fim).
    await ProcessRunner.ToolAsync("sc.exe",
        $@"create {FakeService} binPath= ""C:\naoexiste\velox-servico.exe"" start= delayed-auto DisplayName= ""ASUS Teste VeloxBoost""", 30_000);
    Check("Serviço falso criado", VendorServices.IsAutomatic(FakeService));

    var backup = new BackupService();
    var power = new PowerService(backup);
    var network = new NetworkService(backup);
    var optimizer = new OptimizerService(backup, power, network);
    var startup = new StartupService(backup);
    var games = new GamePriorityService(backup);
    var services = new VendorServices(backup);

    async Task<SortedDictionary<string, string>> Snapshot()
    {
        var keys = new List<(RegHive h, string p, string n)>();
        foreach (var t in optimizer.Tweaks)
            foreach (var s in t.Settings()) keys.Add((s.Hive, s.Path, s.Name));
        keys.Add((RegHive.HKLM, @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled"));
        keys.Add((RegHive.HKCU, @"Software\Microsoft\GameBar", "AutoGameModeEnabled"));
        keys.Add((RegHive.HKCU, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings"));
        keys.Add((RegHive.HKLM, $@"{Ifeo}\{FakeGame}\PerfOptions", "CpuPriorityClass"));
        keys.Add((RegHive.HKCU, ApprovedRun, FakeStartup));
        keys.Add((RegHive.HKLM, $@"{ServicesKey}\{FakeService}", "Start"));
        keys.Add((RegHive.HKLM, $@"{ServicesKey}\{FakeService}", "DelayedAutostart"));
        foreach (var a in NetworkService.GetActiveAdapters())
        {
            keys.Add((RegHive.HKLM, $@"{NetworkService.InterfacesKey}\{a.Id}", "NameServer"));
            keys.Add((RegHive.HKLM, $@"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\{a.Id}", "NameServer"));
        }

        var d = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (h, p, n) in keys.Distinct())
        {
            var o = Reg.Snapshot(h, p, n);
            d[$"{h}\\{p}|{n}"] = !o.Exists ? "<não existe>"
                : $"{o.Kind}:{o.Number?.ToString() ?? o.Text ?? string.Join(",", o.Multi ?? [])}";
        }
        d["energia: plano ativo"] = await power.GetActiveAsync() ?? "?";
        d["energia: planos"] = string.Join(",", (await power.ListAsync()).Select(p => p.Guid).Order());
        using (var schemes = Reg.Base(RegHive.HKLM).OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes"))
            d["energia: planos no registro"] = string.Join(",", (schemes?.GetSubKeyNames() ?? []).Select(s => s.ToLowerInvariant()).Order());
        d["DNS"] = NetworkService.CurrentDnsLabel();
        d["serviço DiagTrack"] = (await ProcessRunner.PowerShellAsync(
            "$s=Get-Service DiagTrack; \"$($s.StartType)/$($s.Status)\"")).Output.Trim();
        d["serviço falso (sc qc)"] = string.Join(" ", (await ProcessRunner.ToolAsync("sc.exe", $"qc {FakeService}", 30_000)).Output
            .Split('\n').Where(l => l.Contains("START_TYPE")).Select(l => l.Trim()));
        return d;
    }

    int Compare(string title, SortedDictionary<string, string> before, SortedDictionary<string, string> after)
    {
        var diffs = before.Keys.Union(after.Keys)
            .Where(k => before.GetValueOrDefault(k) != after.GetValueOrDefault(k))
            .ToList();
        Check(title, diffs.Count == 0, diffs.Count == 0 ? "(tudo igual ao antes)" : $"({diffs.Count} diferença(s))");
        foreach (var k in diffs)
            Log($"        {k}\n          antes:  {before.GetValueOrDefault(k) ?? "-"}\n          depois: {after.GetValueOrDefault(k) ?? "-"}");
        return diffs.Count;
    }

    async Task WaitDiagTrackAsync()
    {
        for (int i = 0; i < 10; i++)
        {
            var r = await ProcessRunner.PowerShellAsync("(Get-Service DiagTrack).Status");
            if (!r.Output.Contains("Pending")) return;
            await Task.Delay(1000);
        }
    }

    async Task<List<Tweak>> ApplyEverything(string round)
    {
        Log($"\n--- {round}: aplicando tudo ---");
        var applied = new List<Tweak>();
        foreach (var t in optimizer.Tweaks)
        {
            if (await OptimizerService.IsAppliedAsync(t))
            {
                Log($"•     {t.Title} (já estava ativo, não mexido)");
                continue;
            }
            try
            {
                await optimizer.ApplyAsync(t);
                applied.Add(t);
                Check($"Aplicar: {t.Title}", await OptimizerService.IsAppliedAsync(t));
            }
            catch (Exception ex)
            {
                applied.Add(t);
                Check($"Aplicar: {t.Title}", false, "→ " + ex.Message);
            }
        }

        await network.SetDnsAsync(DnsPreset.Cloudflare);
        Check("DNS → Cloudflare", NetworkService.CurrentDnsLabel().Contains("Cloudflare"), NetworkService.CurrentDnsLabel());

        await games.AddAsync(FakeGame);
        Check("Prioridade alta para jogo", GamePriorityService.List().Contains(FakeGame));

        var item = StartupService.List().First(i => i.Name == FakeStartup);
        await startup.SetEnabledAsync(item, false);
        Check("Desligar item de inicialização", !StartupService.IsEnabled(item));

        await services.SetAutomaticAsync(FakeService, false);
        Check("Serviço do fabricante → Manual", Reg.Read(RegHive.HKLM, $@"{ServicesKey}\{FakeService}", "Start") is 3);
        return applied;
    }

    var before = await Snapshot();
    Log($"\nEstado inicial: plano {before["energia: plano ativo"]}, DNS {before["DNS"]}, DiagTrack {before["serviço DiagTrack"]}");

    // ===== Rodada 1: desfazer um por um =====
    var applied = await ApplyEverything("Rodada 1");
    Log("\n--- Rodada 1: desfazendo ajuste por ajuste ---");
    foreach (var t in Enumerable.Reverse(applied))
    {
        try
        {
            await optimizer.RevertAsync(t);
            Check($"Desfazer: {t.Title}", !await OptimizerService.IsAppliedAsync(t));
        }
        catch (Exception ex) { Check($"Desfazer: {t.Title}", false, "→ " + ex.Message); }
    }
    await network.RestoreDnsAsync();
    games.Remove(FakeGame);
    await startup.SetEnabledAsync(StartupService.List().First(i => i.Name == FakeStartup), true);
    await services.SetAutomaticAsync(FakeService, true);
    Check("Serviço do fabricante religado", VendorServices.IsAutomatic(FakeService));
    await WaitDiagTrackAsync();
    Compare("Rodada 1: tudo voltou ao original", before, await Snapshot());

    // ===== Rodada 2: Restaurar padrões =====
    await ApplyEverything("Rodada 2");
    Log("\n--- Rodada 2: Restaurar padrões do Windows ---");
    Log(await optimizer.RestoreDefaultsAsync());
    await WaitDiagTrackAsync();
    Compare("Rodada 2: tudo voltou ao original", before, await Snapshot());
}
catch (Exception ex)
{
    Check("Erro inesperado", false, ex.ToString());
}
finally
{
    try
    {
        using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true)) run?.DeleteValue(FakeStartup, false);
        using (var ap = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ApprovedRun, true)) ap?.DeleteValue(FakeStartup, false);
        using (var ifeo = Reg.Base(RegHive.HKLM).OpenSubKey(Ifeo, true)) ifeo?.DeleteSubKeyTree(FakeGame, false);
        ProcessRunner.ToolAsync("sc.exe", $"delete {FakeService}", 30_000).GetAwaiter().GetResult();
        if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
        Log("\nLimpeza do teste feita (item de inicialização, jogo e serviço falsos e pasta temporária apagados).");
    }
    catch (Exception ex) { Log("Aviso na limpeza do teste: " + ex.Message); }

    Log(failures == 0 ? "\nRESULTADO: TUDO OK" : $"\nRESULTADO: {failures} FALHA(S)");
    File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
}
return failures == 0 ? 0 : 1;
