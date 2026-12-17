# Windows Crash Monitor — Implementation Plan

> **Purpose:** This document is the implementation guide for an AI coding agent working on the Windows Crash Monitor project. Read it before making changes. It defines the project's goals, architecture, constraints, implementation phases, engineering practices, and acceptance criteria.
>
> **Current scope:** Windows user-mode process monitoring, crash-event collection, crash evidence correlation, dump discovery and analysis, rule-based diagnostics, local persistence, and a WPF desktop interface.
>
> **Explicit exclusion:** Do not implement AI, LLM, cloud diagnosis, or external AI-service integration. The architecture should remain extensible, but AI is out of scope for now.

---

## 1. Project overview

### 1.1 Objective

Build a Windows desktop application that runs in the background, monitors accessible user-mode processes, detects application crashes, collects available diagnostic evidence, analyzes that evidence, and presents understandable diagnostic reports.

The application should work locally and should not require an internet connection for its core functionality.

### 1.2 Target platform

- Windows 10 and Windows 11, subject to validation against the supported Windows versions and APIs.
- C# and .NET 10 LTS.
- WPF desktop interface using MVVM.
- SQLite for local persistence.
- Windows Event Log and Event Tracing for Windows (ETW) for process and crash-event observation.
- Windows Error Reporting (WER) artifacts and dump files where available.
- Microsoft debugging tools/APIs for dump analysis, selected after a technical proof of concept.

### 1.3 Intended users

A Windows desktop user who wants to:
- See which applications have crashed.
- Review crash history.
- Inspect technical crash details.
- Understand likely crash categories and the evidence behind them.
- Find out when a diagnosis is incomplete because required evidence was unavailable.

### 1.4 Scope boundaries

**In scope**
- Background monitoring of accessible user-mode processes.
- Process start/stop observation.
- Collection of relevant Windows Application and WER events.
- Correlation of events with process instances.
- Discovery and metadata tracking of available crash dumps.
- Offline technical analysis of supported dumps.
- Rule-based diagnostic reports.
- Local database and crash-history UI.
- Graceful handling of permissions, missing events, missing dumps, and analysis failures.

**Out of scope for the initial project**
- Live debugging or injection into monitored processes.
- Guaranteed root-cause identification for every crash.
- Automatic modification of system-wide WER or LocalDumps settings without explicit user consent.
- AI, LLM, cloud diagnosis, or external diagnostic services.
- Uploading crash dumps or telemetry to external services.

### 1.5 Important terminology

Use these terms consistently:

- **Process exit:** A process has terminated. This alone does not prove a crash.
- **Confirmed crash:** A termination supported by reliable crash evidence, such as a matching Windows Application Error or equivalent crash report.
- **Unexplained termination:** A process stopped, but no reliable evidence establishes whether it crashed, was forcibly terminated, or exited for another reason.
- **Crash event:** A Windows event or report describing a possible application failure.
- **Process instance:** One specific lifetime of a process, identified at minimum by PID and process start time. A PID alone is not a unique identity because Windows can reuse PIDs.
- **Crash record:** The application's persisted representation of one crash incident.
- **Evidence:** Original event data, dump metadata, extracted exception information, module information, and stack traces.
- **Diagnostic hypothesis:** A possible explanation supported by evidence, not necessarily a proven root cause.

---

## 2. Functional requirements

Use the IDs below when creating issues, tests, commits, and implementation notes.

| ID | Requirement | Priority |
|---|---|---|
| FR-01 | Observe process starts and exits for accessible user-mode processes. | Must |
| FR-02 | Observe relevant Windows crash events. | Must |
| FR-03 | Distinguish normal exits, confirmed crashes, and unexplained terminations. | Must |
| FR-04 | Correlate crash events with the correct process instance. | Must |
| FR-05 | Persist crash records and supporting event evidence. | Must |
| FR-06 | Continue monitoring when the main window is hidden or closed to the tray. | Must |
| FR-07 | Recover monitoring after application restart. | Must |
| FR-08 | Discover available WER/local dump files without changing system settings automatically. | Must |
| FR-09 | Store dump metadata and safely reference dump files. | Must |
| FR-10 | Analyze supported dump files and extract useful technical details. | Should |
| FR-11 | Produce rule-based diagnostic reports with supporting evidence. | Should |
| FR-12 | Display dashboard, crash history, crash details, and diagnostic reports. | Should |
| FR-13 | Search and filter crash history. | Should |
| FR-14 | Allow users to delete crash records and, when selected, associated dump files. | Should |
| FR-15 | Export a diagnostic report to a local file. | Could |
| FR-16 | Provide configurable retention and monitoring settings. | Could |

