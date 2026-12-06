using System.Runtime.InteropServices;
using System.Security.Principal;
using static VeloxBoost.Native.NativeMethods;

namespace VeloxBoost.Services;

public static class AdminHelper
{
    public static bool IsAdmin { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
}

/// <summary>CPU total do sistema via GetSystemTimes (sem contadores de desempenho, quase zero custo).</summary>
public sealed class SystemMonitor
{
    long _idle, _kernel, _user;

    public SystemMonitor() => GetSystemTimes(out _idle, out _kernel, out _user);

    public double SampleCpu()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        long dIdle = idle - _idle, dTotal = (kernel - _kernel) + (user - _user);
        _idle = idle; _kernel = kernel; _user = user;
        return dTotal <= 0 ? 0 : Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
    }
}

public static class MemoryService
{
    public static (ulong total, ulong available, uint load) GetMemory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref m) ? (m.ullTotalPhys, m.ullAvailPhys, m.dwMemoryLoad) : (0, 0, 0);
    }

    /// <summary>Esvazia a lista de memória em espera (Standby List) com a API nativa do Windows.</summary>
    public static Task<(bool ok, long freed, string? error)> PurgeStandbyAsync() => Task.Run(() =>
    {
        var before = GetMemory().available;
        if (!EnablePrivilege("SeProfileSingleProcessPrivilege"))
            return (false, 0L, L.T("sem permissão (o VeloxBoost precisa rodar como administrador)", "no permission (VeloxBoost needs to run as administrator)"));

        int command = MemoryPurgeStandbyList;
        int status = NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int));
        if (status != 0) return (false, 0L, L.T($"o Windows recusou (NTSTATUS 0x{status:X8})", $"Windows refused (NTSTATUS 0x{status:X8})"));

        var after = GetMemory().available;
        return (true, after > before ? (long)(after - before) : 0L, (string?)null);
    });

    static bool EnablePrivilege(string name)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token)) return false;
        try
        {
            if (!LookupPrivilegeValue(null, name, out var luid)) return false;
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
            if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)) return false;
            return Marshal.GetLastWin32Error() != ERROR_NOT_ALL_ASSIGNED;
        }
        finally { CloseHandle(token); }
    }
}

/// <summary>Faz o Windows aplicar na hora ajustes que normalmente só valem depois de sair e entrar.</summary>
public static class LiveSettings
{
    const string MouseKey = @"Control Panel\Mouse";
    const string MetricsKey = @"Control Panel\Desktop\WindowMetrics";

    static int ReadInt(RegHive h, string path, string name, int fallback)
        => Reg.Read(h, path, name) switch
        {
            int i => i,
            string s when int.TryParse(s, out var v) => v,
            _ => fallback,
        };

    public static Task ApplyMouseFromRegistry()
    {
        int[] values =
        [
            ReadInt(RegHive.HKCU, MouseKey, "MouseThreshold1", 6),
            ReadInt(RegHive.HKCU, MouseKey, "MouseThreshold2", 10),
            ReadInt(RegHive.HKCU, MouseKey, "MouseSpeed", 1),
        ];
        SystemParametersInfo(SPI_SETMOUSE, 0, values, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        return Task.CompletedTask;
    }

    public static Task ApplyVisualFromRegistry()
    {
        var info = new ANIMATIONINFO
        {
            cbSize = (uint)Marshal.SizeOf<ANIMATIONINFO>(),
            iMinAnimate = ReadInt(RegHive.HKCU, MetricsKey, "MinAnimate", 1),
        };
        SystemParametersInfo(SPI_SETANIMATION, info.cbSize, ref info, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", SMTO_ABORTIFHUNG, 1000, out _);
        return Task.CompletedTask;
    }
}
