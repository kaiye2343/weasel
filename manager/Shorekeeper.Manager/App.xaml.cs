using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;

namespace Shorekeeper.Manager;

public partial class App : Application
{
    static readonly TimeSpan PipeIoTimeout = TimeSpan.FromSeconds(3);
    Mutex? instance;
    bool ownsMutex;
    readonly CancellationTokenSource stopping = new();
    string pipeName = "";
    string? testRoot;

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);

    public static ThemeMode ParseRequestedTheme(string[] args)
    {
        int index = Array.IndexOf(args, "--theme");
        if (index < 0 || index + 1 >= args.Length) return ThemeMode.System;
        return args[index + 1].Trim().ToLowerInvariant() switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => ThemeMode.System
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        ThemeMode = ParseRequestedTheme(e.Args);
        bool test = e.Args.Contains("--instance-test");
        if ((e.Args.Contains("--preview-mode") && !test) || e.Args.Contains("--ui-smoke"))
        {
            base.OnStartup(e);
            OpenWindow();
            return;
        }

        string identity = WindowsIdentity.GetCurrent().User!.Value;
        if (test)
        {
            int index = Array.IndexOf(e.Args, "--data-root");
            if (index < 0 || index + 1 == e.Args.Length) { Shutdown(1); return; }
            testRoot = Path.GetFullPath(e.Args[index + 1]);
            identity += Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(testRoot)))[..16];
        }

        pipeName = "RimeSettingsCenter." + identity;
        instance = new Mutex(true, @"Local\" + pipeName, out bool first);
        ownsMutex = first;
        if (!first)
        {
            try
            {
                ActivateExistingInstanceAsync(pipeName).GetAwaiter().GetResult();
            }
            catch (IOException)
            {
                if (test) { instance.Dispose(); instance = null; Shutdown(1); return; }
                MessageBox.Show("设置中心正在启动，请稍后再打开。", "Rime 设置中心");
            }
            catch (UnauthorizedAccessException)
            {
                if (test) { instance.Dispose(); instance = null; Shutdown(1); return; }
                MessageBox.Show("设置中心已在另一权限上下文中打开，请检查现有窗口。", "Rime 设置中心");
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                if (test) { instance.Dispose(); instance = null; Shutdown(1); return; }
                MessageBox.Show("设置中心暂未响应，请检查已打开的窗口。", "Rime 设置中心");
            }
            instance.Dispose();
            instance = null;
            Shutdown();
            return;
        }

        base.OnStartup(e);
        _ = ListenAsync();
        if (test) _ = StopTestAfterTimeoutAsync();
        OpenWindow();
    }

    static async Task ActivateExistingInstanceAsync(string pipeName)
    {
        using var cts = new CancellationTokenSource(PipeIoTimeout);
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(cts.Token).ConfigureAwait(false);
        using var reader = new StreamReader(client, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 256, leaveOpen: true);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), bufferSize: 256, leaveOpen: true) { AutoFlush = true };
        string? line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
        if (int.TryParse(line, out int pid)) AllowSetForegroundWindow(pid);
        await writer.WriteLineAsync("activate".AsMemory(), cts.Token).ConfigureAwait(false);
    }

    void OpenWindow()
    {
        var args = Environment.GetCommandLineArgs();
        bool headlessTest = args.Contains("--ui-smoke") || args.Contains("--instance-test");
        var window = new MainWindow();
        if (headlessTest)
        {
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -32000;
            window.Top = -32000;
        }
        MainWindow = window;
        window.Show();
    }

    async Task StopTestAfterTimeoutAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stopping.Token);
            if (!stopping.IsCancellationRequested) Shutdown(1);
        }
        catch (OperationCanceledException) { }
    }

    async Task ListenAsync()
    {
        bool readyWritten = false;
        while (!stopping.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                if (!readyWritten && testRoot != null)
                {
                    Directory.CreateDirectory(testRoot);
                    File.WriteAllText(Path.Combine(testRoot, "instance-ready.txt"), Environment.ProcessId.ToString());
                    readyWritten = true;
                }

                await server.WaitForConnectionAsync(stopping.Token);
                var connected = server;
                server = null;
                _ = HandleClientAsync(connected);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (IOException)
            {
                server?.Dispose();
            }
        }
    }

    async Task HandleClientAsync(NamedPipeServerStream server)
    {
        using (server)
        {
            try
            {
                using var timeoutCts = new CancellationTokenSource(PipeIoTimeout);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token, timeoutCts.Token);
                using var writer = new StreamWriter(server, new UTF8Encoding(false), bufferSize: 256, leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 256, leaveOpen: true);

                await writer.WriteLineAsync(Environment.ProcessId.ToString().AsMemory(), linked.Token);
                if (await reader.ReadLineAsync(linked.Token) != "activate") return;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (testRoot != null)
                    {
                        File.WriteAllText(Path.Combine(testRoot, "instance-activated.txt"), Environment.ProcessId.ToString());
                        Shutdown();
                        return;
                    }
                    if (MainWindow is Window window)
                    {
                        window.Show();
                        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                        window.Activate();
                    }
                });
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        stopping.Cancel();
        if (instance != null)
        {
            if (ownsMutex)
            {
                try { instance.ReleaseMutex(); } catch (ApplicationException) { }
            }
            instance.Dispose();
            instance = null;
        }
        base.OnExit(e);
    }
}
