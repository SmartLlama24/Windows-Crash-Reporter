# Phase 0 validation record

Date: 2026-12-17

## Environment

- OS: Microsoft Windows NT 10.0.19045.0
- SDK: .NET SDK 10.0.405
- Host runtime: .NET 10.0.16
- Target framework: `net10.0-windows10.0.19041.0`

The host uses Windows 10 build 19045, while the .NET 10 SDK accepts the
`net10.0-windows10.0.19041.0` platform target. This baseline is the oldest SDK-supported
Windows 10 target in the current environment.

## Solution status

- Git repository initialized.
- `WindowsCrashMonitor.sln` created.
- Phase 0 proof-of-concept console project created.
- xUnit proof-of-concept test project created.
- Nullable, implicit usings, analyzers, formatting enforcement, and warnings-as-errors are enabled.
- `Microsoft.Diagnostics.Tracing.TraceEvent` provides the kernel ETW proof-of-concept integration.
- `System.Diagnostics.EventLog` provides the Application Event Log integration.

## Runtime validation

The user reported observing normalized Application Error 1000 and WER 1001 events for
CrashTestApp with PID 1072 and report ID `f5eee65d-9e01-4e7c-80e8-71a3b094082c`.
The matching local Application log XML was inspected: Event 1000 contains PID `430` in
hexadecimal and creation FILETIME `01dd8e1cb79d6306`, corresponding to
`2026-12-17T11:49:48.1756422Z`; its event timestamp was
`2026-12-17T11:49:48.3193124Z`. Event 1001 contains the same report ID and attached
paths, but no faulting PID in the supported layout.

The POC subscribes to ETW process start and stop events. Its start output includes the
event timestamp and `ImageFileName`; the latter is not guaranteed to be an absolute path.
The ETW event timestamp is an approximation, not the creation FILETIME. A prototype
matcher uses PID and a provisional two-second creation-time tolerance. Its handling of
PID reuse, delayed or missing events, and duplicates is covered by unit tests, not by
a live ETW correlation test.

On the later live test, the earlier `CrashMonitor-Phase0` session was no longer active;
its ownership was not established and it was not stopped or modified. The test process
was elevated. The previous POC accessed `session.Source` before enabling the kernel
provider: TraceEvent started the session on that access, then rejected kernel enablement.
The exception remained in the background task while the Event Log watcher kept running.

The corrected POC enables the process keyword before opening the source, monitors the
processing task for failure, and creates a uniquely named session with restart disabled.
On Windows 10 build 19045, live callbacks from the `Windows Kernel` provider
(`9e814aad-3204-11d2-9a82-006008a86939`) were observed for:

- Long-running CrashTestApp PID 25640: start and normal Ctrl+C stop with exit status 0.
- Normal CrashTestApp PID 28900: start and stop with exit status 0.
- Exception CrashTestApp PID 34272: start and stop, and candidate matches for both
  Application Error 1000 and WER 1001 with report ID
  `fd1cc110-a3a0-4585-bacb-909c39da9059`.

The captured classic-kernel events reported event ID 65535 and `Process/Start` opcode 1
or `Process/Stop` opcode 2. ETW PID and image fields were populated; the stop callback's
process name was empty, so the POC falls back to the ETW image filename. The session
reported zero lost events at startup and shutdown. These observations establish
feasibility on this machine, not a guarantee of loss-free or correct correlation
across machines; PID reuse and delayed/missing-event cases remain unit-tested only.

## Final Phase 0 review

**Recommendation: Phase 0 is not complete.** The monitoring proof of concept has
demonstrated the central flow on this Windows 10 machine, but the plan's known-dump
analysis proof or documented supported alternative is still missing. Generic Host and
dependency injection, and structured application logging, are also unchecked Phase 0
tasks. The implementation plan's ETW, Event Log, and correlation-field task checkboxes
remain unchecked despite the observed prototype evidence.

### Evidence and timestamp precision

