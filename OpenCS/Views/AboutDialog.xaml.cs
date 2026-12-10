using System.Reflection;
using System.Windows;

namespace OpenCS.Views;

/// <summary>Показывает версию и идентификатор сборки запущенного OpenCS.</summary>
public partial class AboutDialog : Window
{
    public AboutDialog()
    {
        InitializeComponent();

        Assembly assembly = typeof(AboutDialog).Assembly;
        string? informationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        string[]? parts = informationalVersion?.Split('+', 2);
        VersionText.Text = parts?[0] ?? assembly.GetName().Version?.ToString() ?? string.Empty;
        if (parts is [_, { Length: > 0 } revision])
        {
            BuildText.Text = revision[..Math.Min(8, revision.Length)];
        }
        else
        {
            BuildLabel.Visibility = Visibility.Collapsed;
            BuildText.Visibility = Visibility.Collapsed;
        }
    }
}
