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
public sealed class RepairForecastPostgresTests(PostgresIdentityFixture fixture)
{
    private static readonly DateTimeOffset December18 = new(2030, 12, 18, 10, 0, 0, TimeSpan.Zero);
    private static DateOnly Date(int day) => new(2030, 12, day);
    private static DateTimeOffset Midnight(DateOnly date) => RepairCapacityStore.MidnightUtc(date);

    private async Task<(Guid Id, string Actor)> CreateAsync(DateOnly finish, DateOnly? start = null, bool inProgress = true)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var phone = "+380" + Random.Shared.Next(100_000_000, 999_999_999);
        var actor = new ApplicationUser { Id = Guid.NewGuid().ToString(), UserName = phone, Name = "Forecast test", PhoneNumber = phone, PhoneNormalized = phone };
        db.Users.Add(actor);
        var id = Guid.NewGuid();
        var appointment = new Appointment(id, actor.Id, December18.AddDays(-30).AddTicks(Random.Shared.Next(1, 10000000)), null, "Test", "Car", "Issue", December18.AddDays(-40));
        appointment.Schedule(new RepairPlan(id, 100, Midnight(start ?? Date(10)), Midnight(finish), December18.AddDays(-1), true), true);
        if (inProgress) appointment.StartRepair();
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return (id, actor.Id);
    }

    private async Task<uint> VersionAsync(Guid id)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Appointments.Where(a => a.Id == id).Select(a => EF.Property<uint>(a, "Version")).SingleAsync();
    }

    private async Task<AdminAppointmentResult> RunAsync(Func<AdminAppointmentCommands, Task<AdminAppointmentResult>> action, FakeTimeProvider clock)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
        var planning = new RepairPlanning(db, audit, clock);
        return await action(new AdminAppointmentCommands(new AdminAppointmentStore(db, audit, clock, planning: planning)));
    }

    [PostgresFact]
    public async Task PauseExtensionAndSecondPauseKeepAgreedDatesAndRecalculateForecast()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(20));
        RepairCapacityOverview before;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            before = await new RepairCapacityStore(db, scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock).OverviewAsync(Date(18), default);
        }
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 2, true), default), clock));
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var plan = await db.Set<RepairPlan>().SingleAsync(p => p.AppointmentId == id);
            var pause = await db.RepairPauses.SingleAsync(p => p.AppointmentId == id);
            Assert.Equal(Date(20), RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc));
            Assert.Equal(Date(22), RepairCapacityStore.LocalDate(plan.ForecastFinishUtc!.Value));
            Assert.Equal(2, pause.RemainingWorkDays);
            Assert.Equal(Date(20), pause.ExpectedReturn);
            var capacity = new RepairCapacityStore(db, scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock);
            var after = await capacity.OverviewAsync(Date(20), default);
            Assert.Equal(before.InProgress - 1, after.InProgress);
            Assert.Equal(before.Days.Single(d => d.Date == Date(18)).Reserved - 1, after.Days.Single(d => d.Date == Date(18)).Reserved);
            Assert.Equal(before.Days.Single(d => d.Date == Date(22)).Reserved + 1, after.Days.Single(d => d.Date == Date(22)).Reserved);
        }
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ChangePauseReturnAsync(id, version, actor, Date(21), default), clock));
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pause = await db.RepairPauses.SingleAsync(p => p.AppointmentId == id);
            Assert.Equal(Date(18), pause.StartedOn);
            Assert.Equal(Date(21), pause.ExpectedReturn);
            var change = await db.RepairForecastChanges.SingleAsync(x => x.AppointmentId == id && x.PreviousReturn != null);
            Assert.Equal(Date(20), change.PreviousReturn); Assert.Equal(Date(21), change.NewReturn);
            Assert.Equal(Date(23), RepairCapacityStore.LocalDate(change.NewFinishUtc));
        }
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ResumeAsync(id, version, actor, default), clock));
        clock.SetUtcNow(December18.AddDays(1));
        version = await VersionAsync(id);
        int occupiedBefore;
        await using (var countScope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = countScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            occupiedBefore = (await new RepairCapacityStore(db, countScope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock).OverviewAsync(Date(19), default)).InProgress;
        }
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("More parts", 2, false), default), clock));
        await using var verifyScope = fixture.Factory.Services.CreateAsyncScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var pauses = await verify.RepairPauses.Where(p => p.AppointmentId == id).OrderBy(p => p.StartedAtUtc).ToListAsync();
        Assert.Equal(2, pauses.Count); Assert.NotNull(pauses[0].EndedAtUtc); Assert.Null(pauses[1].EndedAtUtc);
        Assert.Equal(4, pauses[1].RemainingWorkDays);
        var current = await verify.Set<RepairPlan>().SingleAsync(p => p.AppointmentId == id);
        Assert.Equal(Date(25), RepairCapacityStore.LocalDate(current.ForecastFinishUtc!.Value));
        var occupiedAfter = (await new RepairCapacityStore(verify, verifyScope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock).OverviewAsync(Date(19), default)).InProgress;
        Assert.Equal(occupiedBefore, occupiedAfter);
        var setting = await verify.RepairCapacity.SingleAsync(); var previous = setting.Workplaces;
        setting.Workplaces = 1; await verify.SaveChangesAsync();
        try
        {
            version = await VersionAsync(id);
            Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ResumeAsync(id, version, actor, default), clock));
        }
        finally { setting.Workplaces = previous; await verify.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task OverdueRequiresNewEstimateAndLateResumeRequiresAFeasibleForecast()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(17));
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
            var queries = new AppointmentQueries(db, new RepairPlanning(db, audit, clock), scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>(), clock);
            var details = await queries.GetForAdminAsync(id, default);
            Assert.True(details!.IsOverdue);
            Assert.Null(details.SuggestedRemainingWorkDays);
            Assert.Equal(Date(17), RepairCapacityStore.LocalDate(details.RepairPlan!.ForecastFinishUtc!.Value));
        }
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Invalid, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 2, true), default), clock));
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 2, true, 2), default), clock));
        clock.SetUtcNow(December18.AddDays(3));
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Conflict, await RunAsync(c => c.ResumeAsync(id, version, actor, default), clock));
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ResumeWithForecastAsync(id, version, actor, Date(23), default), clock));
        await using var verifyScope = fixture.Factory.Services.CreateAsyncScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var plan = await verify.Set<RepairPlan>().SingleAsync(p => p.AppointmentId == id);
        Assert.Equal(Date(17), RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc));
        Assert.Equal(Date(23), RepairCapacityStore.LocalDate(plan.ForecastFinishUtc!.Value));
    }

    [PostgresFact]
    public async Task DelayUpdatesForecastButPreservesKnownAgreementAndHistory()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(20));
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
        var planning = new RepairPlanning(db, audit, clock);
        var preview = await planning.PreviewDelayAsync(id, Date(23), default);
        Assert.NotNull(preview);
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.DelayAsync(id, version, actor, Date(23), preview.ConfirmationToken, default), clock));
        var plan = await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == id);
        Assert.Equal(Date(20), RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc));
        Assert.Equal(Date(23), RepairCapacityStore.LocalDate(plan.ForecastFinishUtc!.Value));
        var history = await db.RepairForecastChanges.AsNoTracking().SingleAsync(x => x.AppointmentId == id);
        Assert.Equal(Date(20), RepairCapacityStore.LocalDate(history.PreviousFinishUtc));
        Assert.Equal(Date(23), RepairCapacityStore.LocalDate(history.NewFinishUtc));
    }

    [PostgresFact]
    public async Task OverdueOrderKeepsPlaceUntilFinishedWithoutMovingNextOrder()
    {
        var clock = new FakeTimeProvider(December18);
        var overdue = await CreateAsync(Date(17));
        var next = await CreateAsync(Date(20), Date(18), false);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
        var setting = await db.RepairCapacity.SingleAsync(); var previous = setting.Workplaces;
        setting.Workplaces = await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress ||
            a.Status == AppointmentStatus.Paused && db.RepairPauses.Any(p => p.AppointmentId == a.Id && p.EndedAtUtc == null && !p.WorkplaceReleased));
        await db.SaveChangesAsync();
        try
        {
            var overview = await new RepairPlanning(db, audit, clock).OverviewAsync(default);
            Assert.DoesNotContain(overview.Conflicts, x => x.Id == next.Id);
            var nextVersion = await VersionAsync(next.Id);
            var start = new TransitionCommand(AppointmentStatus.InProgress, false, false, false, "TEST-01");
            Assert.Equal(AdminAppointmentResult.Conflict, await RunAsync(c => c.TransitionAsync(next.Id, nextVersion, next.Actor, start, default), clock));
            var oldVersion = await VersionAsync(overdue.Id);
            Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.TransitionAsync(overdue.Id, oldVersion, overdue.Actor, new(AppointmentStatus.AwaitingPayment, false, false, false), default), clock));
            Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.TransitionAsync(next.Id, nextVersion, next.Actor, start, default), clock));
            var plan = await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == overdue.Id);
            Assert.Null(plan.ForecastFinishUtc);
            Assert.Equal(Date(17), RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc));
        }
        finally { setting.Workplaces = previous; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task ConcurrentResumeCompetesForLastFreePlace()
    {
        var clock = new FakeTimeProvider(December18);
        var first = await CreateAsync(Date(20)); var second = await CreateAsync(Date(20));
        foreach (var item in new[] { first, second })
        {
            var version = await VersionAsync(item.Id);
            Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(item.Id, version, item.Actor, new("Parts", 2, true), default), clock));
        }
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var setting = await db.RepairCapacity.SingleAsync(); var previous = setting.Workplaces;
        var occupied = await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress ||
            a.Status == AppointmentStatus.Paused && db.RepairPauses.Any(p => p.AppointmentId == a.Id && p.EndedAtUtc == null && !p.WorkplaceReleased));
        setting.Workplaces = occupied + 1; await db.SaveChangesAsync();
        try
        {
            var v1 = await VersionAsync(first.Id); var v2 = await VersionAsync(second.Id);
            var results = await Task.WhenAll(RunAsync(c => c.ResumeAsync(first.Id, v1, first.Actor, default), clock), RunAsync(c => c.ResumeAsync(second.Id, v2, second.Actor, default), clock));
            Assert.Single(results, x => x == AdminAppointmentResult.Success);
            Assert.Single(results, x => x == AdminAppointmentResult.Conflict);
        }
        finally { setting.Workplaces = previous; await db.SaveChangesAsync(); }
    }
}
