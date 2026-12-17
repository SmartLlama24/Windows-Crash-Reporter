using System.Text.Json;
using System.Threading.Channels;

namespace CrashMonitor.PoC;

public sealed record DisplayEntry(long Id, DateTimeOffset Timestamp, string Kind, string? ProcessName,
    int? ProcessId, string? ExceptionCode, Guid? ReportId, string Description, object Payload);

public sealed class DisplayFeed
{
    private static readonly IComparer<DisplayEntry> ChronologicalOrder = Comparer<DisplayEntry>.Create((left, right) =>
    {
        var comparison = left.Timestamp.CompareTo(right.Timestamp);
        return comparison != 0 ? comparison : left.Id.CompareTo(right.Id);
    });

    private readonly Channel<DisplayEntry> pending;
    private readonly Queue<DisplayEntry> history = new();
    private readonly List<DisplayEntry> chronologicalHistory = [];
    private readonly int historyCapacity;
    private long nextId;
    private long processes;
    private long candidates;
    private long omitted;
    private int lost = -1;
    private string monitoringStatus = "Starting";
    private string etwStatus = "Starting";
    private string eventLogStatus = "Starting";

    public DisplayFeed(int pendingCapacity = 1024, int historyCapacity = 200)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pendingCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(historyCapacity);
        this.historyCapacity = historyCapacity;
        pending = Channel.CreateBounded<DisplayEntry>(new BoundedChannelOptions(pendingCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
    }

    public long Processes => Interlocked.Read(ref processes);
    public long Candidates => Interlocked.Read(ref candidates);
    public long Omitted => Interlocked.Read(ref omitted);
    public int? EventsLost => Volatile.Read(ref lost) is var value && value >= 0 ? value : null;
    public string MonitoringStatus => Volatile.Read(ref monitoringStatus);
    public string EtwStatus => Volatile.Read(ref etwStatus);
    public string EventLogStatus => Volatile.Read(ref eventLogStatus);

    public void SetMonitoringStatus(string status) => Volatile.Write(ref monitoringStatus, status);
    public void SetEtwStatus(string status) => Volatile.Write(ref etwStatus, status);
    public void SetEventLogStatus(string status) => Volatile.Write(ref eventLogStatus, status);
    public void SetEventsLost(int? value) => Volatile.Write(ref lost, value ?? -1);

    public void PublishProcess(ObservedProcessEvent value)
    {
        if (value.Action == ObservedProcessAction.Started)
        {
            Interlocked.Increment(ref processes);
        }

        Publish(value.Timestamp, value.Action == ObservedProcessAction.Started ? "Start" : "Stop",
            value.ProcessName, value.ProcessId, null, null,
            value.Action == ObservedProcessAction.Exited ? $"Exit: {value.ExitStatus?.ToString() ?? "unknown"}" : "Process started", value);
    }

    public void PublishCrash(ObservedCrashEvent value)
    {
        var applicationError = value.EventId == 1000 && value.ProviderName.Equals("Application Error", StringComparison.OrdinalIgnoreCase);
        if (applicationError)
        {
            Interlocked.Increment(ref candidates);
        }

        var kind = applicationError ? "App Error" :
            value.EventId == 1001 && value.ProviderName.Equals("Windows Error Reporting", StringComparison.OrdinalIgnoreCase)
                ? "WER" : "Event";
        Publish(value.Timestamp, kind, value.ProcessName, value.ProcessId, value.ExceptionCode, value.ReportId,
            value.ExceptionInformation ?? value.EventName ?? $"{value.ProviderName} {value.EventId}", value);
    }

    public void PublishCorrelations(IEnumerable<CorrelationObservation> observations)
    {
        foreach (var value in observations)
        {
            Publish(DateTimeOffset.UtcNow, "Match", null, value.ProcessId, null, value.ReportId,
                $"{value.ProviderName} {value.EventId}: {value.Status}", value);
        }
    }

    public void PublishMessage(string kind, string message, object? payload = null) =>
        Publish(DateTimeOffset.UtcNow, kind, null, null, null, null, message, payload ?? new { Message = message });

    private void Publish(DateTimeOffset timestamp, string kind, string? name, int? pid, string? code,
        Guid? reportId, string description, object payload)
    {
        var entry = new DisplayEntry(Interlocked.Increment(ref nextId), timestamp, kind, name, pid, code, reportId, description, payload);
        if (!pending.Writer.TryWrite(entry))
        {
            Interlocked.Increment(ref omitted);
        }
    }

    public IReadOnlyList<DisplayEntry> Drain(int maxEntries = 1024)
    {
        var drained = new List<DisplayEntry>();
        while (drained.Count < maxEntries && pending.Reader.TryRead(out var entry))
        {
            drained.Add(entry);
            if (history.Count == historyCapacity)
            {
                var evicted = history.Dequeue();
                chronologicalHistory.RemoveAt(chronologicalHistory.BinarySearch(evicted, ChronologicalOrder));
                Interlocked.Increment(ref omitted);
            }

            history.Enqueue(entry);
            var index = chronologicalHistory.BinarySearch(entry, ChronologicalOrder);
            chronologicalHistory.Insert(~index, entry);
        }

        return drained;
    }

    public DisplayEntry[] Snapshot() => chronologicalHistory.ToArray();
    public void Complete() => pending.Writer.TryComplete();
    public bool IsCompleted => pending.Reader.Completion.IsCompleted;

    public static string Details(DisplayEntry entry) =>
        JsonSerializer.Serialize(entry.Payload, entry.Payload.GetType(), new JsonSerializerOptions { WriteIndented = true });
}