- In the earlier controlled Windows run described above, both event providers reached
  `candidate-match` for PID 34272 and the same report ID. The user also reports a later
  run in which Event 1000 was initially unmatched, then matched when its ETW start
  arrived, and WER 1001 was associated by report ID. The latter ordering is user-reported;
  its complete raw log was not independently inspected in this review.
- For the earlier PID 34272 run, the hexadecimal FILETIME `01dd8e20fae8fe62` converts
  to `2026-12-17T12:20:19.0654050Z`; the observed ETW start timestamp was
  `2026-12-17T12:20:19.0654374Z`, 324 ticks (32.4 microseconds) later.
  FILETIME and .NET ticks have 100-nanosecond units; the displayed precision does not
  establish clock accuracy. The parser uses `DateTimeOffset.FromFileTime`, and ETW
  timestamps are converted to UTC; `DateTimeOffset` comparisons compare instants.
  The current two-second tolerance is provisional, not validated across workloads,
  versions, clock changes, or lost events.
- If an Event Log record lacks its timestamp, the prototype substitutes the current
  time. That is not original evidence and may affect matching; a future implementation
  should preserve the missing timestamp explicitly.

### Matching and dump limitations

- The in-memory matcher keeps separate 1000 and 1001 events and emits separate
  correlation observations. A shared report ID links them; it does **not** create or
  deduplicate a single incident. It suppresses repeated identical source records by
  event record ID/provider/event ID or identical raw XML, not cross-provider duplicates.
  No crash records or crash counts are produced.
- Unit tests cover PID reuse, late starts and WER events, missing PID/start/creation time
  or report ID, duplicate source records, and ambiguous candidates. Starts are retained
  in a bounded list; stop events are emitted but not used to close intervals. If a
  competing PID lifetime was missed or evicted, a single candidate is not proof of
  identity; a reused PID within the tolerance could be incorrectly selected. There is
  no replay, initial snapshot, durable state, or incident grouping. Correlation state is
  locked, but callbacks write returned observations after releasing that lock, so
  concurrent callbacks can print an older status after a newer one.
- WER attachment and report paths are extracted as strings only. The POC does not open,
  copy, scan, or delete them, so a missing or inaccessible dump cannot disrupt file
  access in this implementation. It also does not test existence, readability, size,
  or ownership, distinguish unavailable from inaccessible, or guarantee a temporary WER
  file remains available. No dump discovery or analysis has been verified.

### Lifecycle and test gaps

- A uniquely named ETW session is stopped on the normal Ctrl+C path, observed live.
  ETW processing failures are surfaced, but there is no restart or reconciliation.
  Event Log subscription failures are logged without recovery. Lost events are queried
  at startup and shutdown, not continuously; abrupt process termination may leave an
  orphan session, and interruption, shutdown errors, and event-loss handling have not
  been exercised as automated integration tests.
- Missing tests include exact two-second boundaries and timezone/precision conversion,
  rapid real PID reuse, eviction and loss, missing Event Log timestamps, source startup
  and interruption, abrupt termination/session cleanup, live cross-version behavior,
  incident grouping, dump availability/access failures, and known-dump analysis.
- This review ran `dotnet build WindowsCrashMonitor.sln --nologo` and
  `dotnet test WindowsCrashMonitor.sln --no-build --nologo`: build succeeded with
  zero warnings and zero errors; all 18 tests passed. No new live crash was run during
  this review.

## Open Phase 0 work

- Analyze a known dump with the selected tool/API, or document and justify a supported
  alternative in an architectural decision as required by the Phase 0 exit criteria.
- Complete or explicitly replan the Phase 0 Generic Host, dependency injection, and
  structured application logging tasks.
- Compare ETW start timestamps with Application Error creation FILETIMEs over multiple
  controlled runs, including rapid PID reuse and event loss.
- Validate event schemas and correlation on other supported Windows versions.
- Prototype a known crash dump with a selected debugger API/tool.
- Record any Windows 11 validation results separately.
