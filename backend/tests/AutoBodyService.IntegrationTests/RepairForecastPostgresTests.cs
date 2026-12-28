using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.Audit;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Appointments;
using AutoBodyService.Infrastructure.Audit;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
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
    public async Task NavigationCountsEachOverdueRepairUntilItIsNoLongerInProgress()
    {
        var clock = new FakeTimeProvider(December18);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var planning = new RepairPlanning(db, scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock);
        var overview = new AdminOverviewQueries(db, scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>(), clock, planning);
        var before = await overview.GetNavigationCountsAsync(default);
        var first = await CreateAsync(Date(14));
        var second = await CreateAsync(Date(16));
        var ids = new[] { first.Id, second.Id };
        try
        {
            var twoOverdue = await overview.GetNavigationCountsAsync(default);
            Assert.Equal(before.Orders + 2, twoOverdue.Orders);
            await db.Appointments.Where(a => a.Id == first.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(a => a.Status, AppointmentStatus.AwaitingPayment));
            var oneOverdue = await overview.GetNavigationCountsAsync(default);
            Assert.Equal(before.Orders + 1, oneOverdue.Orders);
            await db.Appointments.Where(a => a.Id == second.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(a => a.Status, AppointmentStatus.AwaitingPayment));
            Assert.Equal(before.Orders, (await overview.GetNavigationCountsAsync(default)).Orders);
        }
        finally
        {
            await db.Appointments.Where(a => ids.Contains(a.Id))
                .ExecuteUpdateAsync(update => update.SetProperty(a => a.Status, AppointmentStatus.AwaitingPayment));
        }
    }

    [PostgresFact]
    public async Task HeldPauseIsNotDisplacedButReleasedPauseReportsItsConflictingDate()
    {
        var clock = new FakeTimeProvider(December18);
        var held = await CreateAsync(Date(22));
        var released = await CreateAsync(Date(22));
        var active = await CreateAsync(Date(22));
        var heldVersion = await VersionAsync(held.Id);
        var releasedVersion = await VersionAsync(released.Id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(held.Id, heldVersion, held.Actor, new("Parts", 2, false, ExpectedReturn: Date(20)), default), clock));
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(released.Id, releasedVersion, released.Actor, new("Parts", 2, true, ExpectedReturn: Date(20)), default), clock));
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var settings = await db.RepairCapacity.SingleAsync(); var previous = settings.Workplaces;
        settings.Workplaces = 1; await db.SaveChangesAsync();
        try
        {
            var planning = new RepairPlanning(db, scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock);
            var overview = await planning.OverviewAsync(default);
            Assert.DoesNotContain(overview.Conflicts, order => order.Id == held.Id);
            Assert.Equal(Date(20), Assert.Single(overview.Conflicts, order => order.Id == released.Id).ConflictDate);
            var queries = new AppointmentQueries(db, planning, scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>(), clock);
            var detail = await queries.GetForAdminAsync(released.Id, default);
            Assert.True(detail!.DateConflict);
            Assert.Equal(Date(20), detail.ConflictDate);
        }
        finally
        {
            var testIds = new[] { held.Id, released.Id, active.Id };
            var pauses = await db.RepairPauses.Where(p => testIds.Contains(p.AppointmentId) && p.EndedAtUtc == null).ToListAsync();
            foreach (var pause in pauses) pause.End(pause.ActorId, December18);
            settings.Workplaces = previous; await db.SaveChangesAsync();
            await db.Appointments.Where(a => testIds.Contains(a.Id)).ExecuteUpdateAsync(update => update.SetProperty(a => a.Status, AppointmentStatus.AwaitingPayment));
        }
    }

    [PostgresFact]
    public async Task ConcurrentScheduledPausesAllowOnlyOneVersionToWin()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(20));
        var version = await VersionAsync(id);
        var results = await Task.WhenAll(
            RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 0, false, 3, Date(25), Date(21)), default), clock),
            RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 0, false, 3, Date(25), Date(21)), default), clock));
        Assert.Single(results, r => r == AdminAppointmentResult.Success);
        Assert.Single(results, r => r == AdminAppointmentResult.Conflict);
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.CancelScheduledPauseAsync(id, version, actor, default), clock));
    }

    [PostgresFact]
    public async Task DuePauseIsActivatedOnceWhenWorkerRunsAfterRestart()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(20));
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 0, false, 3, Date(25), Date(21)), default), clock));
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(Environment.GetEnvironmentVariable("AUTOBODY_IDENTITY_POSTGRES")));
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped<IAdminAuditWriter, AdminAuditWriter>();
        services.AddScoped<IAdminAppointmentStore, AdminAppointmentStore>();
        services.AddScoped<IAdminAppointmentCommands, AdminAppointmentCommands>();
        await using var provider = services.BuildServiceProvider();
        var worker = new ScheduledPauseBackgroundService(provider.GetRequiredService<IServiceScopeFactory>(), clock, NullLogger<ScheduledPauseBackgroundService>.Instance);
        clock.SetUtcNow(December18.AddDays(4));
        await worker.ProcessDueAsync(default);
        await worker.ProcessDueAsync(default);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(AppointmentStatus.Paused, (await db.Appointments.SingleAsync(a => a.Id == id)).Status);
        Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id && e.ToStatus == AppointmentStatus.Paused).ToListAsync());
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ReleasePauseWorkplaceAsync(id, version, actor, default), clock));
    }

    [PostgresFact]
    public async Task ChangingAgreedDatesKeepsScheduledForecastAndCancellationKeepsTheNewDates()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(20));
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 0, false, 3, Date(25), Date(21)), default), clock));
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PutPlanAsync(id, version, actor,
            new(100, Midnight(Date(10)), Midnight(Date(22)), true, CalendarDatesOnly: true), default), clock));
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var plan = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<RepairPlan>().SingleAsync(p => p.AppointmentId == id);
            Assert.Equal(Date(27), RepairCapacityStore.LocalDate(plan.ForecastFinishUtc!.Value));
        }
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.CancelScheduledPauseAsync(id, version, actor, default), clock));
        await using var verify = fixture.Factory.Services.CreateAsyncScope();
        var revised = await verify.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<RepairPlan>().SingleAsync(p => p.AppointmentId == id);
        Assert.Equal(Date(22), RepairCapacityStore.LocalDate(revised.EstimatedFinishUtc));
        Assert.Equal(Date(22), RepairCapacityStore.LocalDate(revised.ForecastFinishUtc!.Value));
    }

    [PostgresFact]
    public async Task CancellingScheduledPausePreservesAnAdditionalForecastDelay()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(20));
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 0, false, 3, Date(25), Date(21)), default), clock));
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var order = await db.Appointments.Include(a => a.RepairPlan).SingleAsync(a => a.Id == id);
            order.RepairPlan!.SetForecast(Midnight(Date(29)));
            await db.SaveChangesAsync();
        }
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.CancelScheduledPauseAsync(id, version, actor, default), clock));
        await using var verifyScope = fixture.Factory.Services.CreateAsyncScope();
        var plan = await verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<RepairPlan>().SingleAsync(p => p.AppointmentId == id);
        Assert.Equal(Date(22), RepairCapacityStore.LocalDate(plan.ForecastFinishUtc!.Value));
    }

    [PostgresFact]
    public async Task ScheduledPauseCanBeCancelledBeforeItStartsWithoutLosingPriorForecast()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(20));
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 0, false, 3, Date(25), Date(21)), default), clock));
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var order = await db.Appointments.Include(a => a.RepairPlan).SingleAsync(a => a.Id == id);
            Assert.Equal(AppointmentStatus.InProgress, order.Status);
            Assert.Equal(Date(27), RepairCapacityStore.LocalDate(order.RepairPlan!.ForecastFinishUtc!.Value));
            Assert.True((await db.RepairPauses.SingleAsync(p => p.AppointmentId == id)).IsScheduled);
        }
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.CancelScheduledPauseAsync(id, version, actor, default), clock));
        await using var verifyScope = fixture.Factory.Services.CreateAsyncScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var plan = await verify.Set<RepairPlan>().SingleAsync(p => p.AppointmentId == id);
        Assert.Equal(Date(20), RepairCapacityStore.LocalDate(plan.ForecastFinishUtc!.Value));
        Assert.NotNull((await verify.RepairPauses.SingleAsync(p => p.AppointmentId == id)).EndedAtUtc);
    }

    [PostgresFact]
    public async Task ScheduledPauseActivatesOnDateAndWorkplaceIsReleasedOnlyOnConfirmation()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(20));
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 0, false, 3, Date(25), Date(21)), default), clock));
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Conflict, await RunAsync(c => c.ActivateScheduledPauseAsync(id, version, actor, default), clock));
        clock.SetUtcNow(December18.AddDays(3));
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ActivateScheduledPauseAsync(id, version, actor, default), clock));
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(AppointmentStatus.Paused, (await db.Appointments.SingleAsync(a => a.Id == id)).Status);
            var pause = await db.RepairPauses.SingleAsync(p => p.AppointmentId == id);
            Assert.False(pause.IsScheduled); Assert.False(pause.WorkplaceReleased);
        }
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ReleasePauseWorkplaceAsync(id, version, actor, default), clock));
        await using var verifyScope = fixture.Factory.Services.CreateAsyncScope();
        Assert.True((await verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().RepairPauses.SingleAsync(p => p.AppointmentId == id)).WorkplaceReleased);
    }

    [PostgresFact]
    public async Task EarlyResumeUsesActualDateAndKeepsTheAgreedFinish()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(20));
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 0, false, 3, Date(25)), default), clock));
        clock.SetUtcNow(December18.AddDays(5));
        version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ResumeAsync(id, version, actor, default), clock));
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var plan = await db.Set<RepairPlan>().SingleAsync(p => p.AppointmentId == id);
        Assert.Equal(Date(20), RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc));
        Assert.Equal(Date(25), RepairCapacityStore.LocalDate(plan.ForecastFinishUtc!.Value));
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
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 2, true, ExpectedReturn: Date(20)), default), clock));
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var plan = await db.Set<RepairPlan>().SingleAsync(p => p.AppointmentId == id);
            var pause = await db.RepairPauses.SingleAsync(p => p.AppointmentId == id);
            Assert.Equal(Date(20), RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc));
            Assert.Equal(Date(22), RepairCapacityStore.LocalDate(plan.ForecastFinishUtc!.Value));
            Assert.Equal(3, pause.RemainingWorkDays);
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
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("More parts", 2, false, ExpectedReturn: Date(21)), default), clock));
        await using var verifyScope = fixture.Factory.Services.CreateAsyncScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var pauses = await verify.RepairPauses.Where(p => p.AppointmentId == id).OrderBy(p => p.StartedAtUtc).ToListAsync();
        Assert.Equal(2, pauses.Count); Assert.NotNull(pauses[0].EndedAtUtc); Assert.Null(pauses[1].EndedAtUtc);
        Assert.Equal(2, pauses[1].RemainingWorkDays);
        var current = await verify.Set<RepairPlan>().SingleAsync(p => p.AppointmentId == id);
        Assert.Equal(Date(22), RepairCapacityStore.LocalDate(current.ForecastFinishUtc!.Value));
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
        Assert.Equal(AdminAppointmentResult.Invalid, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 2, true, ExpectedReturn: Date(20)), default), clock));
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 2, true, 2, Date(20)), default), clock));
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
    public async Task LegacyPauseUsesSavedForecastWithoutRewritingHistoryOrAgreement()
    {
        var clock = new FakeTimeProvider(December18);
        var (id, actor) = await CreateAsync(Date(20));
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var order = await db.Appointments.Include(a => a.RepairPlan).SingleAsync(a => a.Id == id);
            order.PauseRepair(); order.RepairPlan!.SetForecast(Midnight(Date(22)));
            var legacy = new RepairPause(id, "Parts", 2, true, Date(18), actor, December18);
            legacy.SetRemainingWorkDays(2); db.RepairPauses.Add(legacy); await db.SaveChangesAsync();
            var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
            var details = await new AppointmentQueries(db, new RepairPlanning(db, audit, clock), scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>(), clock).GetForAdminAsync(id, default);
            Assert.Equal(3, details!.ActivePause!.RemainingWorkDays);
            Assert.Equal(2, (await db.RepairPauses.AsNoTracking().SingleAsync(p => p.AppointmentId == id)).RemainingWorkDays);
        }
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ChangePauseReturnAsync(id, version, actor, Date(21), default), clock));
        await using var verifyScope = fixture.Factory.Services.CreateAsyncScope();
        var plan = await verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == id);
        Assert.Equal(Date(20), RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc));
        Assert.Equal(Date(23), RepairCapacityStore.LocalDate(plan.ForecastFinishUtc!.Value));
    }

    [PostgresFact]
    public async Task FiveDayPreviewAndBookingOccupyDecember21Through25()
    {
        var clock = new FakeTimeProvider(December18);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var phone = "+380" + Random.Shared.Next(100_000_000, 999_999_999);
        var actor = new ApplicationUser { Id = Guid.NewGuid().ToString(), UserName = phone, Name = "Calendar test", PhoneNumber = phone, PhoneNormalized = phone };
        db.Users.Add(actor);
        var order = new Appointment(Guid.NewGuid(), actor.Id, December18.AddDays(-20).AddTicks(Random.Shared.Next(1, 10000000)), null, "Test", "Car", "Issue", December18.AddDays(-30));
        db.Appointments.Add(order); await db.SaveChangesAsync();
        var setting = await db.RepairCapacity.SingleAsync(); var previous = setting.Workplaces;
        var capacity = new RepairCapacityStore(db, scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock);
        var before = await capacity.OverviewAsync(Date(21), default);
        setting.Workplaces = before.Days.Max(d => d.Reserved) + 1; await db.SaveChangesAsync();
        try
        {
            var preview = await capacity.PreviewAsync(Date(21), 5, default);
            Assert.NotNull(preview); Assert.Equal(Date(25), preview.Finish); Assert.True(preview.Fits);
            var version = await VersionAsync(order.Id);
            Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ScheduleAsync(order.Id, version, actor.Id, new(Date(21), 5, 100, true), default), clock));
            var stored = await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == order.Id);
            Assert.Equal(Date(21), RepairCapacityStore.LocalDate(stored.PlannedStartUtc));
            Assert.Equal(Date(25), RepairCapacityStore.LocalDate(stored.EstimatedFinishUtc));
            var after = await capacity.OverviewAsync(Date(21), default);
            foreach (var day in Enumerable.Range(21, 5))
                Assert.Equal(before.Days.Single(d => d.Date == Date(day)).Reserved + 1, after.Days.Single(d => d.Date == Date(day)).Reserved);
            Assert.Equal(before.Days.Single(d => d.Date == Date(26)).Reserved, after.Days.Single(d => d.Date == Date(26)).Reserved);
        }
        finally { setting.Workplaces = previous; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task PauseReturnIncludesFirstDayAndRequiresExplicitReturn()
    {
        foreach (var (days, expectedFinish) in new[] { (1, Date(20)), (2, Date(21)) })
        {
            var clock = new FakeTimeProvider(December18);
            var (id, actor) = await CreateAsync(Date(20));
            var version = await VersionAsync(id);
            Assert.Equal(AdminAppointmentResult.Invalid, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 2, true, days), default), clock));
            Assert.Equal(AdminAppointmentResult.Invalid, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 2, true, 0, Date(20)), default), clock));
            Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(id, version, actor, new("Parts", 2, true, days, Date(20)), default), clock));
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var plan = await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == id);
            Assert.Equal(Date(20), RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc));
            Assert.Equal(expectedFinish, RepairCapacityStore.LocalDate(plan.ForecastFinishUtc!.Value));
            clock.SetUtcNow(December18.AddDays(2));
            version = await VersionAsync(id);
            Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.ResumeAsync(id, version, actor, default), clock));
            var resumed = await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == id);
            Assert.Equal(expectedFinish, RepairCapacityStore.LocalDate(resumed.ForecastFinishUtc!.Value));
        }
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
        var queries = new AppointmentQueries(db, planning, scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>(), clock);
        var own = await queries.GetOwnAsync(id, actor, default);
        var customerChange = Assert.Single(own!.ForecastHistory!);
        Assert.Equal(Date(20), RepairCapacityStore.LocalDate(customerChange.PreviousFinishUtc));
        Assert.Equal(Date(23), RepairCapacityStore.LocalDate(customerChange.NewFinishUtc));
        Assert.Null(await queries.GetOwnAsync(id, "another-user", default));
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
        var setting = await db.RepairCapacity.SingleAsync(); var previous = setting.Workplaces; var previousExtra = setting.AdditionalOrders;
        setting.Workplaces = await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress ||
            a.Status == AppointmentStatus.Paused && db.RepairPauses.Any(p => p.AppointmentId == a.Id && p.EndedAtUtc == null && !p.WorkplaceReleased));
        setting.AdditionalOrders = 0;
        await db.SaveChangesAsync();
        try
        {
            var overview = await new RepairPlanning(db, audit, clock).OverviewAsync(default);
            Assert.DoesNotContain(overview.Conflicts, x => x.Id == next.Id);
            var preview = await new RepairCapacityStore(db, audit, clock).PreviewAsync(Date(18), 1, default);
            Assert.NotNull(preview); Assert.False(preview.Fits);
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
        finally { setting.Workplaces = previous; setting.AdditionalOrders = previousExtra; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task ConcurrentResumeCompetesForLastFreePlace()
    {
        var clock = new FakeTimeProvider(December18);
        var first = await CreateAsync(Date(20)); var second = await CreateAsync(Date(20));
        foreach (var item in new[] { first, second })
        {
            var version = await VersionAsync(item.Id);
            Assert.Equal(AdminAppointmentResult.Success, await RunAsync(c => c.PauseAsync(item.Id, version, item.Actor, new("Parts", 2, true, ExpectedReturn: Date(20)), default), clock));
        }
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var setting = await db.RepairCapacity.SingleAsync(); var previous = setting.Workplaces; var previousExtra = setting.AdditionalOrders;
        var occupied = await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress ||
            a.Status == AppointmentStatus.Paused && db.RepairPauses.Any(p => p.AppointmentId == a.Id && p.EndedAtUtc == null && !p.WorkplaceReleased));
        setting.Workplaces = occupied + 1; setting.AdditionalOrders = 0; await db.SaveChangesAsync();
        try
        {
            var v1 = await VersionAsync(first.Id); var v2 = await VersionAsync(second.Id);
            var results = await Task.WhenAll(RunAsync(c => c.ResumeAsync(first.Id, v1, first.Actor, default), clock), RunAsync(c => c.ResumeAsync(second.Id, v2, second.Actor, default), clock));
            Assert.Single(results, x => x == AdminAppointmentResult.Success);
            Assert.Single(results, x => x == AdminAppointmentResult.Conflict);
        }
        finally { setting.Workplaces = previous; setting.AdditionalOrders = previousExtra; await db.SaveChangesAsync(); }
    }
}
