using System.Diagnostics;
using System.Runtime.InteropServices;

if (args.Length != 1 || args[0] is "-h" or "--help")
{
    await PrintUsageAsync().ConfigureAwait(false);
    return args.Length == 1 ? 0 : 2;
}

var scenario = args[0].ToLowerInvariant();
if (scenario is not ("normal" or "exception" or "access-violation" or "long-running"))
{
    await PrintUsageAsync().ConfigureAwait(false);
    return 2;
}

var process = Process.GetCurrentProcess();
await Console.Out.WriteLineAsync($"PID: {process.Id}").ConfigureAwait(false);
await Console.Out.WriteLineAsync($"Process: {process.ProcessName}").ConfigureAwait(false);
await Console.Out.WriteLineAsync($"Executable: {Environment.ProcessPath ?? "unknown"}").ConfigureAwait(false);
await Console.Out.WriteLineAsync($"Scenario: {scenario}").ConfigureAwait(false);
await Console.Out.WriteLineAsync($"Started (UTC): {DateTimeOffset.UtcNow:O}").ConfigureAwait(false);

switch (scenario)
{
    case "normal":
        await Console.Out.WriteLineAsync("Exiting normally with exit code 0.").ConfigureAwait(false);
        return 0;

    case "exception":
        await Console.Out.WriteLineAsync("Throwing an unhandled InvalidOperationException.").ConfigureAwait(false);
        throw new InvalidOperationException("CrashTestApp controlled unhandled exception.");

    case "access-violation":
        await Console.Out.WriteLineAsync("Reading from an invalid native address to trigger an access violation.").ConfigureAwait(false);
        _ = Marshal.ReadByte(new IntPtr(1));
        return 0;

    case "long-running":
        await RunLongRunningAsync().ConfigureAwait(false);
        return 0;

    default:
        return 2;
}

static async Task RunLongRunningAsync()
{
    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler handler = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        cancellation.Cancel();
    };

    Console.CancelKeyPress += handler;
    try
    {
        await Console.Out.WriteLineAsync("Long-running scenario active. Press Ctrl+C to exit, or terminate this PID externally.")
            .ConfigureAwait(false);
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token).ConfigureAwait(false);
    }
    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
    {
        await Console.Out.WriteLineAsync("Interrupted; exiting normally with exit code 0.").ConfigureAwait(false);
    }
    finally
    {
        Console.CancelKeyPress -= handler;
    }
}

static async Task PrintUsageAsync()
{
    await Console.Out.WriteLineAsync("Usage: CrashTestApp <normal|exception|access-violation|long-running>")
        .ConfigureAwait(false);
}
