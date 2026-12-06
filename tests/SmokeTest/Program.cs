using VeloxBoost.Services;

// Teste de fumaça SOMENTE LEITURA: nenhum método que altera o sistema é chamado aqui.
int failures = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "OK  " : "FALHA")} {name} {detail}");
    if (!ok) failures++;
}

var backup = new BackupService();
var power = new PowerService(backup);
var network = new NetworkService(backup);
var optimizer = new OptimizerService(backup, power, network);

Check("Admin detectado", true, AdminHelper.IsAdmin ? "(sim)" : "(não — normal no teste)");

var mon = new SystemMonitor();
await Task.Delay(500);
var cpu = mon.SampleCpu();
Check("CPU entre 0 e 100", cpu is >= 0 and <= 100, $"{cpu:0.0}%");

var (total, avail, load) = MemoryService.GetMemory();
Check("RAM lida", total > 0 && avail > 0 && avail <= total, $"{avail / 1e9:0.0}/{total / 1e9:0.0} GB, {load}%");

var plans = await power.ListAsync();
Check("Planos de energia listados", plans.Count > 0, string.Join(" | ", plans.Select(p => (p.IsActive ? "*" : "") + p.Name)));
var active = await power.GetActiveAsync();
Check("Plano ativo lido", active != null && plans.Any(p => p.IsActive && p.Guid == active), active ?? "");

var adapters = NetworkService.GetActiveAdapters();
Check("Placas de rede ativas", adapters.Count > 0, string.Join(" | ", adapters.Select(a => $"{a.Name} #{a.Index} gw {a.Gateway}")));
Check("DNS atual", true, NetworkService.CurrentDnsLabel());
Check("Valores do Nagle calculados", NetworkService.NagleSettings().Count == adapters.Count * 2 || adapters.Count == 0,
    NetworkService.NagleSettings().Count.ToString());
Check("Filtro de IDs do Nagle", NetworkService.OwnsNagleId(@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{x}|TCPNoDelay")
                                && !NetworkService.OwnsNagleId(@"HKLM\SOFTWARE\x|TCPNoDelay"));

foreach (var t in optimizer.Tweaks)
{
    var on = await OptimizerService.IsAppliedAsync(t);
    Check($"Estado: {t.Title}", true, on ? "[LIGADO]" : "[desligado]");
}

foreach (var t in new CleanerService().Targets)
{
    var size = await CleanerService.MeasureAsync(t);
    Check($"Tamanho: {t.Name}", size >= 0, CleanerService.FormatBytes(size));
}

var startup = StartupService.List();
Check("Inicialização listada", true, string.Join(" | ", startup.Select(s => (s.IsOn ? "" : "(off) ") + s.Name)));
Check("Jogos com prioridade", true, string.Join(", ", GamePriorityService.List()));
Check("Normaliza nome de jogo", GamePriorityService.Normalize(@"""C:\Jogos\CS2.EXE""") == "cs2.exe" && GamePriorityService.Normalize("valorant") == "valorant.exe");
var procs = await ProcessService.TopAsync();
Check("Programas pesados", procs.Count > 0, string.Join(" | ", procs.Take(6).Select(p => $"{p.Title} {p.RamText}")));
Check("Nenhum processo do Windows na lista", !procs.Any(p => p.ProcessName is "svchost" or "explorer" or "dwm" or "csrss"));
Check("Fabricante detectado", true, string.Join(", ", OemPowerManager.Detect()));

var vendor = await new VendorServices(new BackupService()).ListAsync();
Check("Serviços do fabricante", true, "\n      " + string.Join("\n      ", vendor.Select(v =>
    $"{(v.HasWarning ? "[manter] " : "")}{v.DisplayName} ({v.Name}) {(v.Running ? CleanerService.FormatBytes(v.Ram) : "parado")}")));
Check("Filtro de fabricante não pega serviço do Windows",
    !VendorServices.IsVendor("Serviço Auxiliar de Compatibilidade de Programas", @"C:\WINDOWS\system32\svchost.exe -k LocalSystemNetworkRestricted -p") &&
    !VendorServices.IsVendor("Windows Insider Service", @"C:\WINDOWS\system32\svchost.exe -k netsvcs -p") &&
    VendorServices.IsVendor("ROG Live Service", @"""C:\Program Files\ASUS\ROG Live Service\ROGLiveService.exe""") &&
    VendorServices.IsVendor("Algo", @"C:\WINDOWS\System32\DriverStore\FileRepository\asussci2.inf_amd64_01a5\X\X.exe"));
var eee = NetworkService.PowerSavingSettings();
Check("Economia de energia da placa", true, string.Join(" | ", eee.Select(s => $"{s.Name}: agora {Reg.Read(s.Hive, s.Path, s.Name) ?? "(padrão)"} → {s.Value}, padrão {s.Default ?? "-"}")));
Check("Filtro de IDs da placa", eee.All(s => NetworkService.OwnsPowerSavingId(s.Id)));

var ping = await NetworkService.PingReportAsync();
Check("Ping", ping.Length > 0, "\n" + ping);

// Snapshot/restore de registro num valor que só existe em HKCU\Software\VeloxBoostSmokeTest (criado e apagado aqui).
const string testKey = @"Software\VeloxBoostSmokeTest";
try
{
    var s = RegSetting.Dword(RegHive.HKCU, testKey, "Valor", 5, null);
    var before = Reg.Snapshot(RegHive.HKCU, testKey, "Valor");
    Reg.Write(s);
    Check("Reg.Matches depois de escrever", Reg.Matches(s));
    Reg.RestoreSnapshot(before);
    Check("Snapshot restaura 'não existia'", Reg.Read(RegHive.HKCU, testKey, "Valor") is null);
    var big = RegSetting.Dword(RegHive.HKCU, testKey, "Big", unchecked((int)0xFFFFFFFF), 10);
    Reg.Write(big);
    Check("DWORD 0xFFFFFFFF confere", Reg.Matches(big));
}
finally
{
    Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testKey, false);
}

Console.WriteLine(failures == 0 ? "\nTUDO OK" : $"\n{failures} FALHA(S)");
return failures == 0 ? 0 : 1;
