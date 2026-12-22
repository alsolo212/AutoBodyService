using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.Audit;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AutoBodyService.Infrastructure.Appointments;

public sealed class RepairCapacityRecord
{
    public int Id { get; set; }
    public int? Workplaces { get; set; }
    public int PauseBufferDays { get; set; } = 2;
    public int AdditionalOrders { get; set; } = 3;
}

public sealed class RepairCapacityStore(ApplicationDbContext db, IAdminAuditWriter audit, TimeProvider clock) : IRepairCapacity
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
    public static DateOnly LocalDate(DateTimeOffset value) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(value, Kyiv).DateTime);
    public static DateTimeOffset MidnightUtc(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue), Kyiv), TimeSpan.Zero);

    internal static Task LockAsync(ApplicationDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT 1 FROM \"RepairCapacity\" WHERE \"Id\" = 1 FOR UPDATE", ct);

    internal static async Task<List<RepairPeriod>> ReservationsAsync(ApplicationDbContext db, Guid? excluded, DateOnly today, CancellationToken ct)
    {
        var plans = await db.Appointments.AsNoTracking().Where(a => a.Id != excluded &&
            (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.InProgress || a.Status == AppointmentStatus.Paused) && a.RepairPlan != null)
            .Select(a => new { a.Id, a.Status, a.RepairPlan!.PlannedStartUtc, a.RepairPlan.EstimatedFinishUtc, a.RepairPlan.ForecastFinishUtc }).ToListAsync(ct);
        var pauses = await db.RepairPauses.AsNoTracking().Where(p => p.EndedAtUtc == null).ToDictionaryAsync(p => p.AppointmentId, ct);
        var periods = plans.Select(p =>
        {
            pauses.TryGetValue(p.Id, out var pause);
            var finish = p.Status == AppointmentStatus.Scheduled ? p.EstimatedFinishUtc : p.ForecastFinishUtc ?? p.EstimatedFinishUtc;
            return RepairLoadPlanner.EffectivePeriod(p.Status, new(LocalDate(p.PlannedStartUtc), LocalDate(finish)),
                today, pause?.ExpectedReturn, pause?.WorkplaceReleased ?? false);
        }).ToList();
        // An overdue vehicle still occupies a real workplace today, without changing its forecast.
        for (var i = 0; i < plans.Count; i++)
        {
            var plan = plans[i];
            pauses.TryGetValue(plan.Id, out var pause);
            var held = plan.Status == AppointmentStatus.InProgress || plan.Status == AppointmentStatus.Paused && pause is { WorkplaceReleased: false };
            if (held && periods[i].Finish < today)
                periods.Add(new(today, today));
        }
        return periods;
    }

    internal static Task<int> ActualCountAsync(ApplicationDbContext db, CancellationToken ct) =>
        db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress ||
            (a.Status == AppointmentStatus.Paused && db.RepairPauses.Any(p => p.AppointmentId == a.Id && p.EndedAtUtc == null && !p.WorkplaceReleased)), ct);

    public async Task<RepairCapacityOverview> OverviewAsync(DateOnly firstDay, CancellationToken cancellationToken)
    {
        var capacity = await db.RepairCapacity.AsNoTracking().SingleAsync(cancellationToken);
        var actual = await ActualCountAsync(db, cancellationToken);
        var plans = await ReservationsAsync(db, null, LocalDate(clock.GetUtcNow()), cancellationToken);
        var first = new DateOnly(firstDay.Year, firstDay.Month, 1);
        var days = Enumerable.Range(0, DateTime.DaysInMonth(first.Year, first.Month)).Select(i => first.AddDays(i))
            .Select(day => new RepairCapacityDay(day, plans.Count(p => p.Start <= day && day <= p.Finish))).ToArray();
        return new(capacity.Workplaces, actual, days, capacity.AdditionalOrders);
    }

    public async Task<bool> SetWorkplacesAsync(int workplaces, string actorId, CancellationToken cancellationToken, int? additionalOrders = null)
    {
        if (workplaces <= 0 || additionalOrders is < 0 or > 10) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await LockAsync(db, cancellationToken);
        var item = await db.RepairCapacity.SingleAsync(cancellationToken);
        if (item.Workplaces != workplaces || additionalOrders is not null && item.AdditionalOrders != additionalOrders)
        {
            item.Workplaces = workplaces;
            if (additionalOrders is int extra) item.AdditionalOrders = extra;
            audit.RecordRepairCapacityChange(actorId);
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<RepairAvailabilityPreview?> PreviewAsync(DateOnly start, int durationDays, CancellationToken cancellationToken)
    {
        var today = LocalDate(clock.GetUtcNow());
        var latest = RepairPeriod.LatestStart(today);
        if (start.Year < 2 || start < today || start > latest || !RepairPeriod.TryCreate(start, durationDays, out var period) || period.Finish.Year > 9998) return null;
        var capacity = await db.RepairCapacity.AsNoTracking().SingleAsync(cancellationToken);
        var plans = await ReservationsAsync(db, null, today, cancellationToken);
        var actual = await ActualCountAsync(db, cancellationToken);
        var end = period.Finish;
        return new(today, latest, capacity.Workplaces is int n ? RepairAvailability.Nearest(today, latest, durationDays, plans, n, RepairPeriod.LastSupportedDate) : null,
            end, capacity.Workplaces is int count && RepairAvailability.Fits(new(start, end), plans, count), capacity.Workplaces, actual);
    }
}
