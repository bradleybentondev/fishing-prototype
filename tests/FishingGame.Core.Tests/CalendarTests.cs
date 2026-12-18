using FishingGame.Core.Fish;

namespace FishingGame.Core.Tests;

public class CalendarTests
{
    [Theory]
    [InlineData(2026, 12, 18, Season.Winter)]
    [InlineData(2027, 2, 28, Season.Winter)]
    [InlineData(2027, 3, 1, Season.Spring)]
    [InlineData(2027, 6, 1, Season.Summer)]
    [InlineData(2027, 9, 30, Season.Autumn)]
    [InlineData(2027, 11, 30, Season.Autumn)]
    public void Season_follows_northern_meteorological_calendar(int y, int m, int d, Season expected) =>
        Assert.Equal(expected, GameCalendar.SeasonAt(new DateTime(y, m, d, 12, 0, 0, DateTimeKind.Utc)));

    [Fact]
    public void Tide_cycles_every_seven_days_through_four_phases()
    {
        var start = DateTime.UnixEpoch;
        Assert.Equal(Tide.Low, GameCalendar.TideAt(start));
        Assert.Equal(Tide.Rising, GameCalendar.TideAt(start.AddHours(42)));
        Assert.Equal(Tide.High, GameCalendar.TideAt(start.AddHours(84)));
        Assert.Equal(Tide.Falling, GameCalendar.TideAt(start.AddHours(126)));
        Assert.Equal(Tide.Low, GameCalendar.TideAt(start.AddDays(7)));

        var now = new DateTime(2026, 12, 18, 9, 30, 0, DateTimeKind.Utc);
        Assert.Equal(GameCalendar.TideAt(now), GameCalendar.TideAt(now.AddDays(7 * 52)));
    }

    [Theory]
    [InlineData(20, 4, 23, true)]
    [InlineData(20, 4, 2, true)]
    [InlineData(20, 4, 12, false)]
    [InlineData(6, 18, 18, false)]
    [InlineData(6, 18, 6, true)]
    public void Time_window_handles_midnight_wrap(double from, double to, double hour, bool expected) =>
        Assert.Equal(expected, new TimeWindow(from, to).Contains(hour));
}
