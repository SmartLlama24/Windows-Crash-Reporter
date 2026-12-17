using System.Diagnostics.Eventing.Reader;
using System.Xml;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Kernel;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CrashMonitor.PoC;

public sealed class MonitoringRuntime(
    DisplayFeed feed,
    Phase0Correlator correlator,
    MonitorOptions options,
    IHostApplicationLifetime lifetime,
    ILogger<MonitoringRuntime> logger) : IMonitoringRuntime
{
    private TraceEventSession? session;
    private EventLogWatcher? watcher;
    private CancellationTokenSource? stopping;
    private Task? etwTask;
    private Task? lossTask;
    private Task? supervisionTask;
    private string? sessionName;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            stopping = new CancellationTokenSource();
            sessionName = $"CrashMonitor-Phase0-{Guid.NewGuid():N}";
            logger.LogInformation("Creating ETW session {SessionName}", sessionName);
            session = new TraceEventSession(sessionName, TraceEventSessionOptions.NoRestartOnCreate);
            feed.PublishMessage("Info", "Enabling kernel process events",
                new { Component = "ETW", Stage = "enabling", Session = sessionName, Provider = KernelTraceEventParser.ProviderName, Guid = KernelTraceEventParser.ProviderGuid });
            session.EnableKernelProvider(KernelTraceEventParser.Keywords.Process);
            feed.SetEtwStatus("Connected");
            feed.SetEventsLost(session.EventsLost);
            logger.LogInformation("ETW process provider enabled for {SessionName}; lost events {EventsLost}", sessionName, session.EventsLost);
            feed.PublishMessage("Info", "ETW process provider enabled",
                new { Component = "ETW", Stage = "enabled", Session = sessionName, EventsLost = session.EventsLost });
            lossTask = PollLossAsync(session, stopping.Token);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            etwTask = Task.Run(() => RunEtwSession(session, ready), CancellationToken.None);
            logger.LogInformation("Creating Application Event Log subscription");
            watcher = new EventLogWatcher(new EventLogQuery("Application", PathType.LogName,
                "*[System[Provider[@Name='Application Error'] or Provider[@Name='Windows Error Reporting']]]"));
            watcher.EventRecordWritten += OnEventRecord;
            feed.SetEventLogStatus("Connected");
            try { watcher.Enabled = true; }
            catch { feed.SetEventLogStatus("Error"); throw; }
            logger.LogInformation("Application Event Log subscription enabled");

            var completed = await Task.WhenAny(etwTask, ready.Task).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (completed == etwTask)
            {
                await etwTask.ConfigureAwait(false);
                throw new InvalidOperationException("ETW event processing stopped before it was ready.");
            }

            feed.SetMonitoringStatus(feed.EventLogStatus == "Connected" ? "Active" : "Degraded");
            feed.PublishMessage("Info", "Monitoring active. Ctrl+C stops the monitor.");
            supervisionTask = SuperviseAsync(etwTask);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Monitoring initialization failed");
            feed.SetMonitoringStatus("Error");
            feed.PublishMessage("Error", $"Monitoring failure: {ex.Message}");
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await StopAsync(cleanup.Token).ConfigureAwait(false);
            throw;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (stopping is not null) { await stopping.CancelAsync().ConfigureAwait(false); }
        if (watcher is not null)
        {
            try
            {
                watcher.Enabled = false;
                watcher.EventRecordWritten -= OnEventRecord;
                logger.LogInformation("Application Event Log subscription stopped");
            }
            catch (Exception ex) { logger.LogError(ex, "Event Log subscription cleanup failed"); }
            finally
            {
                try { watcher.Dispose(); }
                catch (Exception ex) { logger.LogError(ex, "Event Log subscription disposal failed"); }
            }
            watcher = null;
        }

        feed.SetEventLogStatus("Stopped");
        if (lossTask is not null)
        {
            try { await lossTask.ConfigureAwait(false); }
            catch (Exception ex) { logger.LogError(ex, "ETW loss monitoring failed during shutdown"); }
        }

        if (session is not null)
        {
            try
            {
                if (session.IsActive)
                {
                    feed.SetEventsLost(session.EventsLost);
                    logger.LogInformation("Stopping ETW session {SessionName}; lost events {EventsLost}", sessionName, session.EventsLost);
                    feed.PublishMessage("Info", "Stopping ETW session",
                        new { Component = "ETW", Stage = "stopping", Session = sessionName, EventsLost = session.EventsLost });
                    session.Stop();
                }
            }
            catch (Exception ex) { logger.LogError(ex, "ETW session stop failed for {SessionName}", sessionName); }
            finally
            {
                try { session.Dispose(); }
                catch (Exception ex) { logger.LogError(ex, "ETW session disposal failed for {SessionName}", sessionName); }
                session = null;
            }
        }

        if (etwTask is not null)
        {
            try { await etwTask.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("ETW processing did not finish before shutdown cancellation");
            }
            catch (Exception ex) { logger.LogError(ex, "ETW processing ended with an error"); }
        }

        if (supervisionTask is not null)
        {
            try { await supervisionTask.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("ETW supervision did not finish before shutdown cancellation");
            }
        }
        stopping?.Dispose();
        stopping = null;
        feed.SetEtwStatus("Stopped");
        feed.SetMonitoringStatus("Stopped");
        logger.LogInformation("Monitoring sources stopped");
    }

    private async Task SuperviseAsync(Task processing)
    {
        try
        {
            await processing.ConfigureAwait(false);
            if (stopping?.IsCancellationRequested == false)
            {
                logger.LogCritical("ETW processing stopped unexpectedly");
                feed.SetEtwStatus("Error");
                feed.SetMonitoringStatus("Error");
                feed.PublishMessage("Error", "ETW processing stopped unexpectedly");
                lifetime.StopApplication();
            }
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "ETW processing failed");
            feed.SetEtwStatus("Error");
            feed.SetMonitoringStatus("Error");
            feed.PublishMessage("Error", $"ETW processing failed: {ex.Message}");
            lifetime.StopApplication();
        }
    }

    private async Task PollLossAsync(TraceEventSession current, CancellationToken cancellationToken)
    {
        try
        {
            var previous = current.EventsLost;
            while (true)
            {
                await Task.Delay(options.LossPollInterval, cancellationToken).ConfigureAwait(false);
                var lost = current.EventsLost;
                feed.SetEventsLost(lost);
                if (lost > previous) { logger.LogWarning("ETW lost events increased from {Previous} to {Current}", previous, lost); }
                previous = lost;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            feed.SetEventsLost(null);
            logger.LogWarning(ex, "Could not read the ETW event-loss counter");
            feed.PublishMessage("Warning", $"Could not read ETW loss counter: {ex.Message}");
        }
    }

    private void OnEventRecord(object? sender, EventRecordWrittenEventArgs eventArgs)
    {
        if (eventArgs.EventException is not null)
        {
            feed.SetMonitoringStatus("Degraded");
            feed.SetEventLogStatus("Error");
            logger.LogError(eventArgs.EventException, "Event Log subscription error");
            feed.PublishMessage("Error", $"Event Log subscription error: {eventArgs.EventException}");
            return;
        }

        if (eventArgs.EventRecord is null) { return; }
        using var record = eventArgs.EventRecord;
        string? renderedMessage;
        try { renderedMessage = record.FormatDescription(); }
        catch (EventLogException ex)
        {
            logger.LogWarning(ex, "Could not render Event Log record {EventId}", record.Id);
            feed.PublishMessage("Warning", $"Could not render event {record.Id}: {ex.Message}");
            renderedMessage = null;
        }

        var rawXml = record.ToXml();
        var timestamp = new DateTimeOffset(record.TimeCreated ?? DateTime.UtcNow);
        try
        {
            var observed = CrashEventParser.Parse(record.ProviderName, record.Id, timestamp, rawXml, renderedMessage)
                with { EventRecordId = record.RecordId };
            logger.LogInformation("Crash event received from {Provider} event {EventId}, process {ProcessName}, PID {ProcessId}, exception {ExceptionCode}, report {ReportId}",
                observed.ProviderName, observed.EventId, observed.ProcessName, observed.ProcessId, observed.ExceptionCode, observed.ReportId);
            feed.PublishCrash(observed);
            PublishCorrelations(correlator.ObserveCrash(observed));
        }
        catch (XmlException ex)
        {
            logger.LogWarning(ex, "Could not parse Event Log record {EventId}", record.Id);
            feed.PublishMessage("Warning", $"Could not parse event {record.Id} XML: {ex.Message}");
            feed.PublishCrash(new ObservedCrashEvent(record.ProviderName, record.Id, timestamp, null, null, renderedMessage, rawXml));
        }
    }

    private void RunEtwSession(TraceEventSession current, TaskCompletionSource ready)
    {
        current.Source.Kernel.ProcessStart += data =>
        {
            var observed = new ObservedProcessEvent(
                ObservedProcessAction.Started, data.ProcessID, data.ParentID, data.ProcessName, data.CommandLine,
                new DateTimeOffset(data.TimeStamp.ToUniversalTime()), null, data.ImageFileName,
                data.ProviderName, (int)data.ID, data.EventName, (int)data.Opcode);
            logger.LogDebug("Process start {ProcessName} PID {ProcessId} at {Timestamp}", observed.ProcessName, observed.ProcessId, observed.Timestamp);
            feed.PublishProcess(observed);
            PublishCorrelations(correlator.ObserveProcess(observed));
        };
        current.Source.Kernel.ProcessStop += data =>
        {
            feed.PublishProcess(new ObservedProcessEvent(
                ObservedProcessAction.Exited, data.ProcessID, null,
                string.IsNullOrWhiteSpace(data.ProcessName) ? Path.GetFileNameWithoutExtension(data.ImageFileName) : data.ProcessName,
                null, new DateTimeOffset(data.TimeStamp.ToUniversalTime()), data.ExitStatus, data.ImageFileName,
                data.ProviderName, (int)data.ID, data.EventName, (int)data.Opcode));
            logger.LogDebug("Process stop PID {ProcessId}, exit status {ExitStatus}", data.ProcessID, data.ExitStatus);
        };
        ready.SetResult();
        current.Source.Process();
    }

    private void PublishCorrelations(IReadOnlyList<CorrelationObservation> observations)
    {
        feed.PublishCorrelations(observations);
        foreach (var observation in observations)
        {
            var rationale = observation.Status switch
            {
                "candidate-match" => "One observed start matched the PID and creation time",
                "unmatched-process" => "No observed process start matched",
                "ambiguous-process" => "Multiple process starts matched",
                "unmatched-report" => "No Application Error event matched the report ID",
                "ambiguous-report" => "Multiple Application Error events matched the report ID",
                "missing-report-id" => "Report ID is missing",
                "missing-pid" => "Faulting PID is missing",
                "missing-process-creation-time" => "Process creation time is missing",
                "unsupported-event" => "Event is not supported by the correlator",
                _ => "Correlation status is not recognized"
            };
            var level = observation.Status.StartsWith("ambiguous-", StringComparison.Ordinal) ? LogLevel.Warning : LogLevel.Information;
            logger.Log(level, "Correlation {Status} for {Provider} event {EventId}, report {ReportId}, PID {ProcessId}, start {ProcessStartTimestamp}: {Rationale}",
                observation.Status, observation.ProviderName, observation.EventId, observation.ReportId, observation.ProcessId, observation.ProcessStartTimestamp, rationale);
        }
    }
}
