# CrashTestApp

`CrashTestApp` is a standalone .NET console utility for manually exercising the Windows Crash Monitor

## Build

From the repository root:

```powershell
dotnet build tools\CrashTestApp\CrashTestApp.csproj
```

## Run scenarios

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

## Forced termination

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

## Expected monitor evidence

While running `CrashMonitor.PoC` in an elevated terminal, the monitor should ideally:

- report process start and stop observations for all scenarios, including PID and timestamps;
- observe a Windows Application Error and/or Windows Error Reporting event for the unhandled
  exception and access-violation scenarios, where Windows emits one and permissions allow reading
  it;
- not treat a normal exit or a forced termination as a confirmed crash based on process exit alone;
- preserve provider, event ID, event timestamp, and process identity fields from any crash event.

Event availability and payload fields vary by Windows version, policy, and runtime behavior. The
POC's event correlation is not implied by this test app and must be validated separately.
