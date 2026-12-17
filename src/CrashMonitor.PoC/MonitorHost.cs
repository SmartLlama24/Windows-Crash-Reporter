using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace CrashMonitor.PoC;

public sealed record MonitorOptions(bool Raw, TimeSpan LossPollInterval);

public static class MonitorHost
{
    public static async Task StartAsync(IHost host, CancellationToken cancellationToken = default)
    {
        try { await host.StartAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception)
        {
            try { await host.StopAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception ex)
            {
                host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CrashMonitor.Host")
                    .LogError(ex, "Cleanup after host startup failure failed");
            }
            throw;
        }
    }

    public static void Configure(HostApplicationBuilder builder, bool raw)
    {
        var configuredInterval = builder.Configuration["Monitoring:LossPollSeconds"];
        if (configuredInterval is not null &&
            (!int.TryParse(configuredInterval, out var seconds) || seconds < 1))
        {
            throw new InvalidOperationException("Monitoring:LossPollSeconds must be a positive integer.");
        }

        var interval = configuredInterval is null ? 2 : int.Parse(configuredInterval, System.Globalization.CultureInfo.InvariantCulture);
        builder.Services.AddSingleton(new MonitorOptions(raw, TimeSpan.FromSeconds(interval)));
        builder.Services.AddSingleton<DisplayFeed>();
        builder.Services.AddSingleton<Phase0Correlator>(services =>
        {
            var feed = services.GetRequiredService<DisplayFeed>();
            var logger = services.GetRequiredService<ILogger<Phase0Correlator>>();
            return new Phase0Correlator(message =>
            {
                logger.LogWarning("{CorrelationWarning}", message);
                feed.PublishMessage("Warning", message);
            });
        });
        builder.Services.AddSingleton<IMonitoringRuntime, MonitoringRuntime>();
        builder.Services.AddHostedService<PresentationService>();
        builder.Services.AddHostedService<MonitoringService>();
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole();
        builder.Services.Configure<ConsoleLoggerOptions>(options =>
        {
            options.LogToStandardErrorThreshold = LogLevel.Trace;
            options.QueueFullMode = ConsoleLoggerQueueFullMode.DropWrite;
        });
    }
}

public interface IMonitoringRuntime
{
    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
}

public sealed class MonitoringService(IMonitoringRuntime runtime, ILogger<MonitoringService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Starting monitoring sources");
        try { await runtime.StartAsync(cancellationToken).ConfigureAwait(false); }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Monitoring sources failed to start");
            throw;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Stopping monitoring sources");
        await runtime.StopAsync(cancellationToken).ConfigureAwait(false);
    }
}

public sealed class PresentationService(DisplayFeed feed, MonitorOptions options, ILogger<PresentationService> logger) : IHostedService
{
    private Task? task;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        task = Task.Run(async () =>
        {
            try { await ConsoleDashboard.RunAsync(feed, options.Raw).ConfigureAwait(false); }
            catch (Exception ex) { logger.LogError(ex, "Presentation stopped; monitoring continues"); }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        feed.Complete();
        if (task is null) { return; }
        try { await task.WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false); }
        catch (TimeoutException) { logger.LogWarning("Presentation did not finish within two seconds"); }
    }
}
