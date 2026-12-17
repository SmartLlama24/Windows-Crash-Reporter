using System.Diagnostics;
using DumpAnalysisPoC;

namespace CrashMonitor.PoC.Tests;

public class DumpAnalyzerTests
{
    [Theory]
    [InlineData("User Mini Dump File: Only registers and stack\nExceptionCode: e0434352\n", true)]
    [InlineData("Loading Dump File: cdb.exe\nLast event was not an exception\n", false)]
    [InlineData("User Mini Dump File: Only registers and stack\nLast event was not an exception\n", false)]
    [InlineData("User Mini Dump File: Only registers and stack\nExceptionCode: e0434352\nUnable to get exception context\n", false)]
    public void DumpCompletionRequiresSupportedExceptionEvidence(string output, bool expected) =>
        Assert.Equal(expected, DumpAnalyzer.HasDumpEvidence(output));

    [Fact]
    public async Task MissingDumpIsReportedWithoutStartingDebugger()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dmp");
        var result = await DumpAnalyzer.AnalyzeAsync(Path.Combine(Path.GetTempPath(), "missing-cdb.exe"), path);
        Assert.Equal(AnalysisStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task LockedDumpIsReportedAsUnavailable()
    {
        var path = Path.GetTempFileName();
        try
        {
            using var locked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var result = await DumpAnalyzer.AnalyzeAsync(Path.Combine(Path.GetTempPath(), "missing-cdb.exe"), path);
            Assert.Equal(AnalysisStatus.Unavailable, result.Status);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task MissingDebuggerIsReported()
    {
        var path = Path.GetTempFileName();
        try
        {
            var debugger = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.exe");
            var result = await DumpAnalyzer.AnalyzeAsync(debugger, path);
            Assert.Equal(AnalysisStatus.Failed, result.Status);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task OutputIsBoundedWhileProcessIsDrained()
    {
        var start = Command("for /L %i in (1,1,1000) do @echo abcdefghijklmnopqrstuvwxyz");
        var result = await BoundedProcess.RunAsync(start, TimeSpan.FromSeconds(10), 100);
        Assert.False(result.TimedOut);
        Assert.True(result.Truncated);
        Assert.Equal(100, result.Output.Length);
    }

    [Fact]
    public async Task HungProcessIsTerminatedOnTimeout()
    {
        var result = await BoundedProcess.RunAsync(Command("ping -n 10 127.0.0.1 >nul"), TimeSpan.FromMilliseconds(300), 100);
        Assert.True(result.TimedOut);
    }

    private static ProcessStartInfo Command(string command)
    {
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("/d");
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add(command);
        return start;
    }
}
