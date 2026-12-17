using System.Text.Json;

namespace CrashMonitor.PoC.Tests;

public class DisplayFeedTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-17T12:00:00Z");

    private static ObservedProcessEvent Process(int pid, DateTimeOffset timestamp) =>
        new(ObservedProcessAction.Started, pid, null, null, null, timestamp, null);

    [Fact]
    public void ChronologicalArrivalRemainsChronological()
    {
        var feed = new DisplayFeed();
        feed.PublishProcess(Process(1, Now));
        feed.PublishProcess(Process(2, Now.AddSeconds(1)));
        feed.PublishProcess(Process(3, Now.AddSeconds(2)));
        feed.Drain();

        Assert.Equal(new int?[] { 1, 2, 3 }, feed.Snapshot().Select(entry => entry.ProcessId));
    }

    [Fact]
    public void OutOfOrderAndLaterArrivalsAreInsertedChronologically()
    {
        var feed = new DisplayFeed();
        feed.PublishCrash(new ObservedCrashEvent("Application Error", 1000, Now.AddSeconds(3), 3, null, null, null));
        feed.PublishProcess(Process(1, Now.AddSeconds(1)));
        feed.Drain();
        feed.PublishProcess(Process(2, Now.AddSeconds(2)));
        feed.Drain();

        var entries = feed.Snapshot();
        Assert.Equal(new int?[] { 1, 2, 3 }, entries.Select(entry => entry.ProcessId));
        Assert.Equal(new long[] { 2, 3, 1 }, entries.Select(entry => entry.Id));
    }

    [Fact]
    public void EqualInstantsUseArrivalSequenceWithoutChangingOffsets()
    {
        var feed = new DisplayFeed();
        var offsetTime = Now.ToOffset(TimeSpan.FromHours(2));
        feed.PublishProcess(Process(1, offsetTime));
        feed.PublishProcess(Process(2, Now));
        feed.Drain();

        var entries = feed.Snapshot();
        Assert.Equal(new int?[] { 1, 2 }, entries.Select(entry => entry.ProcessId));
        Assert.True(entries[0].Id < entries[1].Id);
        Assert.Equal(TimeSpan.FromHours(2), entries[0].Timestamp.Offset);
        Assert.Equal(TimeSpan.Zero, entries[1].Timestamp.Offset);
        Assert.Equal(offsetTime, ((ObservedProcessEvent)entries[0].Payload).Timestamp);
    }

    [Fact]
    public void BoundedHistoryEvictsOldestArrivalNotOldestTimestamp()
    {
        var feed = new DisplayFeed(pendingCapacity: 4, historyCapacity: 2);
        feed.PublishProcess(Process(1, Now.AddSeconds(3)));
        feed.PublishProcess(Process(2, Now.AddSeconds(2)));
        feed.Drain();
        feed.PublishProcess(Process(3, Now.AddSeconds(1)));
        feed.Drain();

        Assert.Equal(new int?[] { 3, 2 }, feed.Snapshot().Select(entry => entry.ProcessId));
        Assert.Equal(1, feed.Omitted);
    }

    [Fact]
    public async Task StalledConsumerDoesNotBlockProducersAndPendingQueueIsBounded()
    {
        var feed = new DisplayFeed(pendingCapacity: 8, historyCapacity: 4);
        var producer = Task.Run(() =>
        {
            for (var i = 0; i < 100_000; i++)
            {
                feed.PublishProcess(new ObservedProcessEvent(ObservedProcessAction.Started, i, null, null, null, Now, null));
            }
        });

        await producer.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(100_000, feed.Processes);
        Assert.Equal(99_992, feed.Omitted);
        Assert.Equal(8, feed.Drain().Count);
        Assert.Equal(4, feed.Snapshot().Length);
        Assert.Equal(99_996, feed.Omitted);
        Assert.Null(feed.EventsLost);
    }

    [Fact]
    public void EventTypesAndOptionalFieldsAreRepresentedWithoutLosingPayload()
    {
        var feed = new DisplayFeed();
        var report = Guid.NewGuid();
        var application = new ObservedCrashEvent("Application Error", 1000, Now, 42, "app.exe", null,
            "<Event>original</Event>", report, ExceptionCode: "0xe0434352");
        feed.PublishProcess(new ObservedProcessEvent(ObservedProcessAction.Started, 42, null, null, null, Now, null));
        feed.PublishProcess(new ObservedProcessEvent(ObservedProcessAction.Exited, 42, null, null, null, Now, null));
        feed.PublishCrash(application);
        feed.PublishCrash(new ObservedCrashEvent("Windows Error Reporting", 1001, Now, null, null, null, null, report));
        feed.PublishCrash(new ObservedCrashEvent("Application Error", 999, Now, null, null, null, null));
        feed.PublishMessage("Warning", "warning");
        feed.PublishMessage("Error", "error");

        var entries = feed.Drain();
        Assert.Equal(new[] { "Start", "Stop", "App Error", "WER", "Event", "Warning", "Error" },
            entries.Select(entry => entry.Kind));
        Assert.Equal(1, feed.Processes);
        Assert.Equal(1, feed.Candidates);
        Assert.Equal(report, entries[2].ReportId);
        Assert.Equal("0xe0434352", entries[2].ExceptionCode);
        Assert.Null(entries[3].ProcessId);
        using var details = JsonDocument.Parse(DisplayFeed.Details(entries[2]));
        Assert.Equal("<Event>original</Event>", details.RootElement.GetProperty("RawXml").GetString());
    }

    [Fact]
    public void CompletionDrainsQueuedEntriesAndKeepsLossCountersSeparate()
    {
        var feed = new DisplayFeed(pendingCapacity: 2, historyCapacity: 2);
        feed.SetEventsLost(7);
        feed.PublishMessage("Info", "first");
        feed.PublishMessage("Info", "second");
        feed.PublishMessage("Info", "omitted");
        feed.Complete();
        Assert.False(feed.IsCompleted);
        Assert.Equal(2, feed.Drain().Count);
        Assert.True(feed.IsCompleted);
        Assert.Equal(1, feed.Omitted);
        Assert.Equal(7, feed.EventsLost);
    }

    [Fact]
    public async Task RawConsumerWritesOriginalPayloadAndStopsAfterCompletion()
    {
        var feed = new DisplayFeed();
        using var output = new StringWriter();
        var consumer = ConsoleDashboard.RunAsync(feed, raw: true, output);
        feed.PublishCrash(new ObservedCrashEvent("Application Error", 1000, Now, null, null, null, "<Event />"));
        feed.Complete();
        await consumer.WaitAsync(TimeSpan.FromSeconds(5));

        using var json = JsonDocument.Parse(output.ToString());
        Assert.Equal("<Event />", json.RootElement.GetProperty("RawXml").GetString());
        Assert.Equal(1000, json.RootElement.GetProperty("EventId").GetInt32());
    }

    [Fact]
    public async Task RawConsumerRetainsArrivalOrder()
    {
        var feed = new DisplayFeed();
        using var output = new StringWriter();
        feed.PublishProcess(Process(2, Now.AddSeconds(1)));
        feed.PublishProcess(Process(1, Now));
        feed.Complete();
        await ConsoleDashboard.RunAsync(feed, raw: true, output);

        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        using var first = JsonDocument.Parse(lines[0]);
        using var second = JsonDocument.Parse(lines[1]);
        Assert.Equal(2, first.RootElement.GetProperty("ProcessId").GetInt32());
        Assert.Equal(1, second.RootElement.GetProperty("ProcessId").GetInt32());
        Assert.Equal(new int?[] { 1, 2 }, feed.Snapshot().Select(entry => entry.ProcessId));
    }
}
