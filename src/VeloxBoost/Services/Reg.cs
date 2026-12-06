using Microsoft.Win32;

namespace VeloxBoost.Services;

public enum RegHive { HKLM, HKCU }

/// <summary>
/// Um valor de registro que um ajuste escreve. <see cref="Default"/> é o padrão do Windows
/// (null = o valor não existe por padrão e deve ser apagado).
/// </summary>
public sealed record RegSetting(RegHive Hive, string Path, string Name, RegistryValueKind Kind, object Value, object? Default)
{
    public string Id => $"{Hive}\\{Path}|{Name}";
    public static RegSetting Dword(RegHive h, string path, string name, int value, int? def)
        => new(h, path, name, RegistryValueKind.DWord, value, def);
    public static RegSetting Str(RegHive h, string path, string name, string value, string? def)
        => new(h, path, name, RegistryValueKind.String, value, def);
}

/// <summary>Valor original guardado antes de o VeloxBoost mexer.</summary>
public sealed class OriginalValue
{
    public RegHive Hive { get; set; }
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Exists { get; set; }
    public RegistryValueKind Kind { get; set; }
    public long? Number { get; set; }
    public string? Text { get; set; }
    public string[]? Multi { get; set; }
}

public static class Reg
{
    static readonly RegistryKey Hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    public static RegistryKey Base(RegHive h) => h == RegHive.HKLM ? Hklm : Registry.CurrentUser;

    public static string FullName(RegHive h, string path)
        => (h == RegHive.HKLM ? "HKEY_LOCAL_MACHINE\\" : "HKEY_CURRENT_USER\\") + path;

    public static bool KeyExists(RegHive h, string path)
    {
        using var k = Base(h).OpenSubKey(path);
        return k != null;
    }

    public static object? Read(RegHive h, string path, string name)
    {
        using var k = Base(h).OpenSubKey(path);
        return k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }

    public static void Write(RegSetting s)
    {
        using var k = Base(s.Hive).CreateSubKey(s.Path, writable: true);
        k.SetValue(s.Name, s.Value, s.Kind);
    }

    public static void Delete(RegHive h, string path, string name)
    {
        using var k = Base(h).OpenSubKey(path, writable: true);
        k?.DeleteValue(name, throwOnMissingValue: false);
    }

    public static bool Matches(RegSetting s)
    {
        var v = Read(s.Hive, s.Path, s.Name);
        return s.Kind switch
        {
            RegistryValueKind.DWord => v is int i && unchecked((uint)i) == unchecked((uint)Convert.ToInt32(s.Value)),
            RegistryValueKind.String => v is string str && string.Equals(str.Trim(), (string)s.Value, StringComparison.OrdinalIgnoreCase),
            _ => Equals(v, s.Value),
        };
    }

    public static OriginalValue Snapshot(RegHive h, string path, string name)
    {
        var o = new OriginalValue { Hive = h, Path = path, Name = name };
        using var k = Base(h).OpenSubKey(path);
        if (k?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } v) return o;

        o.Exists = true;
        o.Kind = k.GetValueKind(name);
        switch (o.Kind)
        {
            case RegistryValueKind.DWord: o.Number = (int)v; break;
            case RegistryValueKind.QWord: o.Number = (long)v; break;
            case RegistryValueKind.String:
            case RegistryValueKind.ExpandString: o.Text = (string)v; break;
            case RegistryValueKind.MultiString: o.Multi = (string[])v; break;
            case RegistryValueKind.Binary: o.Text = Convert.ToBase64String((byte[])v); break;
            default: o.Text = v.ToString(); break;
        }
        return o;
    }

    public static void RestoreSnapshot(OriginalValue o)
    {
        if (!o.Exists)
        {
            Delete(o.Hive, o.Path, o.Name);
            return;
        }
        using var k = Base(o.Hive).CreateSubKey(o.Path, writable: true);
        switch (o.Kind)
        {
            case RegistryValueKind.DWord: k.SetValue(o.Name, (int)(o.Number ?? 0), o.Kind); break;
            case RegistryValueKind.QWord: k.SetValue(o.Name, o.Number ?? 0L, o.Kind); break;
            case RegistryValueKind.String:
            case RegistryValueKind.ExpandString: k.SetValue(o.Name, o.Text ?? "", o.Kind); break;
            case RegistryValueKind.MultiString: k.SetValue(o.Name, o.Multi ?? [], o.Kind); break;
            case RegistryValueKind.Binary: k.SetValue(o.Name, Convert.FromBase64String(o.Text ?? ""), o.Kind); break;
        }
    }
}
