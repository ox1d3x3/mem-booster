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

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(startup =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });

        return 0;
    }
}
