using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MemBooster.Services;

/// <summary>
/// Reads the Windows and hardware facts <see cref="GameReadyRules"/> judges. Read-only: it
/// changes nothing, needs no administrator rights and takes a few milliseconds. Anything
/// that can't be read is left out rather than guessed.
/// </summary>
public static class GameReadyProbe
{
    private const string GpuPreferencesPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private static readonly Guid PowerSaverScheme = new("a1841308-3541-4fab-bc81-f71556f20b4a");

    public static GameReadyFacts Read(string? gamePath, Action<string>? trace = null)
    {
        T Try<T>(string what, T fallback, Func<T> read)
        {
            try
            {
                return read();
            }
            catch (Exception ex)
            {
                trace?.Invoke($"Game Ready: couldn't read {what}: {ex.Message}");
                return fallback;
            }
        }

        var gameExe = gamePath is not null && gamePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? gamePath : null;
        return new GameReadyFacts
        {
            Displays = Try<IReadOnlyList<DisplayFact>>("displays", [], ReadDisplays),
            MemoryModules = Try<IReadOnlyList<MemoryModule>>("memory modules", [], () => ParseMemoryModules(ReadSmbios())),
            OnBattery = Try("power source", null, ReadOnBattery),
            PowerSaver = Try("power plan", false, () => PowerPlanService.GetActiveScheme() == PowerSaverScheme),
            GameModeOff = Try("Game Mode", false, () => User(@"Software\Microsoft\GameBar", "AutoGameModeEnabled") is 0),
            BackgroundRecording = Try("background recording", false, () => User(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled") is 1),
            WindowedOptimisations = Try("windowed optimisations", true, () =>
                HasSetting(User(GpuPreferencesPath, "DirectXUserGlobalSettings") as string, "SwapEffectUpgradeEnable", "1")),
            GpuScheduling = Try("GPU scheduling", null, () => Machine(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode") is int mode ? mode == 2 : (bool?)null),
            PointerPrecision = Try("pointer precision", false, () => User(@"Control Panel\Mouse", "MouseSpeed") is "1" or "2"),
            MemoryIntegrity = Try("memory integrity", false, () =>
                Machine(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled") is 1),
            GraphicsCards = Try<IReadOnlyList<string>>("graphics cards", [], ReadGraphicsCards),
            GameName = gameExe is null ? null : GameLauncher.DisplayName(gameExe),
            GameUsesFastGpu = Try("GPU preference", false, () =>
                gameExe is not null && HasSetting(User(GpuPreferencesPath, gameExe) as string, "GpuPreference", "2")),
            SystemDrive = Try("free space", null, ReadSystemDrive)
        };
    }

    /// <summary>Windows keeps these as one "Name=Value;Name=Value;" string.</summary>
    public static bool HasSetting(string? settings, string name, string value) =>
        (settings ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(s => s.Equals($"{name}={value}", StringComparison.OrdinalIgnoreCase));

    /// <summary>Sets one entry in such a string and keeps every other one as it is.</summary>
    public static string MergeSetting(string? settings, string name, string value) =>
        string.Concat((settings ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !s.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            .Append($"{name}={value}")
            .Select(s => s + ";"));

    /// <summary>Fitted memory modules from a raw SMBIOS table (type 17 records).</summary>
    public static IReadOnlyList<MemoryModule> ParseMemoryModules(ReadOnlySpan<byte> raw)
    {
        const int headerLength = 8; // RawSMBIOSData, before the table itself.
        var modules = new List<MemoryModule>();
        for (var at = headerLength; at + 4 <= raw.Length;)
        {
            var type = raw[at];
            var length = raw[at + 1];
            if (length < 4 || at + length > raw.Length)
            {
                break;
            }

            if (type == 17 && length >= 0x17)
            {
                var record = raw.Slice(at, length);
                var size = Word(record, 0x0C);
                if (size is not 0 and not 0xFFFF) // 0: empty slot. 0xFFFF: unknown.
                {
                    modules.Add(new MemoryModule(
                        (MemoryKind)record[0x12],
                        (MemoryForm)record[0x0E],
                        Speed(record, 0x15),
                        Speed(record, 0x20)));
                }
            }

            // The record's strings follow it, ended by two zero bytes.
            at += length;
            while (at + 1 < raw.Length && (raw[at] != 0 || raw[at + 1] != 0))
            {
                at++;
            }

            at += 2;
            if (type == 127)
            {
                break;
            }
        }

        return modules;

        static int Word(ReadOnlySpan<byte> record, int offset) =>
            offset + 2 <= record.Length ? BinaryPrimitives.ReadUInt16LittleEndian(record[offset..]) : 0;

        static int Speed(ReadOnlySpan<byte> record, int offset) => Word(record, offset) is var v && v == 0xFFFF ? 0 : v;
    }

    private static object? User(string path, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return key?.GetValue(name);
    }

    private static object? Machine(string path, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key?.GetValue(name);
    }

    private static DriveFact? ReadSystemDrive()
    {
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        return drive.TotalSize > 0 ? new DriveFact(drive.AvailableFreeSpace, drive.TotalSize) : null;
    }

    private static bool? ReadOnBattery()
    {
        const byte noBattery = 128;
        const byte unknown = 255;
        return GetSystemPowerStatus(out var status) && status.BatteryFlag != unknown && (status.BatteryFlag & noBattery) == 0
            ? status.ACLineStatus == 0
            : null;
    }

    private static byte[] ReadSmbios()
    {
        const uint rsmb = 0x52534D42;
        var size = GetSystemFirmwareTable(rsmb, 0, null, 0);
        if (size == 0)
        {
            return [];
        }

        var buffer = new byte[size];
        return GetSystemFirmwareTable(rsmb, 0, buffer, size) == 0 ? [] : buffer;
    }

    private static IEnumerable<DISPLAY_DEVICE> Adapters()
    {
        const uint mirroring = 0x8;
        for (uint i = 0; i < 64; i++)
        {
            var device = new DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevices(null, i, ref device, 0))
            {
                yield break;
            }

            if ((device.StateFlags & mirroring) == 0)
            {
                yield return device;
            }
        }
    }

    private static IReadOnlyList<string> ReadGraphicsCards() => Adapters()
        .Select(d => d.DeviceString)
        .Where(n => n.Length > 0 && !n.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private static IReadOnlyList<DisplayFact> ReadDisplays()
    {
        const uint attached = 0x1;
        const int current = -1;
        const uint interlaced = 0x2;
        var displays = new List<DisplayFact>();
        foreach (var adapter in Adapters().Where(a => (a.StateFlags & attached) != 0))
        {
            var mode = NewMode();
            if (!EnumDisplaySettings(adapter.DeviceName, current, ref mode) || mode.dmDisplayFrequency <= 1)
            {
                continue; // 0 and 1 mean "the hardware default", so the real rate is unknown.
            }

            var best = mode.dmDisplayFrequency;
            var other = NewMode();
            for (var i = 0; i < 5000 && EnumDisplaySettings(adapter.DeviceName, i, ref other); i++)
            {
                if (other.dmPelsWidth == mode.dmPelsWidth
                    && other.dmPelsHeight == mode.dmPelsHeight
                    && other.dmBitsPerPel == mode.dmBitsPerPel
                    && (other.dmDisplayFlags & interlaced) == 0)
                {
                    best = Math.Max(best, other.dmDisplayFrequency);
                }
            }

            displays.Add(new DisplayFact((int)mode.dmPelsWidth, (int)mode.dmPelsHeight, (int)mode.dmDisplayFrequency, (int)best));
        }

        return displays;
    }

    private static DEVMODE NewMode() => new() { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE info, uint flags);

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE info);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint table, [Out] byte[]? buffer, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }
}

public sealed record DisplayFact(int Width, int Height, int CurrentHz, int BestHz);

public sealed record DriveFact(long FreeBytes, long TotalBytes);

/// <param name="RatedSpeed">MT/s the module reports it can do; 0 when unknown.</param>
/// <param name="ConfiguredSpeed">MT/s it runs at now; 0 when unknown.</param>
public sealed record MemoryModule(MemoryKind Kind, MemoryForm Form, int RatedSpeed, int ConfiguredSpeed);

// SMBIOS numbers; only the ones the rules use have names.
public enum MemoryKind : byte { Ddr4 = 0x1A, Ddr5 = 0x22 }

public enum MemoryForm : byte { Dimm = 0x09, SoDimm = 0x0D }

public sealed record GameReadyFacts
{
    public IReadOnlyList<DisplayFact> Displays { get; init; } = [];
    public IReadOnlyList<MemoryModule> MemoryModules { get; init; } = [];

    /// <summary>Null on a PC without a battery.</summary>
    public bool? OnBattery { get; init; }
    public bool PowerSaver { get; init; }
    public bool GameModeOff { get; init; }
    public bool BackgroundRecording { get; init; }
    public bool WindowedOptimisations { get; init; } = true;

    /// <summary>Null when the graphics driver doesn't offer it.</summary>
    public bool? GpuScheduling { get; init; }
    public bool PointerPrecision { get; init; }
    public bool MemoryIntegrity { get; init; }
    public IReadOnlyList<string> GraphicsCards { get; init; } = [];

    /// <summary>The chosen game, when it's an .exe Windows can hold a GPU preference for.</summary>
    public string? GameName { get; init; }
    public bool GameUsesFastGpu { get; init; }
    public DriveFact? SystemDrive { get; init; }
}
