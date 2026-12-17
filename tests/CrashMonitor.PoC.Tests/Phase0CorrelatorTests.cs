namespace CrashMonitor.PoC.Tests;

public class Phase0CorrelatorTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-17T11:49:48.1756422Z");
    private static readonly Guid ReportId = Guid.Parse("f5eee65d-9e01-4e7c-80e8-71a3b094082c");

    private static ObservedProcessEvent Process(int pid, DateTimeOffset timestamp) =>
        new(ObservedProcessAction.Started, pid, null, "CrashTestApp", null, timestamp, null);

    private static ObservedCrashEvent Application(DateTimeOffset? creationTime = null, int? pid = 1072, Guid? reportId = null) =>
        new("Application Error", 1000, Start.AddMinutes(2), pid, "CrashTestApp.exe", null, "application",
            reportId, ProcessCreationTime: creationTime, EventRecordId: 1);

    private static ObservedCrashEvent Wer(Guid? reportId = null) =>
        new("Windows Error Reporting", 1001, Start.AddMinutes(3), null, "CrashTestApp.exe", null, "wer",
            reportId, EventRecordId: 2);

    [Fact]
    public void DelayedCrashAfterPidReuseMatchesCreationTimeNotNewestStart()
    {
        var correlator = new Phase0Correlator();
        correlator.ObserveProcess(Process(1072, Start.AddMilliseconds(25)));
        correlator.ObserveProcess(Process(1072, Start.AddMinutes(1)));
        var results = correlator.ObserveCrash(Application(Start, reportId: ReportId));
        var result = Assert.Single(results);
        Assert.Equal("candidate-match", result.Status);
        Assert.Equal(Start.AddMilliseconds(25), result.ProcessStartTimestamp);
    }

    [Fact]
    public void LaterEtwStartAndEarlierWerUpdateBothEvents()
    {
        var correlator = new Phase0Correlator();
        Assert.Equal("unmatched-report", Assert.Single(correlator.ObserveCrash(Wer(ReportId))).Status);
        var afterApplication = correlator.ObserveCrash(Application(Start, reportId: ReportId));
        Assert.Equal(2, afterApplication.Count);
        Assert.All(afterApplication, result => Assert.Equal("unmatched-process", result.Status));
        var afterStart = correlator.ObserveProcess(Process(1072, Start.AddMilliseconds(25)));
        Assert.Equal(2, afterStart.Count);
        Assert.All(afterStart, result =>
        {
            Assert.Equal("candidate-match", result.Status);
            Assert.Equal(1072, result.ProcessId);
            Assert.Equal(Start.AddMilliseconds(25), result.ProcessStartTimestamp);
        });
    }

    [Fact]
    public void MissingEvidenceIsNotGuessed()
    {
        var correlator = new Phase0Correlator();
        correlator.ObserveProcess(Process(1072, Start));
        Assert.Equal("missing-process-creation-time", Assert.Single(correlator.ObserveCrash(Application())).Status);
        Assert.Equal("missing-report-id", Assert.Single(correlator.ObserveCrash(Wer())).Status);

        var noPid = new Phase0Correlator();
        Assert.Equal("missing-pid", Assert.Single(noPid.ObserveCrash(Application(Start, pid: null))).Status);

        var noStart = new Phase0Correlator();
        Assert.Equal("unmatched-process", Assert.Single(noStart.ObserveCrash(Application(Start))).Status);
    }

    [Fact]
    public void DuplicateEventsDoNotProduceDuplicateAssociations()
    {
        var correlator = new Phase0Correlator();
        var application = Application(Start, reportId: ReportId);
        correlator.ObserveProcess(Process(1072, Start));
        Assert.Single(correlator.ObserveCrash(application));
        Assert.Empty(correlator.ObserveCrash(application with { RawXml = "different rendering" }));
        Assert.Equal("candidate-match", Assert.Single(correlator.ObserveCrash(Wer(ReportId))).Status);
        Assert.Empty(correlator.ObserveCrash(Wer(ReportId)));
    }

    [Fact]
    public void NearbyReusedPidsRemainAmbiguous()
    {
        var correlator = new Phase0Correlator();
        correlator.ObserveProcess(Process(1072, Start));
        correlator.ObserveProcess(Process(1072, Start.AddMilliseconds(300)));
        var result = Assert.Single(correlator.ObserveCrash(Application(Start)));
        Assert.Equal("ambiguous-process", result.Status);
        Assert.Null(result.ProcessStartTimestamp);
    }

    [Fact]
    public void ConflictingApplicationEventsDoNotLinkWerToAnArbitraryReport()
    {
        var correlator = new Phase0Correlator();
        correlator.ObserveCrash(Application(Start, reportId: ReportId));
        correlator.ObserveCrash(Application(Start, reportId: ReportId) with
        {
            EventRecordId = 3,
            RawXml = "another application event"
        });
        Assert.Equal("ambiguous-report", Assert.Single(correlator.ObserveCrash(Wer(ReportId))).Status);
    }

    [Fact]
    public void StopWithoutStartDoesNotCreateAnInstance()
    {
        var correlator = new Phase0Correlator();
        correlator.ObserveProcess(Process(1072, Start) with { Action = ObservedProcessAction.Exited });
        Assert.Equal("unmatched-process", Assert.Single(correlator.ObserveCrash(Application(Start))).Status);
    }
}
