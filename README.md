# Windows Crash Monitor

Windows Crash Monitor is a local Windows desktop application for observing process failures,
correlating crash evidence, analyzing available dump files, and presenting rule-based diagnostic
reports.

### Build

Run it from an elevated Windows terminal:

```powershell
dotnet run --project src/CrashMonitor.PoC/CrashMonitor.PoC.csproj
```

## Phase 0 proof of concept

The `CrashMonitor.PoC` project validates the minimum feasibility assumptions:

- kernel ETW process start/stop observation;
- Windows Application Event Log crash-event subscription;
- normalized process and crash events written as JSON;
- clean Ctrl+C shutdown.

For Application Error 1000 and Windows Error Reporting 1001, the prototype extracts
known named fields and the observed version-0 unnamed EventData layouts. The faulting
PID comes only from Application Error EventData, not Event Log execution metadata.
The experimental in-memory matcher links WER 1001 to Application Error 1000 by Report
ID, then compares the Application Error PID and creation FILETIME against observed ETW
start events. A unique start within two seconds is reported as a **candidate**, not a
confirmed identity. The two-second tolerance is provisional and has not been validated
across Windows versions or ETW delays; missing ETW events can also conceal PID reuse.
It does not classify crashes. Unknown layouts remain unparsed; raw event XML is retained.
Event XML and WER paths can contain sensitive data, so protect any captured output.
The normalized WER event keeps `ProcessId` null; a separate correlation observation may
show the PID inherited from its linked Application Error event.

ETW start output includes the PID, event timestamp, process name, command line, and
`ImageFileName` as supplied by ETW. The image field may be only a name rather than a full
path; the command line is not a reliable substitute for an executable path. ETW stop
events are emitted separately. The start-event timestamp is used as an approximation
to creation time, not asserted to be the exact creation FILETIME.

If a Report ID is missing, WER remains unlinked; an Application Error event can still
match independently. Missing PID, creation time, or ETW start leaves the event unmatched.
Conflicting candidates or multiple Application Error events with the same Report ID
remain ambiguous rather than choosing a process. Event arrival order is handled within
the current session, but there is no startup snapshot, replay, or persistent history.
Duplicate crash records are ignored by event record ID or identical XML. At most 4,096
starts and 256 crash events are retained; eviction is logged and can make matches
incomplete.


The monitor creates a uniquely named ETW session and reports provider enablement,
processing failures, and lost-event counts at startup and shutdown. Process output
includes the provider, event name, event ID, and opcode. In the tested classic kernel
events, TraceEvent reports event ID `65535`; the start and stop opcodes are `1` and `2`.
Existing sessions are not intentionally attached to or restarted. Process command
lines can contain sensitive data.

No SQLite, WPF, dump analysis, diagnostic rules, or application-wide configuration is implemented
in this phase.

## CrashTestApp

`CrashTestApp` is a standalone .NET console utility for manually exercising the Windows Crash Monitor.

### Build

From the repository root:

```powershell
dotnet build tools\CrashTestApp\CrashTestApp.csproj
```

### Run scenarios

Run each command from the repository root:

```powershell
dotnet run --project tools\CrashTestApp\CrashTestApp.csproj -- normal
dotnet run --project tools\CrashTestApp\CrashTestApp.csproj -- exception
dotnet run --project tools\CrashTestApp\CrashTestApp.csproj -- access-violation
dotnet run --project tools\CrashTestApp\CrashTestApp.csproj -- long-running
```

Each scenario prints the process ID, process name, executable path, scenario name, and UTC start
timestamp.

- `normal` prints a message and exits with code 0.
- `exception` throws an unhandled `InvalidOperationException`. The runtime terminates the process
  with a non-zero exit code.
- `access-violation` reads one byte from invalid native address `0x1` in this test process only.
  This is a deliberately isolated self-crash, not a way to test another process. In the current
  .NET 10 environment it surfaced as an unhandled managed `AccessViolationException` and exited
  with the runtime's unhandled-managed-exception code, not native status `0xC0000005`. Runtime
  behavior and resulting Windows event payloads can vary, so this optional scenario is not a
  substitute for a native access-violation fixture. Use it only when a self-crashing test process
  is acceptable.
- `long-running` remains active until Ctrl+C or external termination.

### Forced termination

Start `long-running` and note the printed PID:

```powershell
dotnet run --project tools\CrashTestApp\CrashTestApp.csproj -- long-running
```

From another PowerShell window, substitute the printed PID:

```powershell
Stop-Process -Id <PID> -Force
```

Forced termination bypasses the application's normal shutdown path and generally does not create
the same unhandled-exception evidence as an application crash. A monitor may observe the process
exit, but should not classify it as a confirmed crash without matching crash evidence.

### Expected monitor evidence

While running `CrashMonitor.PoC` in an elevated terminal, the monitor should ideally:

- report process start and stop observations for all scenarios, including PID and timestamps;
- observe a Windows Application Error and/or Windows Error Reporting event for the unhandled
  exception and access-violation scenarios, where Windows emits one and permissions allow reading
  it;
- not treat a normal exit or a forced termination as a confirmed crash based on process exit alone;
- preserve provider, event ID, event timestamp, and process identity fields from any crash event.

Event availability and payload fields vary by Windows version, policy, and runtime behavior. The
POC's event correlation is not implied by this test app and must be validated separately.
