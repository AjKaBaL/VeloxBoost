using System.Windows;
using VeloxBoost.Services;

namespace VeloxBoost;

/// <summary>Escolha do idioma na primeira vez que o app abre (Português já vem marcado).</summary>
public partial class LanguageWindow : Window
{
    public LanguageWindow() => InitializeComponent();

    void Ok_Click(object sender, RoutedEventArgs e)
    {
        L.Save(English.IsChecked == true ? L.En : L.Pt);
        DialogResult = true;
    }
}
