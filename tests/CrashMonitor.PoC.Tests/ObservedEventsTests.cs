namespace CrashMonitor.PoC.Tests;

public class ObservedEventsTests
{
    [Fact]
    public void ProcessStopIsNotConstructedAsConfirmedCrash()
    {
        var processExit = new ObservedProcessEvent(
            ObservedProcessAction.Exited,
            1234,
            null,
            "TestApp",
            null,
            DateTimeOffset.UtcNow,
            1);

        Assert.Equal(ObservedProcessAction.Exited, processExit.Action);
    }

    [Fact]
    public void ProcessIdentityIncludesPidAndStartTimeFields()
    {
        var processStart = new ObservedProcessEvent(
            ObservedProcessAction.Started,
            1234,
            10,
            "TestApp",
            "TestApp.exe",
            DateTimeOffset.UtcNow,
            null);

        Assert.Equal(1234, processStart.ProcessId);
        Assert.NotEqual(default, processStart.Timestamp);
    }
}
