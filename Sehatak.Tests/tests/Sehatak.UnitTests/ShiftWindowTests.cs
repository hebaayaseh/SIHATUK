using Sehatak.Application.Common;
using Shouldly;

namespace Sehatak.UnitTests;

public class ShiftWindowTests
{
    [Theory]
    [InlineData(22, 6, true)]     // night shift
    [InlineData(16, 0, true)]     // ends at midnight
    [InlineData(8, 8, true)]      // same time = a full day
    [InlineData(8, 16, false)]
    [InlineData(0, 8, false)]
    public void Crosses_midnight_only_when_the_end_is_not_after_the_start(int startHour, int endHour, bool expected) =>
        ShiftWindow.CrossesMidnight(new TimeOnly(startHour, 0), new TimeOnly(endHour, 0)).ShouldBe(expected);

    [Fact]
    public void A_night_shift_ends_the_next_day()
    {
        var (start, end) = ShiftWindow.For(new DateOnly(2026, 12, 4), new TimeOnly(22, 0), new TimeOnly(6, 0));
        start.ShouldBe(new DateTime(2026, 12, 4, 22, 0, 0));
        end.ShouldBe(new DateTime(2026, 12, 5, 6, 0, 0));
    }

    [Fact]
    public void A_day_shift_ends_the_same_day()
    {
        var (start, end) = ShiftWindow.For(new DateOnly(2026, 12, 4), new TimeOnly(8, 0), new TimeOnly(16, 0));
        start.ShouldBe(new DateTime(2026, 12, 4, 8, 0, 0));
        end.ShouldBe(new DateTime(2026, 12, 4, 16, 0, 0));
    }
}
