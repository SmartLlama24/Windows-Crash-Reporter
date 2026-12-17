namespace CrashMonitor.PoC;

public enum ObservedProcessAction
{
    Started,
    Exited
}

public sealed record ObservedProcessEvent(
    ObservedProcessAction Action,
    int ProcessId,
    int? ParentProcessId,
    string? ProcessName,
    string? CommandLine,
    DateTimeOffset Timestamp,
    int? ExitStatus,
    string? ImageFileName = null,
    string? ProviderName = null,
    int? EventId = null,
    string? EventName = null,
    int? Opcode = null);

public sealed record ObservedCrashEvent(
    string ProviderName,
    int EventId,
    DateTimeOffset Timestamp,
    int? ProcessId,
    string? ProcessName,
    string? RenderedMessage,
    string? RawXml,
    Guid? ReportId = null,
    string? EventName = null,
    string? ExceptionCode = null,
    string? ExceptionInformation = null,
    string? ApplicationPath = null,
    string? FaultingModule = null,
    string[]? AttachedFiles = null,
    string? ReportPath = null,
    DateTimeOffset? ProcessCreationTime = null,
    long? EventRecordId = null);
