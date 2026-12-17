using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace DumpAnalysisPoC;

public enum AnalysisStatus { Completed, PartialOrUnsupported, InvalidInput, Unavailable, Failed, TimedOut, OutputLimit }

public sealed record AnalysisResult(AnalysisStatus Status, string Message, string Output = "", string ErrorOutput = "");

public static class DumpAnalyzer
{
    private const string CompletionMarker = "WCM_POC_ANALYSIS_FINISHED";
    private const string Commands = ".echo === EXCEPTION ===; .exr -1; .echo === EXCEPTION CONTEXT AND THREAD ===; .ecxr; ~.; .echo === STACK ===; k 20; .echo === MODULES AND SYMBOLS ===; lm; .echo " + CompletionMarker + "; q";

    public static async Task<AnalysisResult> AnalyzeAsync(string debuggerPath, string dumpPath)
    {
        if (!Path.IsPathFullyQualified(debuggerPath) || !Path.IsPathFullyQualified(dumpPath))
        {
            return new(AnalysisStatus.InvalidInput, "Both debugger and dump paths must be absolute.");
        }

        try
        {
            using (File.Open(dumpPath, FileMode.Open, FileAccess.Read, FileShare.Read)) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(AnalysisStatus.Unavailable, $"Cannot read dump: {ex.Message}");
        }

        DirectoryInfo? workDirectory = null;
        try
        {
            workDirectory = Directory.CreateTempSubdirectory("CrashMonitorDump-");
            var start = new ProcessStartInfo
            {
                FileName = debuggerPath,
                WorkingDirectory = workDirectory.FullName,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            foreach (var argument in new[] { "-nosqm", "-noshell", "-netsyms:no", "-sins", "-y", workDirectory.FullName, "-z", dumpPath, "-c", Commands })
            {
                start.ArgumentList.Add(argument);
            }

            start.Environment["_NT_SYMBOL_PATH"] = workDirectory.FullName;
            start.Environment.Remove("_NT_ALT_SYMBOL_PATH");
            var execution = await BoundedProcess.RunAsync(start, TimeSpan.FromSeconds(30), 262_144).ConfigureAwait(false);
            if (execution.TimedOut)
            {
                return new(AnalysisStatus.TimedOut, "Debugger exceeded the 30-second limit.", execution.Output, execution.ErrorOutput);
            }

            if (execution.Truncated)
            {
                return new(AnalysisStatus.OutputLimit, "Debugger output exceeded the limit; output is truncated.", execution.Output, execution.ErrorOutput);
            }

            if (execution.ExitCode != 0 || !execution.Output.Split('\n').Any(line => line.Trim() == CompletionMarker))
            {
                return new(AnalysisStatus.Failed, $"Debugger did not complete analysis (exit code {execution.ExitCode}); the dump may be invalid, unsupported, or inaccessible.", execution.Output, execution.ErrorOutput);
            }

            if (!HasDumpEvidence(execution.Output))
            {
                return new(AnalysisStatus.PartialOrUnsupported, "The debugger did not establish a supported user minidump with exception context. Inspect the output; do not treat it as a successful analysis.", execution.Output, execution.ErrorOutput);
            }

            return new(AnalysisStatus.Completed, "Debugger commands completed. Inspect output for missing exception data, unavailable symbols, and other limitations.", execution.Output, execution.ErrorOutput);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return new(AnalysisStatus.Failed, $"Could not run debugger: {ex.Message}");
        }
        finally
        {
            if (workDirectory is not null)
            {
                try { workDirectory.Delete(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    await Console.Error.WriteLineAsync($"Could not remove temporary debugger directory: {ex.Message}").ConfigureAwait(false);
                }

            }
        }
    }

    internal static bool HasDumpEvidence(string output)
    {
        var lines = output.Split('\n');
        return lines.Any(line => line.TrimStart().StartsWith("User Mini Dump File:", StringComparison.Ordinal))
            && lines.Any(line => line.TrimStart().StartsWith("ExceptionCode:", StringComparison.Ordinal))
            && !output.Contains("Unable to get exception context", StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record ProcessResult(int ExitCode, bool TimedOut, bool Truncated, string Output, string ErrorOutput);

public static class BoundedProcess
{
    public static async Task<ProcessResult> RunAsync(ProcessStartInfo start, TimeSpan timeout, int outputLimit)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Debugger process did not start.");
        process.StandardInput.Close();
        var output = ReadAsync(process.StandardOutput, outputLimit);
        var errors = ReadAsync(process.StandardError, outputLimit);
        var timedOut = false;
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            await process.WaitForExitAsync(cancellation.Token).ConfigureAwait(false);
            await Task.WhenAll(output, errors).WaitAsync(cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            timedOut = true;
            if (!process.HasExited) { process.Kill(entireProcessTree: true); }
            try
            {
                await Task.WhenAll(process.WaitForExitAsync(), output, errors)
                    .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return new(-1, true, true, "", "Debugger termination or output draining did not finish.");
            }
        }

        var stdout = await output.ConfigureAwait(false);
        var stderr = await errors.ConfigureAwait(false);
        return new(process.ExitCode, timedOut, stdout.Truncated || stderr.Truncated, stdout.Text, stderr.Text);
    }

    private static async Task<(string Text, bool Truncated)> ReadAsync(StreamReader reader, int limit)
    {
        var buffer = new char[4096];
        var text = new StringBuilder(Math.Min(limit, 4096));
        var truncated = false;
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            var available = Math.Min(count, Math.Max(0, limit - text.Length));
            text.Append(buffer, 0, available);
            truncated |= available < count;
        }

        return (text.ToString(), truncated);
    }
}
