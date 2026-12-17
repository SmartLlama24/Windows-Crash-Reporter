namespace CrashMonitor.PoC.Tests;

public class CrashEventParserTests
{
    private static readonly DateTimeOffset Timestamp = DateTimeOffset.Parse("2026-12-17T11:34:20Z");
    private const string ReportId = "88cda09f-1e7c-43d3-a967-83c0b87348f5";

    // Version 0 EventData layouts reproduced from the observed Application log events.
    private const string ApplicationErrorXml = """
        <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
          <System><Version>0</Version><Execution ProcessID="5"/></System>
          <EventData>
            <Data>CrashTestApp.exe</Data><Data>1.0.0.0</Data><Data>6aff0000</Data>
            <Data>KERNELBASE.dll</Data><Data>10.0.19041.6280</Data><Data>56511854</Data>
            <Data>e0434352</Data><Data>0000000000025369</Data><Data>2b0c</Data>
            <Data>01dd8e1a8e60972b</Data><Data>C:\test\CrashTestApp.exe</Data>
            <Data>C:\Windows\System32\KERNELBASE.dll</Data>
            <Data>88cda09f-1e7c-43d3-a967-83c0b87348f5</Data><Data></Data><Data></Data>
          </EventData>
        </Event>
        """;

    private const string WerXml = """
        <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
          <System><Version>0</Version><Execution ProcessID="5"/></System>
          <EventData>
            <Data>1522769983206358159</Data><Data>5</Data><Data>CLR20r3</Data>
            <Data>Not available</Data><Data>0</Data><Data>CrashTestApp.exe</Data>
            <Data>1.0.0.0</Data><Data>6aff0000</Data><Data>CrashTestApp</Data>
            <Data>1.0.0.0</Data><Data>c2147bea</Data><Data>d</Data><Data>671</Data>
            <Data>System.InvalidOperationException</Data><Data></Data>
            <Data>
        \\?\C:\ProgramData\Microsoft\Windows\WER\Temp\WER1CB1.tmp.mdmp
        \\?\C:\ProgramData\Microsoft\Windows\WER\Temp\WER1CF1.tmp.WERInternalMetadata.xml</Data>
            <Data>\\?\C:\ProgramData\Microsoft\Windows\WER\ReportArchive\AppCrash_CrashTestApp.exe</Data>
            <Data></Data><Data>0</Data>
            <Data>88CDA09F-1E7C-43D3-A967-83C0B87348F5</Data>
            <Data>268435456</Data><Data>d4e5baf65518a8617521f73b53a47c8f</Data><Data>0</Data>
          </EventData>
        </Event>
        """;

    [Fact]
    public void ObservedLegacyEventsShareReportIdAndPreserveEvidence()
    {
        var application = CrashEventParser.Parse("Application Error", 1000, Timestamp, ApplicationErrorXml);
        var wer = CrashEventParser.Parse("Windows Error Reporting", 1001, Timestamp, WerXml);

        Assert.Equal(11020, application.ProcessId);
        Assert.Equal("CrashTestApp.exe", application.ProcessName);
        Assert.Equal("KERNELBASE.dll", application.FaultingModule);
        Assert.Equal("e0434352", application.ExceptionCode);
        Assert.Equal(@"C:\test\CrashTestApp.exe", application.ApplicationPath);
        Assert.Equal(DateTimeOffset.FromFileTime(0x01dd8e1a8e60972b), application.ProcessCreationTime);
        Assert.Equal(Guid.Parse(ReportId), application.ReportId);
        Assert.Equal(application.ReportId, wer.ReportId);
        Assert.Null(wer.ProcessId);
        Assert.Equal("CrashTestApp.exe", wer.ProcessName);
        Assert.Equal("CLR20r3", wer.EventName);
        Assert.Equal("System.InvalidOperationException", wer.ExceptionInformation);
        Assert.Equal(2, Assert.IsType<string[]>(wer.AttachedFiles).Length);
        Assert.EndsWith("WER1CB1.tmp.mdmp", wer.AttachedFiles![0], StringComparison.Ordinal);
        Assert.EndsWith(@"ReportArchive\AppCrash_CrashTestApp.exe", wer.ReportPath, StringComparison.Ordinal);
        Assert.Equal(ApplicationErrorXml, application.RawXml);
        Assert.Equal(WerXml, wer.RawXml);
    }