Do not silently downgrade a Must requirement. If a Windows limitation prevents full implementation, document the limitation and implement the safest useful fallback.

---

## 3. Architecture

### 3.1 Architectural style

Use a **modular monolith**: one desktop application with separately organized projects and clear boundaries. Do not introduce microservices, a web backend, or distributed infrastructure.

The application has two operational concerns:

1. A background monitoring/runtime host that observes Windows and processes events.
2. A WPF presentation layer that displays state and allows user interaction.

The monitoring runtime must not depend on a visible window. Closing or hiding the dashboard must not stop monitoring unless the user explicitly exits the application.

### 3.2 High-level data flow

```text
Windows OS
  ├── Process lifecycle events (ETW or selected supported mechanism)
  ├── Windows Application Event Log
  ├── Windows Error Reporting information
  └── Available crash dump files
          |
          v
Monitoring
  ├── Process event source
  └── Windows event source
          |
          v
Crash collection and correlation
  ├── Normalize source events
  ├── Match events to process instances
  ├── Deduplicate incident reports
  └── Classify termination confidence
          |
          v
Evidence collection
  ├── Event details
  ├── WER metadata
  └── Dump discovery and metadata
          |
          v
Technical analysis
  ├── Exception analysis
  ├── Faulting module analysis
  ├── Stack trace extraction
  └── Symbol information, when available
          |
          v
Rule-based diagnostic engine
  ├── Evaluate evidence
  ├── Produce hypotheses
  ├── Attach supporting evidence
  └── Assign qualitative confidence
          |
          v
Persistence (SQLite)
          |
          v
WPF / MVVM presentation
  ├── Dashboard
  ├── Crash history
  ├── Crash details
  └── Diagnostic report
```

### 3.3 Proposed solution structure

Create the solution under `src/` and tests under `tests/`.

```text
WindowsCrashMonitor/
├── WindowsCrashMonitor.sln
├── README.md
├── implementation_plan.md
├── docs/
│   ├── architecture.md
│   ├── decisions/
│   └── testing.md
├── src/
│   ├── CrashMonitor.App/
│   │   ├── Views/
│   │   ├── ViewModels/
│   │   ├── Commands/
│   │   ├── Resources/
│   │   └── App.xaml
│   ├── CrashMonitor.Core/
│   │   ├── Models/
│   │   ├── Enums/
│   │   ├── Events/
│   │   ├── Interfaces/
│   │   └── Diagnostics/
│   ├── CrashMonitor.Monitoring/
│   │   ├── Processes/
│   │   ├── EventLog/
│   │   └── Hosting/
│   ├── CrashMonitor.Collection/
│   │   ├── Correlation/
│   │   ├── Wer/
│   │   ├── Dumps/
│   │   └── Services/
│   ├── CrashMonitor.Analysis/
│   │   ├── Dump/
│   │   ├── Exceptions/
│   │   ├── Modules/
│   │   └── StackTraces/
│   ├── CrashMonitor.Diagnostics/
│   │   ├── Rules/
│   │   ├── Evaluation/
│   │   └── Reports/
│   └── CrashMonitor.Infrastructure/
│       ├── Persistence/
│       ├── Repositories/
│       ├── FileSystem/
│       ├── Logging/
│       └── Configuration/
└── tests/
    ├── CrashMonitor.Core.Tests/
    ├── CrashMonitor.Monitoring.Tests/
    ├── CrashMonitor.Collection.Tests/
    ├── CrashMonitor.Analysis.Tests/
    ├── CrashMonitor.Diagnostics.Tests/
    └── CrashMonitor.IntegrationTests/
```

The exact folder layout may evolve, but preserve the project boundaries and responsibilities.

### 3.4 Project responsibilities

#### `CrashMonitor.Core`

Contains domain models, enums, event contracts, and interfaces. It must not depend on WPF, Windows-specific APIs, Entity Framework Core, or concrete infrastructure implementations.

Examples:
- `ProcessInstance`
- `ProcessLifecycleEvent`
- `CrashRecord`
- `CrashEventEvidence`
- `DumpFileRecord`
- `AnalysisResult`
- `DiagnosticReport`
- `DiagnosticFinding`
- `ICrashAnalyzer`
- `IDiagnosticRule`
- `ICrashRepository`

#### `CrashMonitor.Monitoring`

Responsible for observing Windows process activity and relevant Windows events.

Responsibilities:
- Process start/stop event source.
- Windows Event Log subscription.
- Event normalization.
- Reconnection/recovery after source errors.
- Cancellation and orderly shutdown.
- Publishing normalized events to the application pipeline.

