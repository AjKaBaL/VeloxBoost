using System.ComponentModel;
using System.Runtime.CompilerServices;
using VeloxBoost.Services;

namespace VeloxBoost.Models;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }
}

public enum TweakSection { Sistema, Gpu, Debloat, Energia, Rede }

/// <summary>Um ajuste com interruptor. Ou é só registro (<see cref="Settings"/>) ou tem ações próprias.</summary>
public sealed class Tweak : Observable
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required TweakSection Section { get; init; }
    public bool Recommended { get; init; }
    public string? Warning { get; init; }
    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    /// <summary>Valores de registro (calculados na hora, porque alguns dependem das placas de rede).</summary>
    public Func<IReadOnlyList<RegSetting>> Settings { get; init; } = static () => [];
    /// <summary>IDs de valores guardados que pertencem a este ajuste mesmo fora de <see cref="Settings"/>.</summary>
    public Func<string, bool>? Owns { get; init; }

    public Func<Task<bool>>? CheckCustom { get; init; }
    public Func<Task>? ApplyCustom { get; init; }
    public Func<Task>? RevertCustom { get; init; }
    public Func<Task>? AfterApply { get; init; }
    public Func<Task>? AfterRevert { get; init; }

    bool _isOn;
    public bool IsOn { get => _isOn; set => Set(ref _isOn, value); }

    bool _isIdle = true;
    public bool IsIdle { get => _isIdle; set => Set(ref _isIdle, value); }
}

public sealed class CleanTarget : Observable
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required Func<IEnumerable<string>> Folders { get; init; }

    bool _isChecked;
    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }

    string _sizeText = "—";
    public string SizeText { get => _sizeText; set => Set(ref _sizeText, value); }
}
