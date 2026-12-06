using VeloxBoost.Models;

namespace VeloxBoost.Services;

public sealed record CleanResult(long Freed, int Files, int Skipped);

public sealed class CleanerService
{
    // Não pula arquivos ocultos/de sistema (o padrão do .NET pula), mas nunca entra em links/junções.
    static readonly EnumerationOptions Opts = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    static string Local(string sub) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), sub);
    static string LocalLow(string sub) =>
        Path.Combine(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))!, "LocalLow", sub);
    static string Win(string sub) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), sub);
    static string Common(string sub) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), sub);

    public IReadOnlyList<CleanTarget> Targets { get; } =
    [
        new CleanTarget
        {
            Id = "temp-user", Name = "Temporários do usuário", IsChecked = true,
            Description = "Pasta %TEMP%. Arquivos em uso são ignorados.",
            Folders = () => [Path.GetTempPath()],
        },
        new CleanTarget
        {
            Id = "temp-win", Name = "Temporários do Windows", IsChecked = true,
            Description = @"C:\Windows\Temp.",
            Folders = () => [Win("Temp")],
        },
        new CleanTarget
        {
            Id = "wer", Name = "Relatórios de erro do Windows", IsChecked = true,
            Description = "Relatórios de travamentos já enviados ou na fila.",
            Folders = () => [Common(@"Microsoft\Windows\WER\ReportArchive"), Common(@"Microsoft\Windows\WER\ReportQueue")],
        },
        new CleanTarget
        {
            Id = "shaders", Name = "Cache de shaders (DirectX, NVIDIA, AMD)",
            Description = "Use depois de atualizar o driver de vídeo. Os jogos recompilam os shaders na próxima vez " +
                          "(pode travar um pouco no começo da partida).",
            Folders = () =>
            [
                Local("D3DSCache"), Local(@"NVIDIA\DXCache"), Local(@"NVIDIA\GLCache"),
                LocalLow(@"NVIDIA\PerDriverVersion\DXCache"),
                Local(@"AMD\DxCache"), Local(@"AMD\DxcCache"), Local(@"AMD\VkCache"),
            ],
        },
        new CleanTarget
        {
            Id = "prefetch", Name = "Prefetch",
            Description = "O Windows recria sozinho. Programas podem abrir um pouco mais devagar na primeira vez.",
            Folders = () => [Win("Prefetch")],
        },
    ];

    public static Task<long> MeasureAsync(CleanTarget t) => Task.Run(() =>
    {
        long total = 0;
        foreach (var dir in t.Folders().Where(Directory.Exists))
        {
            try
            {
                foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", Opts))
                {
                    try { total += f.Length; } catch { /* sumiu no meio */ }
                }
            }
            catch { /* sem acesso */ }
        }
        return total;
    });

    public static Task<CleanResult> CleanAsync(IEnumerable<CleanTarget> targets) => Task.Run(() =>
    {
        long freed = 0; int files = 0, skipped = 0;
        foreach (var dir in targets.SelectMany(t => t.Folders()).Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
        {
            List<FileInfo> list;
            try { list = new DirectoryInfo(dir).EnumerateFiles("*", Opts).ToList(); }
            catch { continue; }

            foreach (var f in list)
            {
                try
                {
                    long len = f.Length;
                    if (f.IsReadOnly) f.IsReadOnly = false;
                    f.Delete();
                    freed += len; files++;
                }
                catch { skipped++; }
            }

            // Pastas vazias, das mais fundas para as de cima. A pasta raiz fica.
            try
            {
                foreach (var d in Directory.EnumerateDirectories(dir, "*", Opts).OrderByDescending(d => d.Length).ToList())
                {
                    try { Directory.Delete(d, recursive: false); } catch { /* não vazia ou em uso */ }
                }
            }
            catch { }
        }
        return new CleanResult(freed, files, skipped);
    });

    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };
}