Investigate ETW as the preferred process lifecycle mechanism. Validate provider availability, required permissions, event loss behavior, and Windows-version compatibility before committing to a specific implementation. A polling-based process enumerator may be used as a fallback or for reconciliation, but should not be the only mechanism without documenting its limitations.

#### `CrashMonitor.Collection`

Responsible for turning raw observations into crash incidents and collecting supporting evidence.

Responsibilities:
- Correlate process lifecycle events and crash events.
- Handle event arrival order differences and delayed events.
- Deduplicate reports from multiple Windows providers.
- Classify confirmed crashes versus unexplained terminations.
- Discover relevant WER reports and dump files.
- Record dump metadata and file accessibility.
- Preserve original source event data where practical.

#### `CrashMonitor.Analysis`

Responsible for extracting technical information from crash evidence.

Responsibilities:
- Invoke the selected dump-analysis mechanism safely.
- Parse structured analysis output.
- Extract exception code and description.
- Extract faulting thread and stack trace when available.
- Extract loaded/faulting module details.
- Record symbol availability and analysis limitations.
- Return structured results rather than UI-ready strings.

Prefer a well-defined adapter around WinDbg/DbgEng or another selected Microsoft debugging interface. Do not parse arbitrary localized console output if a structured output format is available. The tool integration must have timeouts, cancellation, bounded output, and safe argument handling.

#### `CrashMonitor.Diagnostics`

Responsible for interpreting `AnalysisResult` and other evidence using deterministic rules.

Responsibilities:
- Evaluate known exception categories.
- Identify repeated failures involving the same application/module.
- Interpret available stack and module evidence cautiously.
- Produce findings with severity, qualitative confidence, explanation, and evidence references.
- Report insufficient evidence explicitly.
- Keep rules independently testable and versioned.

A diagnostic finding is a hypothesis, not proof of root cause. Do not claim that a faulting module is necessarily defective merely because Windows names it as the faulting module.

#### `CrashMonitor.Infrastructure`

Contains concrete implementation details:
- SQLite and EF Core persistence.
- Repository implementations.
- Database migrations.
- Local file-system access.
- Configuration and options.
- Application logging.
- Data retention and deletion services.

#### `CrashMonitor.App`

WPF application and composition root:
- Application startup and shutdown.
- Dependency injection registration.
- Generic Host lifecycle.
- Tray icon and window lifecycle.
- MVVM views and view models.
- Navigation and user settings.
- Presentation of monitoring state and diagnostic results.

The UI must call application services/interfaces rather than directly reading Event Log, ETW, dump files, or the database.

---

## 4. Dependency rules

Keep dependencies pointing inward toward `CrashMonitor.Core`.

Expected references:

| Project | May reference |
|---|---|
| Core | No other project in this solution |
| Monitoring | Core |
| Collection | Core; Monitoring abstractions only if needed |
| Analysis | Core |
| Diagnostics | Core |
| Infrastructure | Core; EF Core and platform libraries |
| App | All implementation projects for composition and presentation |

Avoid circular references.

If two modules need to communicate, define a contract in Core or use an application-level orchestration service. Do not add a reference in the opposite direction merely to access one class.

Use dependency injection in the App composition root. Do not use a global service locator.

---

## 5. Core domain model

The following is a starting domain model, not a requirement to implement every property immediately. Refine it as implementation reveals concrete needs.

### 5.1 Process instance

A process instance represents one lifetime of a process.

Suggested fields:
- `ProcessId` (PID).
- `StartedAt` (`DateTimeOffset`).
- `ExecutablePath`, if accessible.
- `ProcessName`.
- Optional executable metadata such as file version and publisher.

Use `(ProcessId, StartedAt)` as the basic process-instance identity. Do not use PID alone for correlation.

### 5.2 Crash record

Suggested fields:
- Stable application-generated ID (`Guid`).
- Application identity and executable path.
- Process ID.
- Process start time.
- Crash/detection timestamp.
- Classification: `ConfirmedCrash`, `UnexplainedTermination`, or another explicitly documented state.
- Collection status.
- Analysis status.
- Optional primary exception code and faulting module summary.

Keep collection status, analysis status, and termination classification separate. A confirmed crash may have failed dump collection or failed analysis.

### 5.3 Crash event evidence

Suggested fields:
- Evidence ID.
- Associated crash ID.
- Provider/source name.
- Event ID.
- Event timestamp.
- Process ID, if present.
- Event record ID, if available.
- Raw or normalized event payload.
- Parsing status and parsing errors.

Preserve source identity so duplicate detection and auditability are possible.

