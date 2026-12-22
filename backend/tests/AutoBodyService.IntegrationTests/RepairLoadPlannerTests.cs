using AutoBodyService.Application.Appointments;
using AutoBodyService.Domain.Appointments;

namespace AutoBodyService.IntegrationTests;

public sealed class RepairLoadPlannerTests
{
    private static readonly DateOnly Start = new(2027, 1, 1);
    private static RepairLoad Load(int id, AppointmentStatus status, int start, int finish) =>
        new(new Guid(id, 0, 0, new byte[8]), status, new(Start.AddDays(start), Start.AddDays(finish)), DateTimeOffset.UnixEpoch.AddSeconds(id));

    [Fact]
    public void EarlyActualStartAndOccupiedPauseReserveFromTodayWhileReleasedPauseWaitsForReturn()
    {
        var planned = new RepairPeriod(Start.AddDays(10), Start.AddDays(15));
        var active = RepairLoadPlanner.EffectivePeriod(AppointmentStatus.InProgress, planned, Start, null, false);
        Assert.Equal(new RepairPeriod(Start, Start.AddDays(15)), active);
        var occupied = RepairLoadPlanner.EffectivePeriod(AppointmentStatus.Paused, planned, Start, Start.AddDays(4), false);
        Assert.Equal(new RepairPeriod(Start, Start.AddDays(15)), occupied);
        var released = RepairLoadPlanner.EffectivePeriod(AppointmentStatus.Paused, planned, Start, Start.AddDays(4), true);
        Assert.Equal(new RepairPeriod(Start.AddDays(4), Start.AddDays(15)), released);
        var booking = new RepairPeriod(Start.AddDays(2), Start.AddDays(3));
        Assert.False(RepairAvailability.Fits(booking, [active], 1));
        Assert.False(RepairAvailability.Fits(booking, [occupied], 1));
        Assert.True(RepairAvailability.Fits(booking, [released], 1));
    }

    [Fact]
    public void EarlyStartedOverdueRepairKeepsAValidPastPeriodWithoutInventingForecast()
    {
        var forecast = Start.AddDays(-3);
        var period = RepairLoadPlanner.EffectivePeriod(AppointmentStatus.InProgress, new(Start.AddDays(4), forecast), Start, null, false);
        Assert.Equal(new RepairPeriod(forecast, forecast), period);
        Assert.True(RepairAvailability.Fits(new(Start, Start), [period], 1));
    }

    [Fact]
    public void DelayUsesAllWorkplacesAndFlagsOnlyDisplacedScheduledOrders()
    {
        var delayed = Load(1, AppointmentStatus.InProgress, 0, 6);
        var other = Load(2, AppointmentStatus.InProgress, 0, 2);
        var first = Load(3, AppointmentStatus.Scheduled, 3, 5);
        var later = Load(4, AppointmentStatus.Scheduled, 5, 8);
        Assert.Equal(new[] { later.Id }, RepairLoadPlanner.Conflicts([delayed, other, first, later], 2));
        Assert.Empty(RepairLoadPlanner.Conflicts([delayed, other, first, later], 3));
    }

    [Fact]
    public void OverdueTemporaryRepairFlagsPausedReturnAndPreservesItsReservation()
    {
        var temporary = Load(1, AppointmentStatus.InProgress, 0, 12);
        var returning = Load(2, AppointmentStatus.Paused, 10, 15);
        var conflicts = RepairLoadPlanner.Conflicts([temporary, returning], 1);
        Assert.Contains(returning.Id, conflicts); Assert.DoesNotContain(temporary.Id, conflicts);
        Assert.Empty(RepairLoadPlanner.Conflicts([temporary, returning], 2));
    }

    [Fact]
    public void PausedRepairHoldingAPlaceIsNotDisplacedByAdditionalActualOrders()
    {
        var held = Load(1, AppointmentStatus.Paused, 0, 8) with { WorkplaceHeld = true };
        var active = Enumerable.Range(2, 3).Select(id => Load(id, AppointmentStatus.InProgress, 0, 8)).ToArray();
        var scheduled = Load(5, AppointmentStatus.Scheduled, 2, 4);
        var conflicts = RepairLoadPlanner.ConflictDates([held, .. active, scheduled], 3);
        Assert.DoesNotContain(held.Id, conflicts.Keys);
        Assert.Equal(Start.AddDays(2), conflicts[scheduled.Id]);
    }

    [Fact]
    public void ReleasedPauseReportsFirstDateThatCannotFit()
    {
        var first = Load(1, AppointmentStatus.InProgress, 0, 12);
        var second = Load(2, AppointmentStatus.InProgress, 12, 15);
        var returning = Load(3, AppointmentStatus.Paused, 10, 15);
        var conflicts = RepairLoadPlanner.ConflictDates([first, second, returning], 2);
        Assert.Equal(Start.AddDays(12), conflicts[returning.Id]);
        Assert.Empty(RepairLoadPlanner.Conflicts([first, returning], 2));
    }
}
