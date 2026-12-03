using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public class TimeWindowsTests
{
    private static TimeSpan T(int h, int m = 0) => new(h, m, 0);

    [Fact]
    public void ReadsTimesWrittenByHand()
    {
        Assert.Equal(T(18, 30), TimeWindows.ParseTime("18:30"));
        Assert.Equal(T(18, 30), TimeWindows.ParseTime("18h30"));
        Assert.Equal(T(8), TimeWindows.ParseTime("8h"));
        Assert.Equal(T(22), TimeWindows.ParseTime("22"));
        Assert.Null(TimeWindows.ParseTime("25:00"));
        Assert.Null(TimeWindows.ParseTime("ontem"));
    }

    [Fact]
    public void QuietHoursGoOverMidnight()
    {
        Assert.True(TimeWindows.Between(T(23), "22:00", "08:00"));
        Assert.True(TimeWindows.Between(T(7, 59), "22:00", "08:00"));
        Assert.False(TimeWindows.Between(T(12), "22:00", "08:00"));
        Assert.True(TimeWindows.Between(T(13), "12:00", "14:00"));
        Assert.False(TimeWindows.Between(T(13), "", "14:00"));   // unset: never quiet
    }

    [Fact]
    public void SeveralWindowsOrAlways()
    {
        Assert.True(TimeWindows.InAny(T(8), "07:30-09:30, 17:00-19:00"));
        Assert.True(TimeWindows.InAny(T(18), "07:30-09:30, 17:00-19:00"));
        Assert.False(TimeWindows.InAny(T(12), "07:30-09:30, 17:00-19:00"));
        Assert.True(TimeWindows.InAny(T(12), ""));
        Assert.True(TimeWindows.InAny(T(12), "nonsense"));   // nothing readable: not switched off
    }
}

public class StcpTests
{
    private const string Json = """
        {"stop_id":"CF2","stop_name":"CONDE FERREIRA","arrivals":[
          {"route_short_name":"701","trip_headsign":"Bolhão","arrival_minutes":15,"status":"ON_TIME","trip_id":"b","route_color":"#e73324"},
          {"route_short_name":"702","trip_headsign":"Bolhão","arrival_minutes":5,"status":"DELAYED","trip_id":"a","route_color":"#e73324"}]}
        """;

    [Fact]
    public void ReadsArrivalsSoonestFirst()
    {
        var stop = StcpService.Parse("CF2", Json)!;
        Assert.Equal("Conde Ferreira", stop.Name);
        Assert.Equal(["702", "701"], stop.Arrivals.Select(a => a.Line));
        Assert.True(stop.Arrivals[0].Delayed);
        Assert.Equal(5, stop.Arrivals[0].Minutes);
    }

    [Fact]
    public void UnknownStopAndLineFilter()
    {
        Assert.Null(StcpService.Parse("XX", """{"error":"Stop not found"}"""));
        var stop = StcpService.Parse("CF2", Json)!;
        Assert.Equal(["701"], StcpService.OnLines(stop.Arrivals, "701").Select(a => a.Line));
        Assert.Equal(2, StcpService.OnLines(stop.Arrivals, "").Count());
    }

    [Fact]
    public void NamesInCapitalsBecomeReadable() =>
        Assert.Equal("Praça da Liberdade", StcpService.Capitalize("PRAÇA DA LIBERDADE"));
}

public class PortugueseReminderTests
{
    [Fact]
    public void UnderstandsPortugueseTimes()
    {
        var at = CalendarService.ParseWhen("às 18h de ligar à mãe")!.Value;
        Assert.Equal((18, 0), (at.Hour, at.Minute));
        at = CalendarService.ParseWhen("amanhã às 9h30")!.Value;
        Assert.Equal((DateTime.Today.AddDays(1), 9, 30), (at.Date, at.Hour, at.Minute));
        var soon = CalendarService.ParseWhen("daqui a 10 min de tirar o bolo")!.Value;
        Assert.InRange((soon - DateTime.Now).TotalMinutes, 9.5, 10.5);
    }
}

public class CalendarLinksTests
{
    [Fact]
    public void OneLinkPerLineOrSpaceWebAddressesOnly()
    {
        var links = CalendarService.Links("https://a.example/x.ics\r\n  webcal://b.example/y.ics  nonsense\nhttps://a.example/x.ics");
        Assert.Equal(["https://a.example/x.ics", "webcal://b.example/y.ics"], links);
        Assert.Empty(CalendarService.Links(""));
    }
}

public class ClaudeDoingTests
{
    [Fact]
    public void ToolUsesInAFewWords()
    {
        var edit = System.Text.Json.Nodes.JsonNode.Parse("""{"file_path":"C:\\src\\MainWindow.cs"}""");
        Assert.EndsWith("MainWindow.cs", ClaudeBridge.Doing("Edit", edit));
        var bash = System.Text.Json.Nodes.JsonNode.Parse("""{"command":"dotnet build DynamicIsland.csproj -c Release -p:Whatever=true"}""");
        Assert.Contains("dotnet build", ClaudeBridge.Doing("Bash", bash));
        Assert.True(ClaudeBridge.Doing("Bash", bash).Length < 50);
        Assert.Equal("SomeNewTool", ClaudeBridge.Doing("SomeNewTool", null));
    }
}

public class ClaudeContextTests
{
    [Fact]
    public void TheLastAssistantUsageOverTheWindow()
    {
        string[] lines =
        [
            """{"type":"assistant","message":{"usage":{"input_tokens":10,"cache_read_input_tokens":40000,"output_tokens":5}}}""",
            """{"type":"user","message":{"content":"hi"}}""",
            """{"type":"assistant","message":{"usage":{"input_tokens":1000,"cache_creation_input_tokens":9000,"cache_read_input_tokens":90000,"output_tokens":50}}}""",
            """{"broken""",
        ];
        Assert.Equal(0.5, ClaudeBridge.ContextOfLines(lines)!.Value, 3);
        Assert.Null(ClaudeBridge.ContextOfLines(["""{"type":"user"}"""]));
    }
}
