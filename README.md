# Windows Crash Monitor

Windows Crash Monitor is a local Windows desktop application for observing process failures,
correlating crash evidence, analyzing available dump files, and presenting rule-based diagnostic
reports.

### Build

Run it from an elevated Windows terminal:

```powershell
dotnet run --project src\CrashMonitor.PoC\CrashMonitor.PoC.csproj
```

## Phase 0 proof of concept

The `CrashMonitor.PoC` project validates the minimum feasibility assumptions:

- kernel ETW process start/stop observation;
- Windows Application Event Log crash-event subscription;
- normalized process and crash events displayed in a bounded terminal dashboard;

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
processing failures, and periodically sampled lost-event counts. Process details
include the provider, event name, event ID, and opcode. In the tested classic kernel
events, TraceEvent reports event ID `65535`; the start and stop opcodes are `1` and `2`.
Existing sessions are not intentionally attached to or restarted. Process command
lines can contain sensitive data.

### Dashboard and raw output

Run the command above in an elevated interactive terminal. The dashboard refreshes four times
per second. Use Up/Down to select an event, Enter to view its complete structured payload
(including original Event Log XML where available), Up/Down to scroll the details, and Escape
to return. Ctrl+C stops monitoring.

The activity feed orders retained events by their source timestamp, oldest first, when available;
equal timestamps use their publish sequence. Late events are inserted in chronological order.
If an Event Log timestamp is missing, the existing listener substitutes the current time.
The history still evicts the oldest arrival, not necessarily the oldest timestamp. Status and
correlation entries use their observation time.

For newline-delimited JSON instead, use:

```powershell
dotnet run --project src\CrashMonitor.PoC\CrashMonitor.PoC.csproj -- --raw
```

`--help` displays usage. Redirected input or output automatically selects raw mode. If the
dashboard cannot render, it reports the error and attempts to switch to raw output; a failed
output stream does not stop monitoring.

The process count is the number of ETW start events received, not unique processes. The
Application Error count is Event 1000 observations, not deduplicated incidents or confirmed
crashes. The ETW loss counter is distinct from display omissions. Display omissions count
entries dropped when the 1,024-entry pending queue is full plus entries evicted from the
200-entry history; they do not indicate that monitoring or correlation dropped an event.
History and pending entries are bounded by count, not payload size. Details are available only
while retained in memory; raw mode emits original structured payloads in arrival order and can
also omit entries under load. Protect captured output: event XML, file paths and process command
lines may contain sensitive information.

### Host and diagnostic logging

The .NET Generic Host manages monitoring and presentation startup and shutdown. Its
dependency-injection container shares the event feed, correlator and monitoring runtime.
The host stops both listeners before completing the presentation feed. Dump analysis
remains a separate, short-lived tool.

The dashboard and raw output remain separate from Microsoft structured JSON diagnostic
logs. By default, logs are appended to
`%LOCALAPPDATA%\CrashMonitor\logs\monitor-<PID>.jsonl`. The path is printed on startup.
Standard .NET configuration applies, including `appsettings.json` in the working directory
and environment variables. For example:

```powershell
$env:Logging__LogLevel__Default = 'Debug'
$env:Monitoring__LossPollSeconds = '5'
$env:Monitoring__LogPath = 'C:\temp\crash-monitor.jsonl'
dotnet run --project src\CrashMonitor.PoC\CrashMonitor.PoC.csproj -- --raw
```

The poll interval defaults to two seconds and must be a positive integer. Restore or remove
those environment variables when they are no longer wanted. The log directory must be
writable; initialization fails explicitly if the log cannot be opened. The asynchronous
logger can drop diagnostic messages under load rather than block monitoring, and logs
are not automatically rotated or deleted. Protect and manage log files: process names,
IDs, report IDs, paths and error details can be sensitive. ETW command lines and raw event
XML are not intentionally written to the diagnostic log; raw output can contain both.

No SQLite, WPF, integrated dump analysis, or diagnostic rules are implemented in the monitor.

### Isolated dump-analysis experiment

The separate `DumpAnalysisPoC` invokes Microsoft's CDB/DbgEng; it is not connected to the
monitor. Install **Debugging Tools for Windows** from the Windows SDK, then provide absolute
paths to the appropriate architecture's `cdb.exe` and a trusted user-mode minidump:

```powershell
dotnet run --project tools\DumpAnalysisPoC\DumpAnalysisPoC.csproj -- "C:\Program Files (x86)\Windows Kits\10\Debuggers\x64\cdb.exe" "C:\path\to\crash.dmp"
```

The tool requests the exception record, exception thread/context, stack and loaded-module
symbol status. Its output is CDB text, not a structured diagnosis. A `Completed` status means
the commands ran and the expected minidump/exception markers were present; it does not
guarantee complete stack or symbol data. Other formats, missing exception context, and
unrecognized CDB output are reported as partial or unsupported. The simple English-output
checks are provisional and may differ between debugger versions.

It disables network symbol loading and debugger telemetry, uses an empty local symbol path,
disables debugger shell commands, limits execution to 30 seconds (plus up to two seconds for
termination/draining), and caps each output stream at 262,144 characters. Missing or
inaccessible files, missing debugger, invalid input, timeouts and truncated output are reported
as failures. The debugger and dump must be readable by the current user; elevation is not
inherently required. Dump content and output may be sensitive: keep them local and use only
trusted files. CDB is a separate process, not a security sandbox.

Microsoft references: [Debugging Tools for Windows](https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/debugger-download-tools),
[CDB options](https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/cdb-command-line-options),
and [DbgHelp functions](https://learn.microsoft.com/en-us/windows/win32/debug/dbghelp-functions).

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
