using Daksh.Api.Modules;

namespace Daksh.Api.Tests;

public class ConnectorScheduleTests
{
    private static DateTime Utc(int y, int m, int d, int h, int min) => new(y, m, d, h, min, 0, DateTimeKind.Utc);

    [Fact]
    public void Daily_runs_at_the_local_time_and_rolls_to_tomorrow_once_it_has_passed()
    {
        // 09:00 in India (UTC+5:30) is 03:30 UTC.
        Assert.Equal(Utc(2026, 12, 3, 3, 30), ConnectorSchedule.Next("daily", 9, 0, 0, 330, Utc(2026, 12, 2, 12, 0)));
        Assert.Equal(Utc(2026, 12, 2, 3, 30), ConnectorSchedule.Next("daily", 9, 0, 0, 330, Utc(2026, 12, 1, 12, 0)));
        Assert.Equal(Utc(2026, 12, 3, 3, 30), ConnectorSchedule.Next("daily", 9, 0, 0, 330, Utc(2026, 12, 2, 3, 30))); // strictly after
    }

    [Fact]
    public void Weekly_waits_for_the_chosen_weekday()
    {
        // 2026-12-02 is a Wednesday. Next Monday 08:00 UTC is 2026-12-07.
        Assert.Equal(Utc(2026, 12, 7, 8, 0), ConnectorSchedule.Next("weekly", 8, 0, 1, 0, Utc(2026, 12, 2, 12, 0)));
        Assert.Equal(Utc(2026, 12, 9, 8, 0), ConnectorSchedule.Next("weekly", 8, 0, 3, 0, Utc(2026, 12, 2, 12, 0)));
    }

    [Fact]
    public void Hourly_runs_at_the_chosen_minute_of_the_next_hour_that_has_not_passed()
    {
        Assert.Equal(Utc(2026, 12, 2, 12, 15), ConnectorSchedule.Next("hourly", 0, 15, 0, 0, Utc(2026, 12, 2, 12, 10)));
        Assert.Equal(Utc(2026, 12, 2, 13, 15), ConnectorSchedule.Next("hourly", 0, 15, 0, 0, Utc(2026, 12, 2, 12, 15)));
    }

    [Fact]
    public void Action_inputs_are_trimmed_defaulted_and_checked()
    {
        var spec = ProviderApps.Get("readwise").Actions.Single(a => a.Id == "save");
        Assert.Equal("https://x.co", ProviderEngine.NormalizeActionInputs(spec, new Dictionary<string, string> { ["url"] = "  https://x.co ", ["tags"] = "" })!["url"]);
        Assert.Null(ProviderEngine.NormalizeActionInputs(spec, new Dictionary<string, string>()));
        Assert.Equal("Enter address.", ProviderEngine.LastInputError(spec, new Dictionary<string, string>()));
    }
}