### 5.4 Dump file record

Suggested fields:
- Dump record ID.
- Associated crash ID.
- File path.
- File size.
- Creation and last-write timestamps.
- Dump type, if known.
- Accessibility status.
- Hash, if useful and affordable.
- Whether the file is managed/copied by the application or merely referenced.

Do not copy large dump files into the database. Store files on disk and persist metadata and paths.

### 5.5 Analysis result

Suggested fields:
- Analysis result ID.
- Crash ID.
- Analyzer name and version.
- Analysis timestamp.
- Success/partial/failure status.
- Exception code and description.
- Faulting thread.
- Faulting module.
- Stack trace.
- Loaded module summaries, where supported.
- Symbol status.
- Structured warnings and errors.

### 5.6 Diagnostic report and finding

A report should include:
- Report ID and associated analysis result.
- Rule-set version.
- Creation timestamp.
- Overall summary.
- Findings.

Each finding should include:
- Category.
- Title.
- Explanation.
- Qualitative confidence (`Low`, `Medium`, `High`).
- Supporting evidence references.
- Contradictory or missing evidence, where relevant.
- Suggested next diagnostic step, if appropriate.

---

## 6. Persistence design

Use SQLite with Entity Framework Core migrations.

Initial tables:
1. `Applications`
2. `Crashes`
3. `CrashEvents`
4. `DumpFiles`
5. `AnalysisResults`
6. `DiagnosticReports`
7. `DiagnosticFindings` (recommended as a separate child table)

Suggested relationships:
- One application has many crashes.
- One crash has many crash events.
- One crash has zero or more dump records over time (prefer this flexibility even if the first version expects one).
- One crash has zero or more analysis attempts.
- One analysis result has zero or one diagnostic report, or multiple report versions if reports are regenerated.
- One diagnostic report has many findings.

Important persistence rules:
- Use UTC/`DateTimeOffset` for timestamps.
- Store raw event payloads in a format that can be inspected later.
- Index crash timestamp, application identity, process ID, and related foreign keys.
- Use migrations; do not rely on `EnsureCreated` for normal application startup.
- Handle database locks and interrupted writes gracefully.
- Do not persist secrets or unrelated process memory.
- Keep dump files outside SQLite.
- Make deletion behavior explicit: deleting a database record must not accidentally delete a dump unless the user chose that behavior.

---

## 7. Monitoring and crash-correlation design

This is the most important technical risk and should be proven early.

### 7.1 Process lifecycle observation

Prototype ETW process start/stop events first. Evaluate:
- Whether events are available on supported Windows versions.
- Whether elevated privileges are required for the chosen session/provider.
- Event loss and session interruption behavior.
- Whether process start time and executable path can be obtained reliably.
- How to recover after the monitor starts late or restarts.

A periodic process snapshot can reconcile currently running processes after startup or an ETW interruption. Do not infer a crash solely because a process is absent from a later snapshot.

### 7.2 Windows crash events

Start by investigating relevant providers and event IDs, including:
- Application Error, commonly Event ID 1000.
- Windows Error Reporting, commonly Event ID 1001.
- .NET Runtime, commonly Event ID 1026.

Treat these as examples, not an exhaustive or universal list. Validate the actual event schema and available fields on the target Windows versions. Events may be absent, delayed, localized, or different for different failure types.

### 7.3 Correlation

Correlate event evidence with a process instance using as many of these as are available:
- PID.
- Process start time.
- Executable path.
- Event timestamp.
- Application name.
- Faulting application metadata.

Use a configurable time window and document its behavior. Do not rely on PID alone. Account for PID reuse, delayed event delivery, multiple events for one incident, and events that arrive before or after the process-stop notification.

The correlator should:
- Be deterministic and unit-testable.
- Keep unmatched events for a bounded period so late evidence can arrive.
- Deduplicate events from multiple providers.
- Avoid creating multiple crash records for one incident.
- Preserve unmatched evidence for later review where appropriate.
- Record why a match was accepted or rejected.

### 7.4 Classification policy

Use conservative classification:
- `ConfirmedCrash`: sufficient crash-specific evidence is correlated to the process instance.
- `UnexplainedTermination`: process exit is observed but no reliable crash evidence is correlated.
- `NormalExit`: a normal exit is established by available evidence or exit status.

If the system cannot reliably distinguish a forced termination from a crash, classify it as unexplained rather than asserting a cause.

---

## 8. Dump discovery and analysis

### 8.1 Discovery

Investigate WER report locations and configured LocalDumps locations. Locations and permissions can vary by Windows configuration.

