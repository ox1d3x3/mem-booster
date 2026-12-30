using MemBooster.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MemBooster.Views;

/// <summary>Buttons on the settings page. The names match the buttons' Tag in XAML.</summary>
public enum SettingsCommand
{
    Services,
    StartupApps,
    DeviceOptimise,
    Revert,
    Theme,
    Updates,
    Diagnostics,
    Logs,
    GitHub
}

/// <summary>Options and tools. It only displays things and reports clicks.</summary>
public sealed partial class SettingsView : UserControl
{
    private bool _loading;

    public event Action<SettingsCommand>? CommandRequested;
    public event Action? OptionsChanged;
    public event Action<string>? AccentChanged;

    public SettingsView()
    {
        InitializeComponent();
    }

    public bool ConfirmBoost => ConfirmSwitch.IsOn;
    public bool SmartClose => SmartSwitch.IsOn;
    public bool FastBoost => FastSwitch.IsOn;
    public bool AlwaysAdmin => AdminSwitch.IsOn;

    public void Show(AppSettings settings, bool darkTheme, bool canRevert, string updateText)
    {
        _loading = true; // Toggled also fires when code sets a switch.
        ConfirmSwitch.IsOn = settings.ConfirmBoost;
        SmartSwitch.IsOn = settings.SmartClose;
        FastSwitch.IsOn = settings.FastBoost;
        AdminSwitch.IsOn = settings.AlwaysAdmin;
        _loading = false;
        ThemeButton.Content = darkTheme ? "Light theme" : "Dark theme";
        RevertButton.IsEnabled = canRevert;
        UpdateButton.Content = updateText;
    }

    private void Option_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loading)
        {
            OptionsChanged?.Invoke();
        }
    }

    private void Accent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string accent })
        {
            AccentChanged?.Invoke(accent);
        }
    }

    private void Command_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<SettingsCommand>(tag, out var command))
        {
            CommandRequested?.Invoke(command);
        }
    }
}
