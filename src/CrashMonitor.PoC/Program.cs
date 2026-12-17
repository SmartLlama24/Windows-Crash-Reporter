using System.Security.Principal;
using CrashMonitor.PoC;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

if (args.Length > 1 || (args.Length == 1 && args[0] is not ("--raw" or "--help")))
{
    await Console.Error.WriteLineAsync("Usage: CrashMonitor.PoC [--raw|--help]").ConfigureAwait(false);
    return 2;
}

if (args is ["--help"])
{
    await Console.Out.WriteLineAsync("Usage: CrashMonitor.PoC [--raw|--help]").ConfigureAwait(false);
    return 0;
}

using var identity = WindowsIdentity.GetCurrent();
if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
{
    await Console.Error.WriteLineAsync("Administrator privileges are required for the kernel ETW session. Restart from an elevated terminal.").ConfigureAwait(false);
    return 1;
}

var originalError = Console.Error;
StreamWriter? logOutput = null;
try
{
    var builder = Host.CreateApplicationBuilder();
    var raw = args is ["--raw"] || Console.IsOutputRedirected || Console.IsInputRedirected;
    MonitorHost.Configure(builder, raw);
    var configuredPath = builder.Configuration["Monitoring:LogPath"];
    var logPath = configuredPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CrashMonitor", "logs", $"monitor-{Environment.ProcessId}.jsonl");
    logPath = Path.GetFullPath(logPath);
    Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
    logOutput = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
    await originalError.WriteLineAsync($"Diagnostic log: {logPath}").ConfigureAwait(false);
    Console.SetError(logOutput);

    using var host = builder.Build();
    var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CrashMonitor.Host");
    var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
    using var started = lifetime.ApplicationStarted.Register(() => logger.LogInformation("Host started"));
    using var stopping = lifetime.ApplicationStopping.Register(() => logger.LogInformation("Host stopping"));
    using var stopped = lifetime.ApplicationStopped.Register(() => logger.LogInformation("Host stopped"));
    logger.LogInformation("Host starting");
    try
    {
        await MonitorHost.StartAsync(host).ConfigureAwait(false);
        await host.WaitForShutdownAsync().ConfigureAwait(false);
        return 0;
    }
    catch (Exception ex)
    {
        logger.LogCritical(ex, "Host failed");
        await originalError.WriteLineAsync($"Monitoring failed: {ex.Message}. See diagnostic log: {logPath}").ConfigureAwait(false);
        return 1;
    }
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
{
    await originalError.WriteLineAsync($"Could not initialize monitoring: {ex.Message}").ConfigureAwait(false);
    return 1;
}
finally
{
    Console.SetError(originalError);
    if (logOutput is not null) { await logOutput.DisposeAsync().ConfigureAwait(false); }
}
