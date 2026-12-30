using MemBooster.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace MemBooster;

/// <summary>
/// Entry point (replaces the one XAML generates, see DISABLE_XAML_GENERATED_MAIN in the
/// project file) so a one-click boost can run and exit before any of WinUI is started.
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (QuickBoost.IsRequested(args))
        {
            return QuickBoost.Run(args);
        }

        if (RestartedAsAdministrator(args))
        {
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(startup =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });

        return 0;
    }

    // "Always run as administrator": one Windows prompt instead of opening the app twice.
    // Saying no to the prompt just opens it with normal rights.
    private static bool RestartedAsAdministrator(string[] args)
    {
        try
        {
            return !args.Contains(QuickBoost.ElevationTriedArgument, StringComparer.OrdinalIgnoreCase)
                && !AdminService.IsCurrentProcessElevated()
                && new ProfileService().LoadSettings().AlwaysAdmin
                && AdminService.RelaunchAsAdministrator([.. args, QuickBoost.ElevationTriedArgument]);
        }
        catch
        {
            return false;
        }
    }
}
