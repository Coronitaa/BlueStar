using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using BlueStar.Core.Interfaces;
using BlueStar.Infrastructure;
using BlueStar.Infrastructure.Cli;
using BlueStar.Infrastructure.Launcher;
using BlueStar.Infrastructure.Workshop;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace BlueStar.App;

/// <summary>
/// Entry point. Besides starting the WPF app, BlueStar.exe hosts the DepotDownloader command line used for Workshop
/// downloads, so it runs on BlueStar's own self-contained .NET runtime and needs no system-wide .NET install
/// (a fresh Windows and the Microsoft Store package have none).
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == DepotDownloaderHost.HostSwitch)
        {
            return RunDepotDownloader(args[1..]);
        }

        if (args.Length > 1 && args[0] == HeadlessLaunch.Switch)
        {
            return RunHeadlessLaunch(args[1], args.Contains(HeadlessLaunch.ViaSteamShortcutSwitch));
        }

        if (BlueStarCli.IsCliInvocation(args))
        {
            return RunCli(args[1..]);
        }

        // Before the first XAML dictionary is parsed: Motion.xaml durations depend on it.
        BlueStar.App.Helpers.MotionPolicy.SeedFromSettingsFile();
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    /// <summary>No UI and no single-instance mutex: a running BlueStar window must not block a Steam shortcut.</summary>
    private static int RunHeadlessLaunch(string instanceId, bool viaSteamShortcut = false)
    {
        DepotDownloaderHost.HostExecutablePath = Environment.ProcessPath;
        var logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueStar", "logs", "bluestar-launch-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7)
            .WriteTo.Console()
            .CreateLogger();

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddSerilog(logger, dispose: true));
        services.AddSingleton<IDebugLogService>(new BlueStar.Infrastructure.Services.DebugLogService());
        services.AddBlueStar();
        using var provider = services.BuildServiceProvider();

        return HeadlessLaunch.RunAsync(
                provider.GetRequiredService<IInstanceManager>(),
                provider.GetRequiredService<IGameLauncher>(),
                instanceId,
                Console.Out,
                NotifyRunningUi,
                viaSteamShortcut: viaSteamShortcut)
            .GetAwaiter().GetResult();
    }

    /// <summary>
    /// Agent-native CLI (<c>BlueStar.exe cli ...</c>). No UI; stdout carries only command
    /// output (logs go to file) so <c>--json</c> stays parseable.
    /// </summary>
    private static int RunCli(string[] args)
    {
        AttachParentConsole();
        DepotDownloaderHost.HostExecutablePath = Environment.ProcessPath;
        var logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BlueStar", "logs", "bluestar-cli-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7)
            .CreateLogger();

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddSerilog(logger, dispose: true));
        services.AddSingleton<IDebugLogService>(new BlueStar.Infrastructure.Services.DebugLogService());
        services.AddBlueStar();
        using var provider = services.BuildServiceProvider();

        var cliOut = Console.Out;
        Console.SetOut(TextWriter.Null);
        try
        {
            return provider.GetRequiredService<BlueStarCli>()
                .RunAsync(args, cliOut, Console.Error, Console.In,
                    interactive: !Console.IsInputRedirected)
                .GetAwaiter().GetResult();
        }
        finally
        {
            Console.SetOut(cliOut);
            cliOut.Flush();
            Console.Error.Flush();
        }
    }

    /// <summary>
    /// BlueStar.exe is a GUI-subsystem binary: launched from a terminal it has no console,
    /// so Console.Out goes nowhere unless the caller redirected it (agents piping stdout
    /// already work). Attach to the parent console and reopen the standard streams when
    /// they are not redirected, so interactive use and the REPL behave like a real CLI.
    /// </summary>
    private static void AttachParentConsole()
    {
        if (Console.IsOutputRedirected && Console.IsErrorRedirected && Console.IsInputRedirected)
            return;
        if (!AttachConsole(AttachParentProcess))
            return;

        if (!Console.IsOutputRedirected)
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Encoding.UTF8) { AutoFlush = true });
        if (!Console.IsErrorRedirected)
            Console.SetError(new StreamWriter(Console.OpenStandardError(), Encoding.UTF8) { AutoFlush = true });
        if (!Console.IsInputRedirected)
            Console.SetIn(new StreamReader(Console.OpenStandardInput(), Encoding.UTF8));
    }

    private const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint processId);

    private static void NotifyRunningUi(Guid instanceId)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", App.IpcPipeName, PipeDirection.Out);
            client.Connect(500);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(HeadlessLaunch.InstanceChangedMessage + instanceId);
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            // No BlueStar window open: nothing to refresh.
        }
    }

    private static int RunDepotDownloader(string[] args)
    {
        try
        {
            return DepotDownloaderHost.RunCommandLine(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex is TargetInvocationException { InnerException: { } inner } ? inner : ex);
            return 1;
        }
        finally
        {
            Console.Out.Flush();
            Console.Error.Flush();
        }
    }
}
