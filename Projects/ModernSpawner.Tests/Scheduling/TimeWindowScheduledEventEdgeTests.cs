using System;
using Server.Engines.Events;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Server.Engines.ModernSpawner.Triggers.Scheduling;
using Xunit;

namespace Server.Engines.ModernSpawner.Tests.Scheduling;

/// <summary>
/// Day and month filters choose which openings happen; they never move a close. A window
/// that opens on an allowed day closes at the first end time after it opened, even when
/// that end time falls on a disallowed day or month (product-spec §5.2).
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public class TimeWindowScheduledEventEdgeTests
{
    // 2030-01-04 is a Friday; far enough ahead that the series start is in the future.
    private static DateTime At(int month, int day, int hour) => new(2030, month, day, hour, 0, 0, DateTimeKind.Utc);

    private static TimeWindowScheduledEvent FridayNights() =>
        new(new TimeOnly(22, 0), new TimeOnly(6, 0), () => { }, () => { }, AllowedDays.Friday);

    [Fact]
    public void OpenedOnAllowedDay_ClosesNextMorning_NotNextAllowedDay()
    {
        var ev = FridayNights();
        try
        {
            ev.Schedule(At(1, 4, 23), TimeZoneInfo.Utc); // Friday 23:00

            Assert.True(ev.IsWindowOpen);
            Assert.Equal(At(1, 5, 6), ev.NextOccurrence); // Saturday 06:00
        }
        finally
        {
            ev.Cancel();
        }
    }

    [Fact]
    public void AfterMidnightOfAnAllowedOpening_IsStillOpen()
    {
        var ev = FridayNights();
        try
        {
            ev.Schedule(At(1, 5, 3), TimeZoneInfo.Utc); // Saturday 03:00, inside Friday's window

            Assert.True(ev.IsWindowOpen);
            Assert.Equal(At(1, 5, 6), ev.NextOccurrence);
        }
        finally
        {
            ev.Cancel();
        }
    }

    [Fact]
    public void ClosedAfterTheWindow_NextOpenIsNextAllowedDay()
    {
        var ev = FridayNights();
        try
        {
            ev.Schedule(At(1, 5, 23), TimeZoneInfo.Utc); // Saturday 23:00

            Assert.False(ev.IsWindowOpen);
            Assert.Equal(At(1, 11, 22), ev.NextOccurrence); // next Friday 22:00
        }
        finally
        {
            ev.Cancel();
        }
    }

    [Fact]
    public void ThursdayEarlyMorning_IsNotInsideFridaysWindow()
    {
        var ev = FridayNights();
        try
        {
            ev.Schedule(At(1, 3, 3), TimeZoneInfo.Utc); // Thursday 03:00 belongs to Wednesday's opening

            Assert.False(ev.IsWindowOpen);
            Assert.Equal(At(1, 4, 22), ev.NextOccurrence);
        }
        finally
        {
            ev.Cancel();
        }
    }

    [Fact]
    public void OpenedInAllowedMonth_ClosesInTheNextMonth()
    {
        var ev = new TimeWindowScheduledEvent(
            new TimeOnly(22, 0), new TimeOnly(6, 0), () => { }, () => { },
            allowedMonths: AllowedMonths.October
        );
        try
        {
            ev.Schedule(At(10, 31, 23), TimeZoneInfo.Utc);

            Assert.True(ev.IsWindowOpen);
            Assert.Equal(At(11, 1, 6), ev.NextOccurrence);
        }
        finally
        {
            ev.Cancel();
        }
    }
}
