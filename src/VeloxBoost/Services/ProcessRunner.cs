using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace VeloxBoost.Services;

public sealed record ProcessResult(int ExitCode, string Output, string Error)
{
    public bool Ok => ExitCode == 0;
    public string Text => string.IsNullOrWhiteSpace(Error) ? Output.Trim() : (Output + " " + Error).Trim();
}

/// <summary>Roda ferramentas do Windows sem abrir janela, de forma assíncrona e com tempo limite.</summary>
public static class ProcessRunner
{
    static readonly Encoding Oem;

    static ProcessRunner()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { Oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch { Oem = Encoding.UTF8; }
    }

    public static string Sys(string exe) => Path.Combine(Environment.SystemDirectory, exe);

    public static async Task<ProcessResult> RunAsync(string file, string args, int timeoutMs = 120_000, Encoding? encoding = null)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = encoding ?? Oem,
            StandardErrorEncoding = encoding ?? Oem,
        };

        using var p = new Process { StartInfo = psi };
        try { p.Start(); }
        catch (Exception ex) { return new ProcessResult(-1, "", ex.Message); }

        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* já terminou */ }
            return new ProcessResult(-1, "", L.T("Tempo esgotado.", "Timed out."));
        }
        return new ProcessResult(p.ExitCode, await outTask, await errTask);
    }

    /// <summary>Roda uma ferramenta de System32 (powercfg, netsh, ipconfig, sc, reg…).</summary>
    public static Task<ProcessResult> ToolAsync(string exe, string args, int timeoutMs = 120_000)
        => RunAsync(Sys(exe), args, timeoutMs);

    /// <summary>Roda um script no Windows PowerShell 5.1 (sem perfil, sem janela, saída UTF-8).</summary>
    public static Task<ProcessResult> PowerShellAsync(string script, int timeoutMs = 120_000)
    {
        var full = "$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        var ps = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        return RunAsync(ps, "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
            timeoutMs, new UTF8Encoding(false));
    }
}
