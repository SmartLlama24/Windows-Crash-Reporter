using System.Diagnostics.Eventing.Reader;
using System.Security.Principal;
using System.Text.Json;
using System.Xml;
using CrashMonitor.PoC;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;

await Console.Out.WriteLineAsync("Windows Crash Monitor - Phase 0 ETW/Event Log proof of concept").ConfigureAwait(false);
await Console.Out.WriteLineAsync("This process emits experimental evidence matches; it does not persist, classify, or diagnose crashes.").ConfigureAwait(false);

if (!IsAdministrator())
{
    await Console.Error.WriteLineAsync("Administrator privileges are required for the kernel ETW session.").ConfigureAwait(false);
    await Console.Error.WriteLineAsync("Restart this prototype from an elevated terminal.").ConfigureAwait(false);
    return 1;
}

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancelHandler = (_, args) =>
{
    args.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancelHandler;

var sessionName = $"CrashMonitor-Phase0-{Guid.NewGuid():N}";
using var session = new TraceEventSession(sessionName, TraceEventSessionOptions.NoRestartOnCreate);
var correlator = new Phase0Correlator();
Task? etwTask = null;

using var crashWatcher = CreateCrashWatcher();
crashWatcher.EventRecordWritten += (_, args) =>
{
    if (args.EventException is not null)
    {
        Console.Error.WriteLine($"Event Log subscription error: {args.EventException}");
        return;
    }

    if (args.EventRecord is not null)
    {
        using var record = args.EventRecord;
        WriteEventLogRecord(record, correlator);
    }
};
try
{
    LogEtw("enabling", sessionName,
        $"Provider={KernelTraceEventParser.ProviderName}; guid={KernelTraceEventParser.ProviderGuid}; keyword=Process");
    session.EnableKernelProvider(KernelTraceEventParser.Keywords.Process);
    LogEtw("enabled", sessionName, $"Process keyword enabled; active={session.IsActive}; eventsLost={session.EventsLost}");
    var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    etwTask = Task.Run(() => RunEtwSession(session, correlator, ready));
    crashWatcher.Enabled = true;

    if (await Task.WhenAny(etwTask, ready.Task).ConfigureAwait(false) == etwTask)
    {
        await etwTask.ConfigureAwait(false);
        throw new InvalidOperationException("ETW event processing stopped before it was ready.");
    }

    await Console.Out.WriteLineAsync("Listening for process lifecycle events and Application crash events.").ConfigureAwait(false);
    await Console.Out.WriteLineAsync("Press Ctrl+C to stop.").ConfigureAwait(false);

    var stopped = Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token);
    if (await Task.WhenAny(etwTask, stopped).ConfigureAwait(false) == etwTask)
    {
        await etwTask.ConfigureAwait(false);
        throw new InvalidOperationException("ETW event processing stopped unexpectedly.");
    }
}
catch (Exception ex) when (ex is not OperationCanceledException)
{
    LogEtw("failure", sessionName, ex.ToString());
    throw;
}
finally
{
    crashWatcher.Enabled = false;
    if (session.IsActive)
    {
        LogEtw("stopping", sessionName, $"eventsLost={session.EventsLost}");
        session.Stop();
    }

    Console.CancelKeyPress -= cancelHandler;
}

if (etwTask is not null)
{
    await etwTask.ConfigureAwait(false);
}
await Console.Out.WriteLineAsync("Stopped.").ConfigureAwait(false);
return 0;

static bool IsAdministrator()
{
    using var identity = WindowsIdentity.GetCurrent();
    var principal = new WindowsPrincipal(identity);
    return principal.IsInRole(WindowsBuiltInRole.Administrator);
}

static EventLogWatcher CreateCrashWatcher()
{
    const string query =
        "*[System[Provider[@Name='Application Error'] or Provider[@Name='Windows Error Reporting']]]";
    var eventLogQuery = new EventLogQuery("Application", PathType.LogName, query);
    return new EventLogWatcher(eventLogQuery);
}

static void WriteEventLogRecord(EventRecord record, Phase0Correlator correlator)
{
    string? renderedMessage;
    try
    {
        renderedMessage = record.FormatDescription();
    }
    catch (EventLogException ex)
    {
        Console.Error.WriteLine($"Could not render event {record.Id}: {ex.Message}");
        renderedMessage = null;
    }

    var rawXml = record.ToXml();
    var timestamp = new DateTimeOffset(record.TimeCreated ?? DateTime.UtcNow);
    try
    {
        var observed = CrashEventParser.Parse(record.ProviderName, record.Id, timestamp, rawXml, renderedMessage)
            with { EventRecordId = record.RecordId };
        StructuredConsole.WriteCrashEvent(observed);
        StructuredConsole.WriteCorrelations(correlator.ObserveCrash(observed));
    }
    catch (XmlException ex)
    {
        Console.Error.WriteLine($"Could not parse event {record.Id} XML: {ex.Message}");
        StructuredConsole.WriteCrashEvent(new ObservedCrashEvent(
            record.ProviderName, record.Id, timestamp, null, null, renderedMessage, rawXml));
    }
}

static void LogEtw(string stage, string sessionName, string detail)
{
    Console.Error.WriteLine(JsonSerializer.Serialize(new { Component = "ETW", Stage = stage, Session = sessionName, Detail = detail }));
}

static void RunEtwSession(TraceEventSession session, Phase0Correlator correlator, TaskCompletionSource ready)
{
    session.Source.Kernel.ProcessStart += data =>
    {
        var timestamp = new DateTimeOffset(data.TimeStamp.ToUniversalTime());
        var observed = new ObservedProcessEvent(
            ObservedProcessAction.Started,
            data.ProcessID,
            data.ParentID,
            data.ProcessName,
            data.CommandLine,
            timestamp,
            null,
            data.ImageFileName,
            data.ProviderName,
            (int)data.ID,
            data.EventName,
            (int)data.Opcode);
        StructuredConsole.WriteProcessEvent(observed);
        StructuredConsole.WriteCorrelations(correlator.ObserveProcess(observed));
    };

    session.Source.Kernel.ProcessStop += data =>
    {
        var timestamp = new DateTimeOffset(data.TimeStamp.ToUniversalTime());
        StructuredConsole.WriteProcessEvent(new ObservedProcessEvent(
            ObservedProcessAction.Exited,
            data.ProcessID,
            null,
            string.IsNullOrWhiteSpace(data.ProcessName) ? Path.GetFileNameWithoutExtension(data.ImageFileName) : data.ProcessName,
            null,
            timestamp,
            data.ExitStatus,
            data.ImageFileName,
            data.ProviderName,
            (int)data.ID,
            data.EventName,
            (int)data.Opcode));
    };

    ready.SetResult();
    session.Source.Process();
}