Requirements:
- Do not assume every crash produces a dump.
- Do not assume a dump is immediately available when the crash event arrives.
- Support delayed discovery with bounded retries.
- Validate file existence, size, readability, and likely association with the crash.
- Do not recursively scan the entire disk.
- Do not change WER registry settings automatically.
- Record when a dump is unavailable or inaccessible.

### 8.2 Analysis integration

Before implementing the full analyzer, build a small proof of concept that:
1. Takes a known test dump.
2. Invokes the selected Microsoft debugging tool/API.
3. Extracts structured exception and stack information.
4. Handles missing symbols.
5. Handles invalid or unsupported dumps.
6. Enforces timeout and output limits.

Choose the integration based on repeatability, licensing/distribution considerations, structured output, supported Windows versions, and ease of testing.

The application must never execute commands using untrusted shell-concatenated strings. Use safe process argument APIs, explicit executable paths, controlled working directories, timeouts, and cancellation.

### 8.3 Analysis status

Represent outcomes explicitly, for example:
- `NotStarted`
- `Pending`
- `Succeeded`
- `PartiallySucceeded`
- `Failed`
- `UnsupportedDump`

A missing dump is not an analysis failure if no dump was available; represent evidence availability separately from analysis execution.

---

## 9. Rule-based diagnostic engine

The first diagnostic engine must be deterministic and fully offline.

### 9.1 Initial rule categories

Implement only rules that can be supported by reliable evidence:
- Access violation (`0xC0000005`).
- Illegal instruction (`0xC000001D`).
- Integer divide by zero (`0xC0000094`).
- Recognized managed exception information from .NET crash events/dumps.
- Repeated crashes involving the same application and module.
- Insufficient evidence / unknown classification.

Validate exception codes and descriptions against authoritative Windows documentation during implementation. Do not infer a specific programming defect from an exception code alone.

### 9.2 Rule contract

Each rule should:
- Have a stable identifier and version.
- Declare which evidence it requires.
- Return zero or more findings.
- Include evidence references for every finding.
- Explain uncertainty and missing information.
- Be independently unit-testable.

### 9.3 Confidence

Use qualitative confidence:
- `High`: direct, specific evidence strongly supports the finding.
- `Medium`: multiple relevant clues support the finding, but alternatives remain.
- `Low`: limited or indirect evidence.

Do not present confidence as a calibrated probability unless a validated statistical method is later introduced.

### 9.4 Report wording

Use cautious language:
- “The evidence indicates…”
- “A possible explanation is…”
- “The faulting module reported by Windows was…”
- “The available dump shows…”
- “There is insufficient evidence to determine the root cause.”

Avoid unsupported claims such as “this DLL caused the crash” based only on the faulting-module field.

---

## 10. WPF user interface

Use WPF with MVVM. The UI should be simple, readable, and suitable for a diagnostic utility.

### 10.1 Main navigation

Initial screens:
1. Dashboard.
2. Crash History.
3. Applications.
4. Crash Details / Diagnostic Report.
5. Settings.

### 10.2 Dashboard

Show:
- Monitoring status.
- Number of confirmed crashes.
- Number of unexplained terminations.
- Recent crash activity.
- Most frequently affected applications.
- Latest diagnostic results.

Do not display misleading metrics when there is insufficient data.

### 10.3 Crash history

Provide:
- Sortable list.
- Search by application name/path.
- Date filtering.
- Classification filter.
- Analysis-status filter.
- Clear visual distinction between confirmed crashes and unexplained terminations.

### 10.4 Crash details

Show:
- Application identity.
- Process instance details.
- Detection classification and rationale.
- Windows event evidence.
- Dump availability and metadata.
- Analysis status.
- Exception details.
- Faulting module.
- Stack trace.
- Diagnostic findings and supporting evidence.
- Warnings and missing information.

### 10.5 Settings

Initial settings:
- Start with Windows (opt-in).
- Start minimized to tray.
- Monitoring enabled/disabled.
- Data retention period.
- Dump retention behavior.
- Maximum disk space used for managed dump files.
- Logging level.
- Explicit user action for any optional system-level WER configuration.

### 10.6 Tray and lifecycle behavior

- Closing the main window should hide it to the tray by default.
- Provide an explicit Exit command that stops the host cleanly.
- Provide a way to pause/resume monitoring.
- Display monitoring state.
- Ensure background services stop and dispose resources on exit.

---

## 11. Security, privacy, and reliability

These requirements apply throughout development.

### 11.1 Least privilege

- Basic monitoring should work without administrator privileges where possible.
- Do not request elevation unnecessarily.
- Handle inaccessible processes, protected processes, and restricted event channels gracefully.
- Clearly communicate permission-related limitations.

