using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.Audit;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Appointments;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace AutoBodyService.IntegrationTests;

[Collection("PostgresIdentity")]
public sealed class RepairConflictPostgresTests(PostgresIdentityFixture fixture)
{
    private static readonly DateTimeOffset Now = new(5000, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static DateOnly Day(int day) => new(5000, 1, day);
    private readonly FakeTimeProvider clock = new(Now);

    private async Task<(Guid Id, string Owner, string Phone)> Add(DateOnly start, DateOnly finish, bool active)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var phone = "+380" + Random.Shared.Next(100_000_000, 999_999_999);
        var user = new ApplicationUser { Id = Guid.NewGuid().ToString(), Name = "Test customer", UserName = phone, PhoneNumber = phone, PhoneNormalized = phone };
        db.Users.Add(user);
        var id = Guid.NewGuid();
        var order = new Appointment(id, user.Id, Now.AddDays(-20).AddTicks(Random.Shared.Next(1, 10000000)), null, "Test", "Car", "Issue", new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero));
        order.Schedule(new RepairPlan(id, 100, RepairCapacityStore.MidnightUtc(start), RepairCapacityStore.MidnightUtc(finish), Now.AddDays(-1), true), true);
        if (active) order.StartRepair();
        db.Appointments.Add(order); await db.SaveChangesAsync();
        return (id, user.Id, phone);
    }

    private async Task<AdminAppointmentResult> Command(Guid id, uint version, string actor, DateOnly start, bool agreed = true)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
        var planning = new RepairPlanning(db, audit, clock);
        return await new AdminAppointmentCommands(new AdminAppointmentStore(db, audit, clock, planning: planning))
            .RescheduleRepairAsync(id, version, actor, start, agreed, default);
    }

    [PostgresFact]
    public async Task NearestConflictOptionStartsNoEarlierThanTheExistingAgreement()
    {
        var existing = await Add(Day(5), Day(8), false);
        var displaced = await Add(Day(7), Day(8), false);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var setting = await db.RepairCapacity.SingleAsync(); var previous = setting.Workplaces;
        setting.Workplaces = 1; await db.SaveChangesAsync();
        try
        {
            var planning = new RepairPlanning(db, scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock);
            var preview = await planning.PreviewRescheduleAsync(displaced.Id, null, default);
            Assert.NotNull(preview); Assert.Equal(Day(7), preview.AgreedStart); Assert.Equal(Day(9), preview.AlternativeStart);
        }
        finally
        {
            db.ChangeTracker.Clear();
            foreach (var item in await db.Appointments.Where(a => a.Id == existing.Id || a.Id == displaced.Id).ToListAsync())
                if (item.Status == AppointmentStatus.Scheduled) item.CancelByAdmin(true, "Test cleanup");
            (await db.RepairCapacity.SingleAsync()).Workplaces = previous;
            await db.SaveChangesAsync();
        }
    }

    [PostgresFact]
    public async Task ConflictsRemainOpenUntilResolvedAndConcurrentMovesRecheckTheLastPlace()
    {
        var blocker = await Add(Day(1), Day(4), true);
        var first = await Add(Day(5), Day(6), false);
        var second = await Add(Day(7), Day(8), false);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var setting = await db.RepairCapacity.SingleAsync(); var previousCapacity = setting.Workplaces;
        setting.Workplaces = 1; await db.SaveChangesAsync();
        try
        {
            var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
            var planning = new RepairPlanning(db, audit, clock);
            var delay = await planning.PreviewDelayAsync(blocker.Id, Day(8), default);
            Assert.NotNull(delay);
            Assert.Contains(delay.Conflicts, x => x.Id == first.Id);
            Assert.Contains(delay.Conflicts, x => x.Id == second.Id);
            var initialVersion = await db.Appointments.Where(x => x.Id == blocker.Id).Select(x => EF.Property<uint>(x, "Version")).SingleAsync();
            var commands = new AdminAppointmentCommands(new AdminAppointmentStore(db, audit, clock, planning: planning));
            Assert.Equal(AdminAppointmentResult.Success, await commands.DelayAsync(blocker.Id, initialVersion, blocker.Owner, Day(8), delay.ConfirmationToken, default));
            var overview = await planning.OverviewAsync(default);
            var a = Assert.Single(overview.Conflicts, x => x.Id == first.Id);
            var b = Assert.Single(overview.Conflicts, x => x.Id == second.Id);
            Assert.Equal(Day(5), a.Start); Assert.Equal(Day(7), b.Start);
            Assert.Equal(Day(9), a.AlternativeStart); Assert.Equal(Day(9), b.AlternativeStart);
            var p1 = await planning.PreviewRescheduleAsync(first.Id, Day(9), default);
            var p2 = await planning.PreviewRescheduleAsync(second.Id, Day(9), default);
            Assert.True(p1!.Fits); Assert.True(p2!.Fits); Assert.Equal(Day(10), p1.SelectedFinish);
            var calendar = scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>();
            var queries = new AppointmentQueries(db, planning, calendar, clock);
            var customerBefore = await queries.GetOwnAsync(first.Id, first.Owner, default);
            Assert.Equal(Day(5), RepairCapacityStore.LocalDate(customerBefore!.RepairPlan!.PlannedStartUtc));
            Assert.Equal(AdminAppointmentResult.Invalid, await Command(first.Id, p1.Version, first.Owner, Day(9), false));
            var contact = new ManualContactService(db, audit, clock, planning);
            Assert.Equal(ManualContactResult.Recorded, await contact.RecordAsync(first.Id, ManualContactReason.RepairDateConflict,
                first.Owner, p1.Version, first.Phone, "Test customer", default));
            Assert.Contains((await planning.OverviewAsync(default)).Conflicts, x => x.Id == first.Id);
            var tasks = scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>();
            Assert.Single((await tasks.GetContactTasksAsync(0, 10000, default)).Items, t => t.AppointmentId == first.Id && t.Reason == ManualContactReason.RepairDateConflict);
            var moves = await Task.WhenAll(Command(first.Id, p1.Version, first.Owner, Day(9)), Command(second.Id, p2.Version, second.Owner, Day(9)));
            Assert.Single(moves, x => x == AdminAppointmentResult.Success); Assert.Single(moves, x => x == AdminAppointmentResult.Conflict);
            var winner = moves[0] == AdminAppointmentResult.Success ? first : second;
            var loser = moves[0] == AdminAppointmentResult.Success ? second : first;
            var loserPreview = await planning.PreviewRescheduleAsync(loser.Id, Day(9), default);
            Assert.NotNull(loserPreview); Assert.False(loserPreview.Fits); Assert.Equal(Day(11), loserPreview.AlternativeStart);
            var winnerAfter = await queries.GetOwnAsync(winner.Id, winner.Owner, default);
            var loserAfter = await queries.GetOwnAsync(loser.Id, loser.Owner, default);
            Assert.Equal(Day(9), RepairCapacityStore.LocalDate(winnerAfter!.RepairPlan!.PlannedStartUtc));
            var customerChange = Assert.Single(winnerAfter.RepairReschedules!);
            Assert.Equal(winner.Id == first.Id ? Day(5) : Day(7), RepairCapacityStore.LocalDate(customerChange.PreviousStartUtc));
            Assert.Equal(Day(9), RepairCapacityStore.LocalDate(customerChange.NewStartUtc));
            Assert.Null(await queries.GetOwnAsync(winner.Id, loser.Owner, default));
            Assert.Equal(loser.Id == first.Id ? Day(5) : Day(7), RepairCapacityStore.LocalDate(loserAfter!.RepairPlan!.PlannedStartUtc));
            var history = await db.RepairRescheduleEvents.AsNoTracking().SingleAsync(e => e.AppointmentId == winner.Id);
            Assert.Equal(winner.Id == first.Id ? Day(5) : Day(7), RepairCapacityStore.LocalDate(history.PreviousStartUtc));
            Assert.Equal(Day(9), RepairCapacityStore.LocalDate(history.NewStartUtc));
            var notification = Assert.Single(await db.Notifications.AsNoTracking().Where(n => n.AppointmentId == winner.Id && n.RecipientId == winner.Owner && n.Type == "RepairPlanChanged").ToListAsync());
            Assert.Contains("09.01.5000", notification.Message);
            var blockerVersion = await db.Appointments.Where(x => x.Id == blocker.Id).Select(x => EF.Property<uint>(x, "Version")).SingleAsync();
            var cancelClock = new FakeTimeProvider(new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var cancelCommands = new AdminAppointmentCommands(new AdminAppointmentStore(db, audit, cancelClock, planning: planning));
            Assert.Equal(AdminAppointmentResult.Success, await cancelCommands.CancelAsync(blocker.Id, blockerVersion, blocker.Owner, true, "Test", default, workplaceReleased: true));
            Assert.DoesNotContain((await planning.OverviewAsync(default)).Conflicts, x => x.Id == loser.Id);
            Assert.Null(await planning.PreviewRescheduleAsync(loser.Id, Day(11), default));
            Assert.DoesNotContain((await tasks.GetContactTasksAsync(0, 10000, default)).Items, t => t.AppointmentId == loser.Id && t.Reason == ManualContactReason.RepairDateConflict);
            var original = await queries.GetOwnAsync(loser.Id, loser.Owner, default);
            Assert.Equal(loser.Id == first.Id ? Day(5) : Day(7), RepairCapacityStore.LocalDate(original!.RepairPlan!.PlannedStartUtc));
            Assert.Equal(ManualContactResult.Conflict, await contact.RecordAsync(loser.Id, ManualContactReason.RepairDateConflict,
                loser.Owner, loserPreview.Version, loser.Phone, "Test customer", default));
        }
        finally
        {
            db.ChangeTracker.Clear();
            foreach (var item in await db.Appointments.Where(a => a.Id == blocker.Id || a.Id == first.Id || a.Id == second.Id).ToListAsync())
                if (item.Status is AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused) item.CancelByAdmin(true, "Test cleanup");
            (await db.RepairCapacity.SingleAsync()).Workplaces = previousCapacity;
            await db.SaveChangesAsync();
        }
    }
    [PostgresFact]
    public async Task ExistingSixDateIntervalMovesWithoutChangingAgreementBeforeConfirmation()
    {
        var dec21 = new DateOnly(5000, 12, 21); var dec26 = new DateOnly(5000, 12, 26);
        var march1 = new DateOnly(5000, 3, 1); var march6 = new DateOnly(5000, 3, 6);
        var blocker = await Add(dec21.AddDays(-1), dec26, false);
        var order = await Add(dec21, dec26, false);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var setting = await db.RepairCapacity.SingleAsync(); var previous = setting.Workplaces;
        setting.Workplaces = 1; await db.SaveChangesAsync();
        try
        {
            var planning = new RepairPlanning(db, scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock);
            var preview = await planning.PreviewRescheduleAsync(order.Id, march1, default);
            Assert.NotNull(preview); Assert.Equal(6, preview.DurationDays); Assert.Equal(march6, preview.SelectedFinish); Assert.True(preview.Fits);
            var before = await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == order.Id);
            Assert.Equal(dec21, RepairCapacityStore.LocalDate(before.PlannedStartUtc)); Assert.Equal(dec26, RepairCapacityStore.LocalDate(before.EstimatedFinishUtc));
            Assert.Equal(AdminAppointmentResult.Success, await Command(order.Id, preview.Version, order.Owner, march1));
            var after = await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == order.Id);
            Assert.Equal(march1, RepairCapacityStore.LocalDate(after.PlannedStartUtc)); Assert.Equal(march6, RepairCapacityStore.LocalDate(after.EstimatedFinishUtc));
        }
        finally
        {
            db.ChangeTracker.Clear();
            foreach (var item in await db.Appointments.Where(a => a.Id == blocker.Id || a.Id == order.Id).ToListAsync())
                if (item.Status is AppointmentStatus.Scheduled or AppointmentStatus.InProgress) item.CancelByAdmin(true, "Test cleanup");
            (await db.RepairCapacity.SingleAsync()).Workplaces = previous; await db.SaveChangesAsync();
        }
    }

    [PostgresFact]
    public async Task PauseForecastCreatesConflictUntilCustomerAgreesToReschedule()
    {
        var paused = await Add(Day(1), Day(4), true);
        var next = await Add(Day(5), Day(6), false);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var setting = await db.RepairCapacity.SingleAsync(); var previousCapacity = setting.Workplaces;
        setting.Workplaces = 1; await db.SaveChangesAsync();
        try
        {
            var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
            var planning = new RepairPlanning(db, audit, clock);
            var commands = new AdminAppointmentCommands(new AdminAppointmentStore(db, audit, clock, planning: planning));
            var version = await db.Appointments.Where(a => a.Id == paused.Id).Select(a => EF.Property<uint>(a, "Version")).SingleAsync();
            Assert.Equal(AdminAppointmentResult.Success, await commands.PauseAsync(paused.Id, version, paused.Owner, new("Parts", 5, false, 3, Day(6)), default));
            var activePause = await db.RepairPauses.AsNoTracking().SingleAsync(p => p.AppointmentId == paused.Id && p.EndedAtUtc == null);
            Assert.Equal(Day(6), activePause.ExpectedReturn);
            var forecast = await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == paused.Id);
            Assert.Equal(Day(8), RepairCapacityStore.LocalDate(forecast.ForecastFinishUtc!.Value));
            var capacity = new RepairCapacityStore(db, audit, clock);
            Assert.Equal(1, (await capacity.OverviewAsync(Day(8), default)).Days.Single(d => d.Date == Day(8)).Reserved);
            var conflict = Assert.Single((await planning.OverviewAsync(default)).Conflicts, x => x.Id == next.Id);
            Assert.Equal(Day(5), conflict.Start); Assert.Equal(Day(9), conflict.AlternativeStart);
            var calendar = scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>();
            var queries = new AppointmentQueries(db, planning, calendar, clock);
            Assert.Equal(Day(5), RepairCapacityStore.LocalDate((await queries.GetOwnAsync(next.Id, next.Owner, default))!.RepairPlan!.PlannedStartUtc));
            var preview = await planning.PreviewRescheduleAsync(next.Id, Day(10), default);
            Assert.True(preview!.Fits);
            Assert.Equal(AdminAppointmentResult.Invalid, await Command(next.Id, preview.Version, next.Owner, Day(10), false));
            Assert.Equal(Day(5), RepairCapacityStore.LocalDate((await queries.GetOwnAsync(next.Id, next.Owner, default))!.RepairPlan!.PlannedStartUtc));
            Assert.Equal(AdminAppointmentResult.Success, await Command(next.Id, preview.Version, next.Owner, Day(10)));
            Assert.Equal(Day(10), RepairCapacityStore.LocalDate((await queries.GetOwnAsync(next.Id, next.Owner, default))!.RepairPlan!.PlannedStartUtc));
            Assert.DoesNotContain((await planning.OverviewAsync(default)).Conflicts, x => x.Id == next.Id);
            var notification = Assert.Single(await db.Notifications.AsNoTracking().Where(n => n.AppointmentId == next.Id && n.RecipientId == next.Owner && n.Type == "RepairPlanChanged").ToListAsync());
            Assert.Contains("10.01.5000", notification.Message);
        }
        finally
        {
            db.ChangeTracker.Clear();
            foreach (var order in await db.Appointments.Where(a => a.Id == paused.Id || a.Id == next.Id).ToListAsync())
                if (order.Status is AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused) order.CancelByAdmin(true, "Test cleanup");
            var active = await db.RepairPauses.SingleOrDefaultAsync(p => p.AppointmentId == paused.Id && p.EndedAtUtc == null);
            active?.End(paused.Owner, Now.AddMinutes(1));
            (await db.RepairCapacity.SingleAsync()).Workplaces = previousCapacity;
            await db.SaveChangesAsync();
        }
    }

}
