using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Trip.WinUI.Services;

namespace Trip.WinUI;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (args is ["--render-preview", var file])
            return Task.Run(() => PreviewWorker.Run(file)).GetAwaiter().GetResult();

        Application.Start(parameters =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
        return 0;
    }
}