    [Theory]
    [InlineData("0x2b0c")]
    [InlineData("2b0c")]
    public void NamedFieldsSupportHexPidsAndGuidNormalization(string pid)
    {
        var xml = $$"""
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><Version>1</Version><Execution ProcessID="5"/></System>
              <EventData><Data Name="IntegratorReportId"> {{{ReportId.ToUpperInvariant()}}} </Data>
                <Data Name="ProcessId">{{pid}}</Data><Data Name="AppName">CrashTestApp.exe</Data></EventData>
            </Event>
            """;

        var result = CrashEventParser.Parse("Application Error", 1000, Timestamp, xml);
        Assert.Equal(11020, result.ProcessId);
        Assert.Equal(Guid.Parse(ReportId), result.ReportId);
        Assert.Equal("CrashTestApp.exe", result.ProcessName);
    }

    [Fact]
    public void NamedWerFieldsAreParsedWithoutUsingExecutionPid()
    {
        const string xml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><Version>1</Version><Execution ProcessID="5"/></System>
              <EventData><Data Name="EventName">CLR20r3</Data>
                <Data Name="P1">CrashTestApp.exe</Data><Data Name="P9">System.InvalidOperationException</Data>
                <Data Name="ReportId">88cda09f-1e7c-43d3-a967-83c0b87348f5</Data>
                <Data Name="AttachedFiles">C:\temp\test.mdmp</Data>
                <Data Name="StorePath">C:\reports\one</Data></EventData>
            </Event>
            """;
        var result = CrashEventParser.Parse("Windows Error Reporting", 1001, Timestamp, xml);
        Assert.Null(result.ProcessId);
        Assert.Equal(Guid.Parse(ReportId), result.ReportId);
        Assert.Equal("CrashTestApp.exe", result.ProcessName);
        Assert.Equal("System.InvalidOperationException", result.ExceptionInformation);
        Assert.Equal(@"C:\temp\test.mdmp", Assert.Single(result.AttachedFiles!));
        Assert.Equal(@"C:\reports\one", result.ReportPath);
    }

    [Fact]
    public void MissingMalformedAndUnknownFieldsAreNotGuessed()
    {
        const string xml = """
            <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event">
              <System><Version>0</Version><Execution ProcessID="5"/></System>
              <EventData><Data Name="ProcessId">not-a-pid</Data>
                <Data Name="ReportId">not-a-guid</Data></EventData>
            </Event>
            """;
        var result = CrashEventParser.Parse("Application Error", 1000, Timestamp, xml);
        Assert.Null(result.ProcessId);
        Assert.Null(result.ReportId);
        Assert.Null(result.ProcessName);
        Assert.Equal(xml, result.RawXml);

        var unexpected = CrashEventParser.Parse("Application Error", 1000, Timestamp,
            ApplicationErrorXml.Replace("<Version>0</Version>", "<Version>2</Version>", StringComparison.Ordinal));
        Assert.Null(unexpected.ProcessId);
        Assert.Null(unexpected.ReportId);
        Assert.Null(unexpected.ProcessName);
    }

    [Fact]
    public void OtherWerEventNamesDoNotTreatP9AsAnException()
    {
        var xml = WerXml.Replace("CLR20r3", "OtherEvent", StringComparison.Ordinal);
        var result = CrashEventParser.Parse("Windows Error Reporting", 1001, Timestamp, xml);
        Assert.Null(result.ExceptionInformation);
        Assert.Equal(Guid.Parse(ReportId), result.ReportId);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("7fffffffffffffff")]
    [InlineData("0")]
    public void InvalidCreationTimeIsNotUsed(string value)
    {
        var xml = ApplicationErrorXml.Replace("01dd8e1a8e60972b", value, StringComparison.Ordinal);
        var result = CrashEventParser.Parse("Application Error", 1000, Timestamp, xml);
        Assert.Null(result.ProcessCreationTime);
        Assert.Equal(11020, result.ProcessId);
    }
}
