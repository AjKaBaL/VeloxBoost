using System.IO;
using System.Text.Json;
using System.Windows.Markup;

namespace VeloxBoost.Services;

// =====================================================================
//  Idioma: português (padrão) ou inglês. Cada texto é escrito nos dois
//  idiomas no mesmo lugar: L.T("português", "English").
// =====================================================================

public static class L
{
    public const string Pt = "pt", En = "en";

    static string SettingsFile => Path.Combine(BackupService.DataDir, "settings.json");

    /// <summary>Idioma atual. VELOX_LANG troca o idioma sem salvar (usado só pelos testes).</summary>
    public static string Current { get; private set; } = Load();

    public static bool IsEnglish => Current == En;

    /// <summary>Falso até alguém escolher o idioma pela primeira vez.</summary>
    public static bool IsChosen =>
        Environment.GetEnvironmentVariable("VELOX_LANG") is { Length: > 0 } || File.Exists(SettingsFile);

    public static string T(string pt, string en) => IsEnglish ? en : pt;

    static string Load()
    {
        if (Environment.GetEnvironmentVariable("VELOX_LANG") is { Length: > 0 } env)
            return env.Equals(En, StringComparison.OrdinalIgnoreCase) ? En : Pt;
        try
        {
            if (File.Exists(SettingsFile)
                && JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) is { Language: En })
                return En;
        }
        catch { /* arquivo estragado: fica em português */ }
        return Pt;
    }

    public static void Save(string language)
    {
        Current = language == En ? En : Pt;
        Directory.CreateDirectory(BackupService.DataDir);
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Settings { Language = Current }));
    }

    sealed class Settings
    {
        public string Language { get; set; } = Pt;
    }
}

/// <summary>Texto nos dois idiomas no XAML: Text="{l:T 'Início', 'Home'}".</summary>
public sealed class T(string pt, string en) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(pt, en);
}