### 11.2 Dump-file privacy

Crash dumps may contain passwords, tokens, private messages, and other sensitive process memory.

Therefore:
- Keep dump files local by default.
- Do not upload dumps.
- Do not include dump contents in application logs.
- Avoid copying dumps unless needed.
- Restrict access to application-managed dump storage using appropriate Windows file permissions.
- Make retention and deletion behavior clear.
- Warn users before exporting or sharing diagnostic artifacts.

### 11.3 Reliability

- Use cancellation tokens for long-running operations.
- Bound queues and retry loops.
- Avoid unbounded memory growth.
- Handle ETW session loss and Event Log subscription errors.
- Use structured logging.
- Prevent one malformed event or dump from terminating the monitoring host.
- Keep monitoring operational when analysis fails.
- Avoid blocking the UI thread.
- Make background work observable through health/status information.

### 11.4 Logging

Log:
- Application startup/shutdown.
- Monitoring source startup/recovery.
- Event collection errors.
- Correlation decisions at an appropriate diagnostic level.
- Dump discovery and analysis status.
- Database failures.
- Unexpected exceptions.

Do not log sensitive dump contents, credentials, or unnecessary personal data.

---

## 12. Testing strategy

Testing is a first-class requirement, not a final cleanup task.

### 12.1 Unit tests

Test:
- Process-instance identity.
- Event normalization.
- Correlation with matching and non-matching PIDs/timestamps.
- PID reuse.
- Delayed and out-of-order events.
- Duplicate event handling.
- Crash classification.
- Exception-code interpretation.
- Diagnostic rule evaluation.
- Confidence assignment.
- Repository behavior.

### 12.2 Integration tests

Test:
- SQLite persistence and migrations.
- Event parsing against captured representative event payloads.
- ETW listener lifecycle where practical.
- Dump analyzer invocation using known test dumps.
- Missing symbols and invalid dumps.
- Application startup and shutdown.

Tests should not depend on a developer's personal crash history or require destructive changes to Windows configuration.

### 12.3 Dedicated crash test application

Create a separate test executable, not part of the production application. It should provide controlled scenarios such as:
- Normal exit.
- Unhandled managed exception.
- Access violation.
- Integer division by zero, where a genuine native exception can be produced.
- Illegal instruction, only where safely and reliably supported.
- Forced process termination by a separate controller.
- Crash with dump available.
- Crash without dump available.

Do not assume that a high-level language expression always produces the expected native exception; verify each scenario experimentally.

Label each test scenario with its known expected outcome so detection and diagnosis can be evaluated objectively.

### 12.4 Evaluation metrics

Measure:
- Crash detection rate.
- False positive rate.
- Classification accuracy.
- Detection latency.
- Event-correlation accuracy.
- Dump discovery success rate.
- Analysis success/partial-success rate.
- Diagnostic category accuracy.
- Processing time.
- Background CPU and memory overhead.

Define the test dataset and expected classifications before running the final evaluation. Report limitations and failures rather than excluding inconvenient cases.

---

## 13. Implementation phases and tasks

Work through these phases in order. Do not start later phases until the earlier phase's acceptance criteria are met, unless a small investigation is needed to resolve an architectural risk.

### Phase 0 — Technical validation and repository setup

Tasks:
- [x] Confirm .NET SDK and Windows target framework.
- [x] Create Git repository and solution.
- [x] Create the project structure.
- [x] Add nullable reference types and implicit usings consistently.
- [x] Configure analyzers and formatting.
- [ ] Set up dependency injection and Generic Host.
- [ ] Add structured application logging.
- [x] Add xUnit test projects.
- [x] Record architectural decisions in `docs/decisions/`.
- [ ] Prototype ETW process start/stop observation.
- [ ] Prototype Windows Event Log subscription and inspect actual event payloads.
- [ ] Validate process/event correlation fields on the target Windows version.
- [ ] Prototype dump analysis using a known test dump.
- [x] Document permission and Windows-version limitations.

**Exit criteria**
- Solution builds.
- Tests run.
- A prototype can observe process activity.
- A prototype can read relevant crash events.
- A known dump can be analyzed, or a documented technical decision explains the selected supported alternative.
- Major technical risks have been recorded.

### Phase 1 — Core domain and application host

Tasks:
- [ ] Implement core enums and domain models.
- [ ] Define process lifecycle and normalized Windows event contracts.
- [ ] Define repository and service interfaces.
- [ ] Implement application host and dependency injection.
- [ ] Implement clean startup, cancellation, and shutdown.
- [ ] Add basic status reporting for background services.

