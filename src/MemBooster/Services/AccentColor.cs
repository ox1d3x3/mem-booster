namespace MemBooster.Services;

/// <summary>
/// The one colour the app uses for emphasis; everything else is neutral grey. Each has a
/// light and a dark shade for text and icons, and a fill dark enough for white text.
/// </summary>
/// <param name="OnDark">For icons and text on the dark theme, 0xRRGGBB.</param>
/// <param name="OnLight">The same on the light theme.</param>
/// <param name="Fill">Buttons and ticks, with white on top.</param>
public sealed record AccentColor(string Id, uint OnDark, uint OnLight, uint Fill, uint FillHover, uint FillPressed)
{
    public static IReadOnlyList<AccentColor> All { get; } =
    [
        new("Blue", 0x4C9AFF, 0x1D5FD6, 0x2563EB, 0x3069EC, 0x1D4FC0),
        new("Violet", 0xA78BFA, 0x6D3FD9, 0x6D45DB, 0x7850E0, 0x5933BC),
        new("Orange", 0xFF8A4C, 0xB8480F, 0xC2410C, 0xC9470F, 0x9F350A),
        new("Red", 0xFF6B6B, 0xC42B2B, 0xC81E2C, 0xD42D3B, 0xA51823),
        new("Green", 0x34D399, 0x0B7A4B, 0x0F7A43, 0x12834A, 0x0C6437)
    ];

    /// <summary>Blue when the name is missing or unknown.</summary>
    public static AccentColor Find(string? id) =>
        All.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    // Every accent brush in App.xaml's theme dictionaries, by the shade it uses.
    public static readonly string[] TextKeys =
        ["MbAccentBrush", "MbSelectedRowBrush", "HyperlinkButtonForeground", "ProgressBarForeground", "ComboBoxItemPillFillBrush"];

    public static readonly string[] FillKeys =
    [
        "MbTickBrush", "AccentButtonBackground", "ToggleButtonBackgroundChecked",
        "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked",
        "CheckBoxCheckBackgroundFillIndeterminate", "CheckBoxCheckBackgroundStrokeIndeterminate",
        "ToggleSwitchFillOn", "ToggleSwitchStrokeOn"
    ];

    // The same names plus PointerOver and Pressed.
    public static readonly string[] StatefulFillKeys =
    [
        "AccentButtonBackground", "ToggleButtonBackgroundChecked",
        "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked",
        "CheckBoxCheckBackgroundFillIndeterminate", "CheckBoxCheckBackgroundStrokeIndeterminate",
        "ToggleSwitchFillOn", "ToggleSwitchStrokeOn"
    ];

    /// <summary>Every accent brush with its colour for one theme.</summary>
    public IEnumerable<(string Key, uint Color)> Brushes(bool dark)
    {
        foreach (var key in TextKeys)
        {
            yield return (key, dark ? OnDark : OnLight);
        }

        yield return ("HyperlinkButtonForegroundPointerOver", dark ? OnDark : OnLight);
        yield return ("HyperlinkButtonForegroundPressed", dark ? OnDark : OnLight);
        foreach (var key in FillKeys)
        {
            yield return (key, Fill);
        }

        foreach (var key in StatefulFillKeys)
        {
            yield return (key + "PointerOver", FillHover);
            yield return (key + "Pressed", FillPressed);
        }
    }
}
