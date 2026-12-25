using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace MemBooster.Services;

/// <summary>
/// High performance power plan for one gaming session.
///
/// Unlike a stopped service, Windows remembers the active power plan across restarts, so
/// the switch back is arranged up front: the original plan is written to disk and to a
/// one-time sign-in entry before anything changes. "One restart returns your normal
/// workstation" therefore holds even if Mem-Booster is never opened again.
/// </summary>
public sealed class PowerPlanService
{
    // Built into Windows. Hidden or missing on some Modern Standby laptops.
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    private const string RunOncePath = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string RunOnceName = "MemBoosterRestorePowerPlan";
    private readonly string _statePath;

    public PowerPlanService(string appDataDirectory)
    {
        _statePath = Path.Combine(appDataDirectory, "power-session.json");
    }

    public bool IsActive => File.Exists(_statePath);

    /// <summary>Returns null on success, otherwise a message for the user.</summary>
    public string? Activate(Action<string>? trace = null)
    {
        var current = GetActiveScheme();
        if (current is null)
        {
            return "Couldn't read the current power plan, so it was left alone.";
        }

        if (current == HighPerformance)
        {
            return IsActive ? null : "High performance is already your normal power plan.";
        }

        // Way back first, change second.
        if (!Save(new PowerSession(current.Value.ToString("D"), DateTime.UtcNow.ToString("O"))) || !SetRunOnce(current.Value))
        {
            Forget();
            return "Couldn't set up the automatic switch back, so the power plan was left alone.";
        }

        var scheme = HighPerformance;
        var error = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        if (error != 0)
        {
            Forget();
            trace?.Invoke($"High performance plan refused: error={error}");
            return "This PC doesn't offer the High performance plan, so the power plan was left alone.";
        }

        trace?.Invoke($"Power plan: {current:D} -> High performance (switches back at next sign-in or with Back to normal)");
        return null;
    }

    /// <summary>Puts the original plan back. Returns null when done or when there was nothing to do.</summary>
    public string? Restore(Action<string>? trace = null)
    {
        var session = Load();
        if (session is null || !Guid.TryParse(session.OriginalScheme, out var original))
        {
            Forget();
            return null;
        }

        // Changed since (by you or another tool)? Then that choice wins.
        if (GetActiveScheme() is { } active && active != HighPerformance)
        {
            trace?.Invoke($"Power plan already changed to {active:D}; left as it is");
            Forget();
            return null;
        }

        var error = PowerSetActiveScheme(IntPtr.Zero, ref original);
        if (error != 0)
        {
            trace?.Invoke($"Power plan restore failed: error={error}");
            return "Couldn't switch the power plan back. You can change it in Windows Settings > System > Power.";
        }

        trace?.Invoke($"Power plan restored: {original:D}");
        Forget();
        return null;
    }

    /// <summary>
    /// Startup housekeeping: after a restart the sign-in entry has normally done its job;
    /// if it didn't run, finish the switch back here.
    /// </summary>
    public void RestoreIfRestarted(Action<string>? trace = null)
    {
        var session = Load();
        if (session is null)
        {
            return;
        }

        var bootUtc = DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (StartedBeforeBoot(session, bootUtc))
        {
            Restore(trace);
        }
    }

    public static bool StartedBeforeBoot(PowerSession session, DateTime bootUtc)
    {
        return DateTime.TryParse(
                   session.StartedUtc,
                   System.Globalization.CultureInfo.InvariantCulture,
                   System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                   out var started)
               && started < bootUtc;
    }

    internal static Guid? GetActiveScheme()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var pointer) != 0 || pointer == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStructure<Guid>(pointer);
            }
            finally
            {
                LocalFree(pointer);
            }
        }
        catch
        {
            return null;
        }
    }

    private static bool SetRunOnce(Guid original)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunOncePath);
            key.SetValue(RunOnceName, $"\"{Path.Combine(Environment.SystemDirectory, "powercfg.exe")}\" /setactive {original:D}", RegistryValueKind.String);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void Forget()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunOncePath, writable: true);
            key?.DeleteValue(RunOnceName, throwOnMissingValue: false);
        }
        catch
        {
            // Worst case it sets the original plan again at sign-in.
        }

        try
        {
            File.Delete(_statePath);
        }
        catch
        {
            // Retried at the next launch.
        }
    }

    private bool Save(PowerSession session)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            File.WriteAllText(_statePath, JsonSerializer.Serialize(session, AppJsonContext.Default.PowerSession));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private PowerSession? Load()
    {
        try
        {
            return File.Exists(_statePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(_statePath), AppJsonContext.Default.PowerSession)
                : null;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}

public sealed record PowerSession(string OriginalScheme, string StartedUtc);
