using System.IO.Pipes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Trip.App.Services;
using Trip.App.ViewModels;
using Trip.Storage;

namespace Trip.WinUI;
public partial class App : Application
{
    public static MainWindow Main { get; private set; } = null!;
    internal static string? CheckOutput { get; set; }
    ServiceProvider? services;
    Mutex? instance;
    readonly CancellationTokenSource quit = new();
    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => { e.Handled = true; if (Main != null) Main.Report(e.Exception.Message); };
    }
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
#if DEBUG
        var arguments = Environment.GetCommandLineArgs();
        int check = Array.IndexOf(arguments, "--verify-ui");
        if (check >= 0 && check + 1 < arguments.Length)
        {
            var output = Path.GetFullPath(arguments[check + 1]); CheckOutput = output;
            var store = new WorkspaceStore(Path.Combine(output, "workspace"), Path.Combine(output, "projects"));
            Main = new MainWindow(new MainViewModel(store, new Dialogs()));
            var starting = Main.LoadWorkspace(arguments.Contains("--startup-check") ? null : Path.Combine(output, "sample.trip"));
            Main.Activate();
            await starting;
            if (arguments.Contains("--startup-check"))
            {
                await Trip.WinUI.Checks.NativeUiChecks.RunStartup(output);
                Main.Close();
                return;
            }
            if (arguments.Contains("--cloud-check")) await Trip.WinUI.Checks.NativeUiChecks.RunCloud(output);
            else if (arguments.Contains("--hover-probe")) Trip.WinUI.Checks.NativeUiChecks.StartHoverProbe(output);
            else if (arguments.Contains("--pdf-hover-only")) await Trip.WinUI.Checks.NativeUiChecks.RunPdfHover(output);
            else if (arguments.Contains("--drop-scroll")) await Main.VerifyDropViewport(output);
            else if (arguments.Contains("--polish-only")) await Trip.WinUI.Checks.NativeUiChecks.RunPolish(output);
            else if (arguments.Contains("--hover-only")) await Trip.WinUI.Checks.NativeUiChecks.RunHoverRegression(output);
            else if (arguments.Contains("--interaction-only")) await Trip.WinUI.Checks.NativeUiChecks.RunInteractions(output);
            else if (arguments.Contains("--tutorial-only")) await Trip.WinUI.Checks.NativeUiChecks.RunTutorial(output);
            else if (arguments.Contains("--pdf-timing")) await Trip.WinUI.Checks.NativeUiChecks.RunPdfTiming(output);
            else if (arguments.Contains("--preview-memory")) await Trip.WinUI.Checks.NativeUiChecks.RunPreviewLifetime(output);
            else if (arguments.Contains("--budget-revision")) await Trip.WinUI.Checks.NativeUiChecks.RunBudgetRevision(output);
            else if (arguments.Contains("--forms-only")) await Trip.WinUI.Checks.NativeUiChecks.RunForms(output);
            else if (arguments.Contains("--features-only")) await Trip.WinUI.Checks.NativeUiChecks.RunFeatures(output);
            else await Trip.WinUI.Checks.NativeUiChecks.Run(output);
            if (!arguments.Contains("--hold")) Main.Close();
            else { Main.Title = "旅行规划 · 隔离验收"; Main.ViewModel.SidebarVisible = true; var area = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(Main.AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Primary).WorkArea; Main.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(area.Width * .88), (int)(area.Height * .88))); }
            return;
        }
#endif
        var name = "TripPlanner.Native." + Environment.UserName.Replace('\\', '_');
        var path = Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(a => a.EndsWith(".trip", StringComparison.OrdinalIgnoreCase));
        instance = new Mutex(true, "Local\\" + name, out bool first);
        if (!first)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out);
                await pipe.ConnectAsync(2500);
                using var writer = new StreamWriter(pipe);
                await writer.WriteLineAsync(path ?? "");
                Exit();
                return;
            }
            catch (Exception e)
            {
                // Do not open another writer against the same workspace.
                var error = new Window
                {
                    Title = "旅行规划",
                    Content = new Microsoft.UI.Xaml.Controls.TextBlock
                    {
                        Text = "另一个窗口正在运行，无法传递文件。请返回已有窗口。" + e.Message,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(24)
                    }
                };
                error.Activate();
                return;
            }
        }
        services = new ServiceCollection().AddSingleton<WorkspaceStore>().AddSingleton<Dialogs>().AddSingleton<MainViewModel>().BuildServiceProvider();
        var workspace = services.GetRequiredService<WorkspaceStore>();
        Main = new MainWindow(services.GetRequiredService<MainViewModel>());
        Main.Closed += (_, _) => { quit.Cancel(); services?.Dispose(); instance?.Dispose(); };
        var ready = InitializeWindow(Main, workspace, path);
        Main.Activate();
        // Listen before loading the workspace: a second launch during startup would
        // otherwise time out. Forwarded files wait until initialization finishes.
        _ = Listen(name, ready);
        await ready;
    }
    internal static async Task InitializeWindow(MainWindow window, WorkspaceStore workspace, string? path)
    {
        bool firstLaunch = workspace.NeedsTutorial;
        if (firstLaunch)
        {
            try { await workspace.BeginTutorial(); }
            catch (Exception error) { window.Report("无法保存教程状态：" + error.Message); }
        }
        await window.LoadWorkspace(path);
        if (firstLaunch)
            window.ShowTutorial(async () =>
            {
                try { await workspace.CompleteTutorial(); window.CloseUtility(); }
                catch (Exception error) { window.Report("无法保存教程状态：" + error.Message); }
            });
    }
    async Task Listen(string name, Task ready)
    {
        while (!quit.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(quit.Token);
                using var reader = new StreamReader(pipe);
                var path = await reader.ReadLineAsync(quit.Token);
                Main.DispatcherQueue.TryEnqueue(async () =>
                {
                    Main.Activate();
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        try { await ready; await Main.ViewModel.OpenPath(path); }
                        catch (Exception e) { Main.Report(e.Message); }
                    }
                });
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { await Task.Delay(500, quit.Token); }
        }
    }
}

