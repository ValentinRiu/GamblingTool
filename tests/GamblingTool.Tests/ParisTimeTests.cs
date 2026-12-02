using GamblingTool.Core;

namespace GamblingTool.Tests;

public sealed class ParisTimeTests
{
    [Fact]
    public void Winter_time_is_utc_plus_one()
    {
        var paris = ParisTime.ToParis(new DateTimeOffset(2026, 12, 2, 19, 45, 0, TimeSpan.Zero));

        Assert.Equal(new DateTime(2026, 12, 2, 20, 45, 0), paris.DateTime);
        Assert.Equal(TimeSpan.FromHours(1), paris.Offset);
    }

    [Fact]
    public void Summer_time_is_utc_plus_two()
    {
        var paris = ParisTime.ToParis(new DateTimeOffset(2026, 7, 1, 18, 0, 0, TimeSpan.Zero));

        Assert.Equal(new DateTime(2026, 7, 1, 20, 0, 0), paris.DateTime);
        Assert.Equal(TimeSpan.FromHours(2), paris.Offset);
    }
}