**Exit criteria**
- Core models are independent of WPF and infrastructure.
- Host starts and stops cleanly.
- Unit tests cover core identity and state transitions.

### Phase 2 — Process monitoring

Tasks:
- [ ] Implement ETW process start/stop source.
- [ ] Normalize process events.
- [ ] Track process instances using PID plus start time.
- [ ] Implement startup process snapshot/reconciliation if required.
- [ ] Handle ETW session interruption and recovery.
- [ ] Add bounded event buffering/backpressure.
- [ ] Add tests for process start/stop and PID reuse.

**Exit criteria**
- The application observes test process starts and exits.
- It handles source interruption without crashing.
- It does not treat an observed exit alone as a confirmed crash.

### Phase 3 — Windows crash-event collection and correlation

Tasks:
- [ ] Implement Windows Event Log subscription.
- [ ] Identify and parse supported crash event providers and schemas.
- [ ] Preserve event source identifiers and timestamps.
- [ ] Implement event-to-process correlation.
- [ ] Implement delayed-event handling.
- [ ] Implement deduplication.
- [ ] Implement confirmed-crash/unexplained-termination classification.
- [ ] Add diagnostic logging for correlation decisions.
- [ ] Build representative captured-event test fixtures.

**Exit criteria**
- Controlled crashes produce correlated crash records where Windows supplies matching evidence.
- Normal exits are not classified as confirmed crashes.
- Duplicate provider events do not create duplicate incidents.
- Unmatched events and terminations remain visible as incomplete/unexplained evidence.

### Phase 4 — Persistence and crash collection

Tasks:
- [ ] Configure EF Core SQLite.
- [ ] Implement initial database migration.
- [ ] Implement application and crash repositories.
- [ ] Persist source crash events.
- [ ] Persist process identity and classification.
- [ ] Implement WER report discovery.
- [ ] Implement dump discovery with bounded retries.
- [ ] Persist dump metadata and accessibility status.
- [ ] Implement retention and safe deletion services.
- [ ] Test restart/recovery behavior.

**Exit criteria**
- Crash history survives application restart.
- Multiple evidence events can be attached to one crash.
- Missing or inaccessible dumps do not lose crash records.
- Deletion behavior is explicit and tested.

### Phase 5 — Dump analysis

Tasks:
- [ ] Finalize the debugging-tool/API integration based on Phase 0 findings.
- [ ] Implement an analyzer adapter.
- [ ] Invoke analysis safely with timeout and cancellation.
- [ ] Parse exception information.
- [ ] Extract faulting thread and stack trace when supported.
- [ ] Extract module information.
- [ ] Record symbol availability.
- [ ] Persist analysis attempts and outcomes.
- [ ] Handle invalid, unsupported, incomplete, and inaccessible dumps.
- [ ] Add integration tests using known dumps.

**Exit criteria**
- Supported test dumps produce structured analysis results.
- Failed or partial analysis is represented explicitly.
- Analysis failures never stop monitoring.

### Phase 6 — Rule-based diagnostics

Tasks:
- [ ] Define diagnostic rule contract.
- [ ] Implement rule registry/evaluation pipeline.
- [ ] Implement initial exception-category rules.
- [ ] Implement repeated application/module pattern rule.
- [ ] Implement insufficient-evidence finding.
- [ ] Attach evidence references to each finding.
- [ ] Implement qualitative confidence.
- [ ] Version the rule set.
- [ ] Persist diagnostic reports and findings.
- [ ] Add unit tests for every rule and important combinations.

**Exit criteria**
- Identical evidence and rule version produce deterministic results.
- Every finding has supporting evidence or explicitly states that evidence is insufficient.
- Reports do not claim proven root cause without proof.

### Phase 7 — WPF interface

Tasks:
- [ ] Implement WPF shell and MVVM infrastructure.
- [ ] Implement dashboard.
- [ ] Implement crash history and filtering.
- [ ] Implement crash detail view.
- [ ] Implement diagnostic report view.
- [ ] Implement monitoring controls and status.
- [ ] Implement tray behavior.
- [ ] Implement settings.
- [ ] Ensure long-running operations do not block the UI.
- [ ] Add empty, loading, partial-data, and error states.

**Exit criteria**
- User can inspect crash history and detailed evidence.
- Monitoring continues while the window is hidden.
- Explicit application exit stops background services cleanly.

### Phase 8 — End-to-end testing and evaluation

