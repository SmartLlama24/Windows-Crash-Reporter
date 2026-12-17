using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CrashMonitor.PoC.Tests;

public class MonitorHostTests
{
    [Fact]
    public void RequiredServicesAreRegisteredAsSharedInstances()
    {
        var builder = Host.CreateApplicationBuilder();
        MonitorHost.Configure(builder, raw: true);
        using var host = builder.Build();
        Assert.Same(host.Services.GetRequiredService<DisplayFeed>(), host.Services.GetRequiredService<DisplayFeed>());
        Assert.Same(host.Services.GetRequiredService<Phase0Correlator>(), host.Services.GetRequiredService<Phase0Correlator>());
        Assert.IsType<MonitoringRuntime>(host.Services.GetRequiredService<IMonitoringRuntime>());
        var services = host.Services.GetServices<IHostedService>().ToArray();
        Assert.Contains(services, service => service is PresentationService);
        Assert.Contains(services, service => service is MonitoringService);
    }

    [Fact]
    public async Task HostStartsAndStopsSourcesAndLogsLifecycle()
    {
        var runtime = new FakeRuntime();
        var logs = new CaptureLoggerProvider();
        using var host = CreateHost(runtime, logs);
        await MonitorHost.StartAsync(host);
        Assert.Equal(1, runtime.Starts);
        await host.StopAsync();
        Assert.Equal(1, runtime.Stops);
        Assert.True(host.Services.GetRequiredService<DisplayFeed>().IsCompleted);
        Assert.Contains(logs.Messages, message => message.Contains("Starting monitoring sources", StringComparison.Ordinal));
        Assert.Contains(logs.Messages, message => message.Contains("Stopping monitoring sources", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StartupFailureIsLoggedAndCleansUpPresentationAndRuntime()
    {
        var runtime = new FakeRuntime { FailStartup = true };
        var logs = new CaptureLoggerProvider();
        using var host = CreateHost(runtime, logs);
        await Assert.ThrowsAsync<InvalidOperationException>(() => MonitorHost.StartAsync(host));
        Assert.Equal(1, runtime.Stops);
        Assert.True(host.Services.GetRequiredService<DisplayFeed>().IsCompleted);
        Assert.Contains(logs.Messages, message => message.Contains("failed to start", StringComparison.Ordinal));
        Assert.Contains(logs.Records, record => record.Level == LogLevel.Critical && record.Message.Contains("failed to start", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CancellationReachesStartupAndCleanupStillRuns()
    {
        var runtime = new FakeRuntime { WaitForCancellation = true };
        using var host = CreateHost(runtime, new CaptureLoggerProvider());
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MonitorHost.StartAsync(host, cancellation.Token));
        Assert.True(runtime.Cancelled);
        Assert.Equal(1, runtime.Stops);
    }

    [Fact]
    public async Task StopFailureStillCompletesPresentation()
    {
        var runtime = new FakeRuntime { FailShutdown = true };
        using var host = CreateHost(runtime, new CaptureLoggerProvider());
        await MonitorHost.StartAsync(host);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StopAsync());
        Assert.Equal(1, runtime.Stops);
        Assert.True(host.Services.GetRequiredService<DisplayFeed>().IsCompleted);
    }

    [Fact]
    public void InvalidLossPollIntervalFailsConfiguration()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Monitoring:LossPollSeconds"] = "0"
        });
        var error = Assert.Throws<InvalidOperationException>(() => MonitorHost.Configure(builder, raw: true));
        Assert.Contains("LossPollSeconds", error.Message);
    }

    private static IHost CreateHost(FakeRuntime runtime, CaptureLoggerProvider logs)
    {
        var builder = Host.CreateApplicationBuilder();
        MonitorHost.Configure(builder, raw: true);
        builder.Services.Replace(ServiceDescriptor.Singleton<IMonitoringRuntime>(runtime));
        builder.Logging.AddProvider(logs);
        return builder.Build();
    }

    private sealed class FakeRuntime : IMonitoringRuntime
    {
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public bool FailStartup { get; init; }
        public bool FailShutdown { get; init; }
        public bool WaitForCancellation { get; init; }
        public bool Cancelled { get; private set; }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            Starts++;
            if (FailStartup) { throw new InvalidOperationException("test failure"); }
            if (WaitForCancellation)
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { Cancelled = cancellationToken.IsCancellationRequested; throw; }
            }
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Stops++;
            if (FailShutdown) { throw new InvalidOperationException("test shutdown failure"); }
            return Task.CompletedTask;
        }
    }

    private sealed class CaptureLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ConcurrentQueue<(LogLevel Level, string Message)> Records { get; } = new();
        public ILogger CreateLogger(string categoryName) => new CaptureLogger(Messages, Records);
        public void Dispose() { }
    }

    private sealed class CaptureLogger(ConcurrentQueue<string> messages, ConcurrentQueue<(LogLevel Level, string Message)> records) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            messages.Enqueue(message);
            records.Enqueue((logLevel, message));
        }
    }
}
