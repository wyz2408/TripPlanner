using System.IO.Pipes;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Trip.App.Services;
using Trip.App.ViewModels;
using Trip.App.Views;
using Trip.Storage;

namespace Trip.App;
public partial class App : Application
{
    Mutex? mutex; ServiceProvider? services; readonly CancellationTokenSource quit = new();
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e); DispatcherUnhandledException += (_, args) => { MessageBox.Show(args.Exception.Message, "旅行规划", MessageBoxButton.OK, MessageBoxImage.Error); args.Handled = true; };
        // Per-user mutex and pipe; never share another user's workspace.
        var suffix = Environment.UserName.Replace('\\', '_'); mutex = new Mutex(true, "Local\\TripPlanner.Native." + suffix, out bool first);
        if (!first) { try { using var pipe = new NamedPipeClientStream(".", "TripPlanner.Native." + suffix, PipeDirection.Out); await pipe.ConnectAsync(2500); using var writer = new StreamWriter(pipe); await writer.WriteLineAsync(e.Args.FirstOrDefault(a => a.EndsWith(".trip", StringComparison.OrdinalIgnoreCase)) ?? ""); } catch (Exception ex) { MessageBox.Show("已有窗口正在运行，无法传递文件：" + ex.Message); } Shutdown(); return; }
        services = new ServiceCollection().AddSingleton<WorkspaceStore>().AddSingleton<Dialogs>().AddSingleton<MainViewModel>().BuildServiceProvider(); var vm = services.GetRequiredService<MainViewModel>(); var window = new MainWindow { DataContext = vm }; MainWindow = window; window.Show(); await vm.Initialize(e.Args.FirstOrDefault(a => a.EndsWith(".trip", StringComparison.OrdinalIgnoreCase))); _ = Listen(suffix, vm);
    }
    async Task Listen(string suffix, MainViewModel vm)
    {
        while (!quit.IsCancellationRequested) { try { using var pipe = new NamedPipeServerStream("TripPlanner.Native." + suffix, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly); await pipe.WaitForConnectionAsync(quit.Token); using var reader = new StreamReader(pipe); var path = await reader.ReadLineAsync(quit.Token); await Dispatcher.InvokeAsync(async () => { MainWindow.WindowState = WindowState.Normal; MainWindow.Activate(); if (!string.IsNullOrWhiteSpace(path)) { try { await vm.OpenPath(path); } catch (Exception e) { vm.Notice = e.Message; } } }); } catch (OperationCanceledException) { break; } catch (Exception) { await Task.Delay(1000); } }
    }
    protected override void OnExit(ExitEventArgs e) { quit.Cancel(); services?.Dispose(); mutex?.Dispose(); base.OnExit(e); }
}
