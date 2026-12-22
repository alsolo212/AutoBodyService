using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.Audit;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Appointments;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace AutoBodyService.IntegrationTests;

[Collection("PostgresIdentity")]
public sealed class RepairEarlyOffersPostgresTests(PostgresIdentityFixture fixture)
{
    private static readonly DateOnly Today = new(2090, 1, 1);
    private static readonly DateTimeOffset Now = new(2090, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static DateOnly Day(int days) => Today.AddDays(days);
    private static DateTimeOffset At(int days) => RepairCapacityStore.MidnightUtc(Day(days));

    private async Task Run(Func<ApplicationDbContext, string, FakeTimeProvider, Task> test)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var oldCapacity = capacity.Workplaces; var oldBuffer = capacity.PauseBufferDays;
        var phone = "+380" + Random.Shared.Next(100_000_000, 999_999_999);
        var actor = new ApplicationUser { Id = Guid.NewGuid().ToString(), UserName = phone, Name = "Test", PhoneNumber = phone, PhoneNormalized = phone };
        db.Users.Add(actor);
        // This collection is serialized; temporarily hide other tests' active repairs in the verified disposable database.
        var existing = await db.Appointments.AsNoTracking().Where(a => a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.InProgress || a.Status == AppointmentStatus.Paused)
            .Select(a => new { a.Id, a.Status }).ToArrayAsync();
        var existingIds = existing.Select(x => x.Id).ToArray();
        await db.Appointments.Where(a => existingIds.Contains(a.Id)).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, AppointmentStatus.Cancelled));
        capacity.Workplaces = 1; capacity.PauseBufferDays = 2; await db.SaveChangesAsync();
        try { await test(db, actor.Id, new FakeTimeProvider(Now)); }
        finally
        {
            db.ChangeTracker.Clear();
            var orders = await db.Appointments.Where(a => a.UserId == actor.Id).ToListAsync();
            foreach (var order in orders.Where(a => a.Status is AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused)) order.CancelByAdmin(true, "Test cleanup");
            foreach (var pause in await db.RepairPauses.Where(p => p.ActorId == actor.Id && p.EndedAtUtc == null).ToListAsync()) pause.End(actor.Id, Now.AddMinutes(1));
            capacity = await db.RepairCapacity.SingleAsync(); capacity.Workplaces = oldCapacity; capacity.PauseBufferDays = oldBuffer;
            await db.SaveChangesAsync();
            foreach (var group in existing.GroupBy(x => x.Status))
            {
                var ids = group.Select(x => x.Id).ToArray();
                await db.Appointments.Where(a => ids.Contains(a.Id)).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, group.Key));
            }
        }
    }

    private static Appointment Order(string actor, int start, int duration, bool paused = false)
    {
        var id = Guid.NewGuid();
        var created = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var order = new Appointment(id, actor, created.AddTicks(Random.Shared.Next(1, 10000000)), null, "Test", "Car", "Issue", created);
        order.Schedule(new RepairPlan(id, 100m, At(start), At(start + duration), Now.AddDays(-1), true), true);
        if (paused) { order.StartRepair(); order.PauseRepair(); order.RepairPlan!.SetForecast(At(15)); }
        return order;
    }

    private static RepairPause Pause(Appointment order, string actor)
    {
        var pause = new RepairPause(order.Id, "Parts", 10, true, Today, actor, Now); pause.SetRemainingWorkDays(5); return pause;
    }
    private static RepairPlanning Planning(ApplicationDbContext db, FakeTimeProvider clock) => new(db, new AutoBodyService.Infrastructure.Audit.AdminAuditWriter(db, clock), clock);

    [PostgresFact]
    public Task DismissedEarlyOfferIsSharedAndReappearsForChangedWindow() => Run(async (db, actor, clock) =>
    {
        var first = Order(actor, 10, 0); var second = Order(actor, 20, 0);
        db.Appointments.AddRange(first, second); await db.SaveChangesAsync();
        var planning = Planning(db, clock);
        var before = await planning.OverviewAsync(default);
        Assert.Contains(before.EarlyOpportunities, x => x.Id == first.Id);
        Assert.Contains(before.EarlyOpportunities, x => x.Id == second.Id);
        var offer = before.EarlyOpportunities.Single(x => x.Id == first.Id);
        Assert.Equal(AdminAppointmentResult.Success, await planning.DismissOfferAsync(first.Id, offer.Version, null, offer.AlternativeStart!.Value, null, null, actor, default));
        Assert.Equal(AdminAppointmentResult.Success, await planning.DismissOfferAsync(first.Id, offer.Version, null, offer.AlternativeStart!.Value, null, null, actor, default));
        Assert.Equal(1, await db.RepairOfferDismissals.CountAsync(x => x.AppointmentId == first.Id));
        Assert.DoesNotContain((await Planning(db, clock).OverviewAsync(default)).EarlyOpportunities, x => x.Id == first.Id);
        Assert.Contains((await Planning(db, clock).OverviewAsync(default)).EarlyOpportunities, x => x.Id == second.Id);
        var blocker = Order(actor, 0, 0); blocker.StartRepair(); db.Appointments.Add(blocker); await db.SaveChangesAsync();
        var changed = (await planning.OverviewAsync(default)).EarlyOpportunities.Single(x => x.Id == first.Id);
        Assert.NotEqual(offer.AlternativeStart, changed.AlternativeStart);
        Assert.False(await db.RepairOfferDeclines.AnyAsync(x => x.AppointmentId == first.Id || x.AppointmentId == second.Id));
    });

    [PostgresFact]
    public Task CompetingEarlyOffersAreRecheckedAfterOneIsAccepted() => Run(async (db, actor, clock) =>
    {
        var first = Order(actor, 10, 0); var second = Order(actor, 20, 0);
        db.Appointments.AddRange(first, second); await db.SaveChangesAsync();
        var planning = Planning(db, clock); var offers = (await planning.OverviewAsync(default)).EarlyOpportunities;
        var one = offers.Single(x => x.Id == first.Id); var two = offers.Single(x => x.Id == second.Id);
        Assert.Equal(one.AlternativeStart, two.AlternativeStart);
        var commands = new AdminAppointmentCommands(new AdminAppointmentStore(db, new AutoBodyService.Infrastructure.Audit.AdminAuditWriter(db, clock), clock, planning: planning));
        Assert.Equal(AdminAppointmentResult.Success, await commands.AcceptEarlierAsync(one.Id, one.Version, actor, null, one.AlternativeStart!.Value, null, null, default));
        Assert.Equal(AdminAppointmentResult.Conflict, await commands.AcceptEarlierAsync(two.Id, two.Version, actor, null, two.AlternativeStart!.Value, null, null, default));
    });

    [PostgresFact]
    public Task DismissingPauseOfferShowsAnotherCandidateWithoutRecordingDecline() => Run(async (db, actor, clock) =>
    {
        var paused = Order(actor, -2, 5, true); var pause = Pause(paused, actor);
        var first = Order(actor, 12, 7); var second = Order(actor, 13, 7);
        db.Appointments.AddRange(paused, first, second); db.RepairPauses.Add(pause); await db.SaveChangesAsync();
        var planning = Planning(db, clock); var initial = (await planning.PauseOfferAsync(pause.Id, default))!;
        var candidate = Assert.IsType<RepairPlanningOrder>(initial.Candidate);
        Assert.Equal(AdminAppointmentResult.Success, await planning.DismissOfferAsync(candidate.Id, candidate.Version, pause.Id,
            candidate.AlternativeStart!.Value, initial.ExpectedReturn, initial.BufferDays, actor, default));
        var next = (await planning.PauseOfferAsync(pause.Id, default))!.Candidate;
        Assert.NotNull(next); Assert.NotEqual(candidate.Id, next.Id);
        Assert.False(await db.RepairOfferDeclines.AnyAsync(x => x.PauseId == pause.Id));
    });

    [PostgresFact]
    public Task QueueReserveAndStaleConfirmationUseOneCalculation() => Run(async (db, actor, clock) =>
    {
        var paused = Order(actor, -2, 5, true); var pause = Pause(paused, actor);
        var long1 = Order(actor, 10, 14); var long2 = Order(actor, 11, 10); var candidate = Order(actor, 12, 7);
        db.Appointments.AddRange(paused, long1, long2, candidate); db.RepairPauses.Add(pause); await db.SaveChangesAsync();
        var planning = Planning(db, clock);
        var overview = await planning.OverviewAsync(default); var offer = Assert.Single(overview.PauseOffers, o => o.PauseId == pause.Id);
        Assert.Equal(candidate.Id, offer.Candidate!.Id); Assert.Equal(Day(0), offer.Candidate.AlternativeStart); Assert.Equal(Day(7), offer.Candidate.AlternativeFinish);
        Assert.NotEqual(candidate.Id, overview.EarlyOpportunity?.Id);
        Assert.Equal(offer, await planning.PauseOfferAsync(pause.Id, default));
        Assert.True(await planning.SetPauseBufferAsync(4, actor, default));
        var audit = new AutoBodyService.Infrastructure.Audit.AdminAuditWriter(db, clock);
        var commands = new AdminAppointmentCommands(new AdminAppointmentStore(db, audit, clock, planning: planning));
        Assert.Equal(AdminAppointmentResult.Conflict, await commands.AcceptEarlierAsync(candidate.Id, offer.Candidate.Version, actor, pause.Id, Day(0), 2, Day(10), default));
        Assert.Null((await planning.PauseOfferAsync(pause.Id, default))!.Candidate);
        Assert.True(await planning.SetPauseBufferAsync(2, actor, default));
        pause.ChangeExpectedReturn(Day(11)); await db.SaveChangesAsync();
        Assert.Equal(AdminAppointmentResult.Conflict, await commands.AcceptEarlierAsync(candidate.Id, offer.Candidate.Version, actor, pause.Id, Day(0), 2, Day(10), default));
        pause.ChangeExpectedReturn(Day(10)); await db.SaveChangesAsync();
        Assert.Equal(AdminAppointmentResult.Success, await planning.DeclinePauseOfferAsync(pause.Id, candidate.Id, actor, default));
        Assert.Null((await planning.PauseOfferAsync(pause.Id, default))!.Candidate);
        Assert.Equal(Day(12), RepairCapacityStore.LocalDate((await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == candidate.Id)).PlannedStartUtc));
        Assert.False(await planning.SetPauseBufferAsync(16, actor, default));
        Assert.False(await planning.SetPauseBufferAsync(0, actor, default));
    });

    [PostgresFact]
    public Task ReserveBoundariesAndReturnDayAreInclusive() => Run(async (db, actor, clock) =>
    {
        clock = new FakeTimeProvider(new DateTimeOffset(2089, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var paused = Order(actor, -14, 5, true);
        var pause = new RepairPause(paused.Id, "Parts", 10, true, new DateOnly(2089, 12, 20), actor, clock.GetUtcNow()); pause.SetRemainingWorkDays(5);
        var nine = Order(actor, 10, 8);
        db.Appointments.AddRange(paused, nine); db.RepairPauses.Add(pause); await db.SaveChangesAsync();
        var planning = Planning(db, clock);
        var offer = await planning.PauseOfferAsync(pause.Id, default);
        Assert.Equal(nine.Id, offer!.Candidate!.Id);
        Assert.Equal(new DateOnly(2089, 12, 20), offer.Candidate.AlternativeStart);
        Assert.Equal(new DateOnly(2089, 12, 28), offer.Candidate.AlternativeFinish);
        nine.CancelByAdmin(true, "Test"); var ten = Order(actor, 11, 9); db.Appointments.Add(ten); await db.SaveChangesAsync();
        Assert.Null((await planning.PauseOfferAsync(pause.Id, default))!.Candidate);
        Assert.True(await planning.SetPauseBufferAsync(1, actor, default));
        offer = await planning.PauseOfferAsync(pause.Id, default);
        Assert.Equal(ten.Id, offer!.Candidate!.Id);
        Assert.Equal(new DateOnly(2089, 12, 29), offer.Candidate.AlternativeFinish);
        Assert.True(await planning.SetPauseBufferAsync(15, actor, default));
        Assert.Null((await planning.PauseOfferAsync(pause.Id, default))!.Candidate);
    });

    [PostgresFact]
    public Task FutureWindowAndConcurrentConfirmationsAreRechecked() => Run(async (db, actor, clock) =>
    {
        var blocker = Order(actor, 0, 3); blocker.StartRepair();
        var removed = Order(actor, 4, 6); var candidate = Order(actor, 20, 2); db.Appointments.AddRange(blocker, removed, candidate); await db.SaveChangesAsync();
        var planning = Planning(db, clock);
        Assert.Equal(Day(11), (await planning.OverviewAsync(default)).EarlyOpportunity!.AlternativeStart);
        removed.CancelByAdmin(true, "Test cancellation"); await db.SaveChangesAsync();
        var early = (await planning.OverviewAsync(default)).EarlyOpportunity!;
        Assert.Equal(candidate.Id, early.Id); Assert.Equal(Day(4), early.AlternativeStart);
        Assert.True(await planning.SetPauseBufferAsync(15, actor, default));
        Assert.Equal(early, (await planning.OverviewAsync(default)).EarlyOpportunity);
        var version = early.Version;
        async Task<AdminAppointmentResult> Accept()
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var ownDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var ownPlanning = Planning(ownDb, clock);
            var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
            return await new AdminAppointmentCommands(new AdminAppointmentStore(ownDb, audit, clock, planning: ownPlanning))
                .AcceptEarlierAsync(candidate.Id, version, actor, null, Day(4), null, null, default);
        }
        var results = await Task.WhenAll(Accept(), Accept());
        Assert.Single(results, r => r == AdminAppointmentResult.Success); Assert.Single(results, r => r == AdminAppointmentResult.Conflict);
        Assert.Equal(Day(4), RepairCapacityStore.LocalDate((await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == candidate.Id)).PlannedStartUtc));
        blocker.CancelByAdmin(true, "Workplace released"); await db.SaveChangesAsync();
        var todayOffer = (await planning.OverviewAsync(default)).EarlyOpportunity;
        Assert.Equal(candidate.Id, todayOffer!.Id); Assert.Equal(Today, todayOffer.AlternativeStart);
    });
    [PostgresFact]
    public Task DifferentPauseOffersCompeteForTheLastWorkplace() => Run(async (db, actor, clock) =>
    {
        var running = Order(actor, 0, 20); running.StartRepair();
        var paused1 = Order(actor, -2, 5, true); var pause1 = Pause(paused1, actor);
        var paused2 = Order(actor, -3, 6, true); var pause2 = Pause(paused2, actor);
        var first = Order(actor, 12, 8); var second = Order(actor, 13, 8);
        db.Appointments.AddRange(running, paused1, paused2, first, second); db.RepairPauses.AddRange(pause1, pause2);
        var settings = await db.RepairCapacity.SingleAsync(); settings.Workplaces++; await db.SaveChangesAsync();
        var planning = Planning(db, clock); var overview = await planning.OverviewAsync(default);
        var offers = overview.PauseOffers.Where(x => x.PauseId == pause1.Id || x.PauseId == pause2.Id).ToArray();
        Assert.Equal(2, offers.Length); Assert.All(offers, o => Assert.NotNull(o.Candidate));
        Assert.NotEqual(offers[0].Candidate!.Id, offers[1].Candidate!.Id);
        async Task<AdminAppointmentResult> Accept(RepairPauseOffer offer)
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var ownDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var ownPlanning = Planning(ownDb, clock);
            var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
            return await new AdminAppointmentCommands(new AdminAppointmentStore(ownDb, audit, clock, planning: ownPlanning))
                .AcceptEarlierAsync(offer.Candidate!.Id, offer.Candidate.Version, actor, offer.PauseId, offer.Candidate.AlternativeStart!.Value, offer.BufferDays, offer.ExpectedReturn, default);
        }
        var results = await Task.WhenAll(offers.Select(Accept));
        Assert.Single(results, r => r == AdminAppointmentResult.Success); Assert.Single(results, r => r == AdminAppointmentResult.Conflict);
        Assert.Single(await db.RepairRescheduleEvents.AsNoTracking().Where(e => e.AppointmentId == first.Id || e.AppointmentId == second.Id).ToListAsync());
    });

    [PostgresFact]
    public Task OneDayRepairCanBeOfferedAndConfirmedEarly() => Run(async (db, actor, clock) =>
    {
        var candidate = Order(actor, 10, 0); db.Appointments.Add(candidate); await db.SaveChangesAsync();
        var planning = Planning(db, clock);
        var offer = (await planning.OverviewAsync(default)).EarlyOpportunity;
        Assert.NotNull(offer); Assert.Equal(candidate.Id, offer.Id);
        Assert.Equal(Today, offer.AlternativeStart); Assert.Equal(Today, offer.AlternativeFinish);
        var audit = new AutoBodyService.Infrastructure.Audit.AdminAuditWriter(db, clock);
        var commands = new AdminAppointmentCommands(new AdminAppointmentStore(db, audit, clock, planning: planning));
        Assert.Equal(AdminAppointmentResult.Success, await commands.AcceptEarlierAsync(candidate.Id, offer.Version, actor, null, Today, null, null, default));
        var plan = await db.Set<RepairPlan>().AsNoTracking().SingleAsync(p => p.AppointmentId == candidate.Id);
        Assert.Equal(Today, RepairCapacityStore.LocalDate(plan.PlannedStartUtc));
        Assert.Equal(Today, RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc));
    });

    [PostgresFact]
    public Task IndependentlyAvailableRepairIsOfferedOnlyInOrdinaryGroup() => Run(async (db, actor, clock) =>
    {
        var paused = Order(actor, -2, 5, true); var pause = Pause(paused, actor); var candidate = Order(actor, 12, 8);
        db.Appointments.AddRange(paused, candidate); db.RepairPauses.Add(pause);
        var settings = await db.RepairCapacity.SingleAsync(); settings.Workplaces = 2; await db.SaveChangesAsync();
        var planning = Planning(db, clock); var overview = await planning.OverviewAsync(default);
        Assert.Equal(candidate.Id, overview.EarlyOpportunity!.Id);
        Assert.Null(Assert.Single(overview.PauseOffers, o => o.PauseId == pause.Id).Candidate);
        Assert.Null((await planning.PauseOfferAsync(pause.Id, default))!.Candidate);
        Assert.True(await planning.SetPauseBufferAsync(15, actor, default));
        Assert.Equal(overview.EarlyOpportunity, (await planning.OverviewAsync(default)).EarlyOpportunity);
    });

}