Tasks:
- [ ] Complete dedicated crash test application.
- [ ] Define controlled test scenarios and expected outcomes.
- [ ] Run repeated detection tests.
- [ ] Measure false positives and missed detections.
- [ ] Evaluate event correlation.
- [ ] Evaluate dump discovery and analysis.
- [ ] Evaluate diagnostic classification.
- [ ] Measure CPU, memory, and processing overhead.
- [ ] Document environmental limitations and results.
- [ ] Update user and developer documentation.

**Exit criteria**
- Results are reproducible.
- Metrics are calculated from recorded test outcomes.
- Limitations and unsuccessful scenarios are documented.
- The application can be built and run from documented instructions.

---

## 14. Development workflow for the AI coding agent

Follow these rules on every task.

### 14.1 Before making changes

1. Read this implementation plan.
2. Inspect the existing repository and current Git status.
3. Read relevant project files and tests before editing.
4. Identify the phase and requirement IDs affected.
5. Check whether an architectural decision already exists.
6. Explain the intended change briefly before a substantial implementation.

Do not assume the repository is empty. Preserve existing work and conventions.

### 14.2 During implementation

- Work in small, reviewable increments.
- Prefer clear, maintainable code over premature abstraction.
- Keep classes focused on one responsibility.
- Use dependency injection.
- Use async APIs for I/O and long-running operations.
- Pass `CancellationToken` through background operations.
- Use `DateTimeOffset` and UTC for persisted timestamps.
- Use structured logging.
- Validate external data and Windows event payloads.
- Avoid swallowing exceptions; handle expected failures explicitly and log useful context.
- Do not block the UI thread.
- Keep Windows-specific implementation details out of Core.
- Add tests alongside new behavior.
- Update documentation when architecture or behavior changes.

### 14.3 Before declaring a task complete

1. Build the affected project(s).
2. Run relevant unit tests.
3. Run integration tests when appropriate.
4. Review the diff for unrelated changes.
5. Check nullable warnings and analyzer output.
6. Update this plan's checkboxes only when the corresponding work is genuinely complete.
7. Summarize changed files, behavior, test results, and remaining limitations.

Never claim a test passed unless it was actually executed and its result inspected.

### 14.4 Git rules

- Do not commit or push unless the user explicitly asks.
- Do not reset, rebase, or discard user changes without permission.
- Do not modify unrelated files.
- Recommend a commit point when a coherent, tested milestone is complete.
- Provide a suggested commit message and explain what it captures.

### 14.5 Avoid premature implementation

Do not:
- Build the entire application in one change.
- Implement AI or cloud services.
- Start with a complex UI before proving monitoring works.
- Write a custom memory-dump parser before evaluating Microsoft debugging tools.
- Assume every process termination is a crash.
- Assume every crash has a dump.
- Assume event IDs and event schemas are identical on every Windows version.
- Request administrator privileges for the entire application without demonstrating the need.
- Automatically change registry settings or Windows crash-reporting configuration.
- Add packages without explaining why they are needed.

---

## 15. Initial recommended task

The first implementation task should be a **monitoring proof of concept**, not the complete application.

Create a small .NET console prototype that:

1. Starts an ETW-based process lifecycle listener.
2. Observes process start and stop events.
3. Subscribes to relevant Windows Application crash events.
4. Logs normalized events with timestamps and process IDs.
5. Runs alongside a separate test program.
6. Demonstrates the difference between normal exit, controlled crash, and forced termination.
7. Documents which event fields are available and how reliably they can be correlated.

Do not implement SQLite, WPF, dump analysis, or diagnostic rules in this first prototype.

The proof of concept should answer the central feasibility question: **Can the application reliably observe process lifetimes and correlate Windows crash evidence with the correct process instance on the target Windows environment?**

Only after that is demonstrated should the full solution structure be expanded.

---

## 16. Definition of project completion

The initial project is considered complete when:

- It runs as a local Windows background desktop application.
- It observes accessible user-mode process activity.
- It identifies confirmed crashes when reliable Windows evidence is available.
- It distinguishes confirmed crashes from normal and unexplained terminations.
- It correlates evidence with process instances without relying on PID alone.
- It persists crash history locally.
- It discovers available dump files without requiring every crash to have one.
- It analyzes supported dumps and reports partial or failed analysis honestly.
- It produces deterministic, evidence-backed rule-based diagnostic reports.
- It provides a WPF interface for reviewing crashes and reports.
- It handles permission limitations and missing evidence gracefully.
- Its monitoring and diagnostic behavior is covered by automated tests.
- Its performance and diagnostic capabilities have been evaluated using controlled crash scenarios.

**Guiding principle:** The system must be useful and technically honest even when evidence is incomplete. Detecting a crash, extracting technical details, and identifying the true root cause are different levels of capability; the application must clearly distinguish them.
