using System.Text.Json;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace CrashMonitor.PoC;

public static class ConsoleDashboard
{
    public static async Task RunAsync(DisplayFeed feed, bool raw, TextWriter? output = null)
    {
        output ??= Console.Out;
        if (raw)
        {
            await RunRawAsync(feed, output).ConfigureAwait(false);
            return;
        }

        try
        {
            await AnsiConsole.Live(new Text("Starting Windows Crash Monitor..."))
                .AutoClear(false)
                .StartAsync(async context =>
                {
                    long? selected = null;
                    DisplayEntry? details = null;
                    var offset = 0;
                    while (true)
                    {
                        feed.Drain();
                        var entries = feed.Snapshot();
                        if (!Console.IsInputRedirected)
                        {
                            while (Console.KeyAvailable)
                            {
                                var key = Console.ReadKey(true).Key;
                                if (details is not null)
                                {
                                    if (key == ConsoleKey.Escape) { details = null; offset = 0; }
                                    else if (key == ConsoleKey.DownArrow)
                                    {
                                        var maxOffset = DetailLines(details).Length - 1;
                                        offset = Math.Min(offset + 1, maxOffset);
                                    }
                                    else if (key == ConsoleKey.UpArrow) { offset = Math.Max(0, offset - 1); }
                                }
                                else if (entries.Length > 0)
                                {
                                    var index = Array.FindIndex(entries, entry => entry.Id == selected);
                                    if (index < 0) { index = entries.Length - 1; }
                                    if (key == ConsoleKey.UpArrow) { index = Math.Max(0, index - 1); }
                                    else if (key == ConsoleKey.DownArrow) { index = Math.Min(entries.Length - 1, index + 1); }
                                    else if (key == ConsoleKey.Enter) { details = entries[index]; offset = 0; }
                                    selected = entries[index].Id;
                                }
                            }
                        }

                        context.UpdateTarget(Render(feed, entries, selected, details, offset));
                        context.Refresh();
                        if (feed.IsCompleted) { break; }
                        await Task.Delay(250).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"Dashboard failed; monitoring continues in raw mode: {ex.Message}").ConfigureAwait(false);
            await RunRawAsync(feed, output).ConfigureAwait(false);
        }
    }

    private static async Task RunRawAsync(DisplayFeed feed, TextWriter output)
    {
        while (true)
        {
            foreach (var entry in feed.Drain())
            {
                await output.WriteLineAsync(JsonSerializer.Serialize(entry.Payload, entry.Payload.GetType())).ConfigureAwait(false);
            }

            if (feed.IsCompleted) { break; }
            await Task.Delay(100).ConfigureAwait(false);
        }
    }

    private static IRenderable Render(DisplayFeed feed, DisplayEntry[] entries, long? selected, DisplayEntry? details, int offset)
    {
        var status = new Panel(new Text(
            $"Monitoring: {feed.MonitoringStatus}   ETW: {feed.EtwStatus}   Event Log: {feed.EventLogStatus}\n" +
            $"Process starts: {feed.Processes}   Application Error events: {feed.Candidates}\n" +
            $"ETW lost: {feed.EventsLost?.ToString() ?? "unknown"}   Display omitted: {feed.Omitted}"))
            .Header("Windows Crash Monitor - Phase 0");

        if (details is not null)
        {
            var height = Math.Max(1, Console.WindowHeight - 11);
            var lines = DetailLines(details);
            offset = Math.Min(offset, Math.Max(0, lines.Length - 1));
            var body = string.Join(Environment.NewLine, lines.Skip(offset).Take(height));
            return new Rows(status, new Panel(new Text(body)).Header($"Event {details.Id} - Up/Down scroll, Esc back"));
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("UTC"); table.AddColumn("Type"); table.AddColumn("Process / PID");
        table.AddColumn("Exception"); table.AddColumn("Report ID"); table.AddColumn("Description");
        var count = Math.Max(1, Console.WindowHeight - 13);
        var selectedIndex = Array.FindIndex(entries, entry => entry.Id == selected);
        var end = selectedIndex < 0 ? entries.Length : Math.Min(entries.Length, Math.Max(count, selectedIndex + 1));
        foreach (var entry in entries.Skip(Math.Max(0, end - count)).Take(count))
        {
            var color = entry.Kind switch
            {
                "Start" => Color.Green, "Stop" => Color.Grey,
                "App Error" => Color.Red, "WER" => Color.Yellow,
                "Warning" => Color.Orange1, "Error" => Color.Red,
                "Match" => Color.Cyan, _ => Color.White
            };
            var marker = entry.Id == selected ? "> " : "  ";
            table.AddRow(new Text(entry.Timestamp.ToUniversalTime().ToString("HH:mm:ss.fff")),
                new Text(marker + entry.Kind, new Style(color)),
                new Text($"{entry.ProcessName ?? "-"} / {entry.ProcessId?.ToString() ?? "-"}"),
                new Text(entry.ExceptionCode ?? "-"), new Text(entry.ReportId?.ToString() ?? "-"),
                new Text(Shorten(entry.Description, 80)));
        }

        return new Rows(status, table, new Text("Up/Down: select   Enter: details   Ctrl+C: quit"));
    }

    private static string Shorten(string value, int maxLength)
    {
        var singleLine = value.Replace('\r', ' ').Replace('\n', ' ');
        return singleLine.Length <= maxLength ? singleLine : singleLine[..(maxLength - 3)] + "...";
    }

    private static string[] DetailLines(DisplayEntry entry)
    {
        var width = Math.Max(20, Console.WindowWidth - 8);
        return DisplayFeed.Details(entry).Replace("\r", "", StringComparison.Ordinal).Split('\n')
            .SelectMany(line => Wrap(line, width)).ToArray();
    }

    private static IEnumerable<string> Wrap(string line, int width)
    {
        if (line.Length == 0) { yield return ""; }
        for (var index = 0; index < line.Length; index += width)
        {
            yield return line.Substring(index, Math.Min(width, line.Length - index));
        }
    }
}
