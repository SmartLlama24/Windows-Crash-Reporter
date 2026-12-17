namespace CrashMonitor.PoC;

public sealed record CorrelationObservation(
    string ProviderName,
    int EventId,
    long? EventRecordId,
    Guid? ReportId,
    int? ProcessId,
    DateTimeOffset? ProcessStartTimestamp,
    string Status);

// Experimental, in-memory evidence matching; a match is a candidate, not proof.
public sealed class Phase0Correlator
{
    private static readonly TimeSpan StartTolerance = TimeSpan.FromSeconds(2);
    private readonly object gate = new();
    private readonly List<ObservedProcessEvent> starts = [];
    private readonly List<ObservedCrashEvent> crashes = [];
    private readonly Dictionary<ObservedCrashEvent, CorrelationObservation> previous = [];
    private readonly Action<string> warning;

    public Phase0Correlator(Action<string>? warning = null)
    {
        this.warning = warning ?? Console.Error.WriteLine;
    }

    public IReadOnlyList<CorrelationObservation> ObserveProcess(ObservedProcessEvent process)
    {
        lock (gate)
        {
            if (process.Action != ObservedProcessAction.Started ||
                starts.Any(start => start.ProcessId == process.ProcessId && start.Timestamp == process.Timestamp))
            {
                return [];
            }

            if (starts.Count == 4096)
            {
                starts.RemoveAt(0);
                warning("Phase 0 correlation: oldest process start evicted; matches may be incomplete.");
            }

            starts.Add(process);
            return Recalculate();
        }
    }

    public IReadOnlyList<CorrelationObservation> ObserveCrash(ObservedCrashEvent crash)
    {
        lock (gate)
        {
            if (crashes.Any(existing =>
                (crash.EventRecordId is not null && existing.EventRecordId == crash.EventRecordId &&
                 existing.ProviderName == crash.ProviderName && existing.EventId == crash.EventId) ||
                (crash.RawXml is not null && existing.RawXml == crash.RawXml)))
            {
                return [];
            }

            if (crashes.Count == 256)
            {
                previous.Remove(crashes[0]);
                crashes.RemoveAt(0);
                warning("Phase 0 correlation: oldest crash event evicted; matches may be incomplete.");
            }

            crashes.Add(crash);
            return Recalculate();
        }
    }

    private List<CorrelationObservation> Recalculate()
    {
        List<CorrelationObservation> changes = [];
        foreach (var crash in crashes)
        {
            var result = Match(crash);
            if (!previous.TryGetValue(crash, out var old) || old != result)
            {
                previous[crash] = result;
                changes.Add(result);
            }
        }

        return changes;
    }

    private CorrelationObservation Match(ObservedCrashEvent crash)
    {
        ObservedCrashEvent application = crash;
        if (crash.EventId == 1001 && crash.ProviderName.Equals("Windows Error Reporting", StringComparison.OrdinalIgnoreCase))
        {
            if (crash.ReportId is null)
            {
                return Result(crash, null, null, "missing-report-id");
            }

            var reports = crashes.Where(item =>
                item.EventId == 1000 &&
                item.ProviderName.Equals("Application Error", StringComparison.OrdinalIgnoreCase) &&
                item.ReportId == crash.ReportId).ToArray();
            if (reports.Length != 1)
            {
                return Result(crash, null, null, reports.Length == 0 ? "unmatched-report" : "ambiguous-report");
            }

            application = reports[0];
        }
        else if (crash.EventId != 1000 || !crash.ProviderName.Equals("Application Error", StringComparison.OrdinalIgnoreCase))
        {
            return Result(crash, null, null, "unsupported-event");
        }

        if (application.ProcessId is null)
        {
            return Result(crash, null, null, "missing-pid");
        }

        if (application.ProcessCreationTime is null)
        {
            return Result(crash, application.ProcessId, null, "missing-process-creation-time");
        }

        var candidates = starts.Where(start =>
            start.ProcessId == application.ProcessId &&
            (start.Timestamp - application.ProcessCreationTime.Value).Duration() <= StartTolerance &&
            start.Timestamp <= application.Timestamp).ToArray();
        return candidates.Length == 1
            ? Result(crash, application.ProcessId, candidates[0].Timestamp, "candidate-match")
            : Result(crash, application.ProcessId, null, candidates.Length == 0 ? "unmatched-process" : "ambiguous-process");
    }

    private static CorrelationObservation Result(ObservedCrashEvent crash, int? pid, DateTimeOffset? start, string status) =>
        new(crash.ProviderName, crash.EventId, crash.EventRecordId, crash.ReportId, pid, start, status);
}
