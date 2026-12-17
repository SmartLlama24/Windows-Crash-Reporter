# Windows Crash Monitor

Windows Crash Monitor is a local Windows prototype that monitors processes and collects
evidence of application failures. It aims to help users see when applications fail and
gather information for investigating those failures.

## What works today

- Observes process starts and stops using Event Tracing for Windows (ETW).
- Collects Windows Application Error and Windows Error Reporting events.
- Extracts crash information and experimentally matches events to observed processes.
- Shows activity in an interactive terminal dashboard or as raw JSON.
- Uses .NET Generic Host, dependency injection, and structured JSON diagnostic logs.

Two standalone tools are also included:

- **CrashTestApp** exercises normal exits, unhandled exceptions, access violations, and
  long-running processes.
- **DumpAnalysisPoC** uses Microsoft's CDB/DbgEng debugger to inspect Windows minidumps.
  It is an experiment and is not connected to the monitor.

## Technology

- C# and .NET 10
- ETW and Windows Event Log
- .NET Generic Host and Spectre.Console
- Microsoft CDB/DbgEng for the separate dump-analysis experiment

## Run the monitor

You need Windows and the .NET 10 SDK. From the repository root, open an elevated
PowerShell terminal and run:

```powershell
dotnet run --project src\CrashMonitor.PoC\CrashMonitor.PoC.csproj
```

In the dashboard, use Up/Down to select an event, Enter to view details, and Escape
to return. Press Ctrl+C to stop the monitor.

For raw JSON output instead:

```powershell
dotnet run --project src\CrashMonitor.PoC\CrashMonitor.PoC.csproj -- --raw
```

Diagnostic logs are written separately under `%LOCALAPPDATA%\CrashMonitor\logs`.
Logs and event details can contain sensitive information.

## Try the test tools

Run CrashTestApp in another terminal:

```powershell
dotnet run --project tools\CrashTestApp\CrashTestApp.csproj -- normal
dotnet run --project tools\CrashTestApp\CrashTestApp.csproj -- exception
dotnet run --project tools\CrashTestApp\CrashTestApp.csproj -- access-violation
dotnet run --project tools\CrashTestApp\CrashTestApp.csproj -- long-running
```

The exception and access-violation scenarios deliberately crash the test process.
Access-violation behavior can vary by runtime. Stop the long-running scenario with
Ctrl+C or terminate its printed PID from another terminal.

To try the separate dump experiment, install Microsoft's Debugging Tools for Windows
and provide absolute paths to CDB and a trusted minidump:

```powershell
dotnet run --project tools\DumpAnalysisPoC\DumpAnalysisPoC.csproj -- "C:\path\to\cdb.exe" "C:\path\to\crash.dmp"
```

## Status and limitations

This is an early proof of concept. Event correlation is experimental: a match is a
candidate, not confirmation of a crash or its cause. The monitor does not automatically
diagnose root causes. Dump analysis remains a separate experiment.

SQLite persistence, a WPF interface, integrated dump analysis, and diagnostic rules
are not implemented yet.
