using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.Audit;
using AutoBodyService.Application.Finance;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Appointments;
using AutoBodyService.Infrastructure.Finance;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace AutoBodyService.IntegrationTests;

[Collection("PostgresIdentity")]
public sealed class RepairActualDatesPostgresTests(PostgresIdentityFixture fixture) : IAsyncLifetime
{
    private readonly List<Guid> created = [];
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var orders = await db.Appointments.Where(a => created.Contains(a.Id)).ToListAsync();
        foreach (var order in orders.Where(a => a.Status is AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused))
            order.CancelByAdmin(true, "Test cleanup");
        foreach (var pause in await db.RepairPauses.Where(p => created.Contains(p.AppointmentId) && p.EndedAtUtc == null).ToListAsync())
            pause.End(pause.ActorId, At(31));
        await db.SaveChangesAsync();
    }
    private static readonly DateTimeOffset Start = new(2032, 12, 19, 21, 59, 0, TimeSpan.Zero);
    private static DateOnly Day(int day) => new(2032, 12, day);
    private static DateTimeOffset At(int day) => new(2032, 12, day, 10, 0, 0, TimeSpan.Zero);

    private async Task<(Guid Id, string Actor)> CreateScheduledAsync()
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var phone = "+380" + Random.Shared.Next(100_000_000, 999_999_999);
        var actor = new ApplicationUser { Id = Guid.NewGuid().ToString(), Name = "Test", UserName = phone, PhoneNumber = phone, PhoneNormalized = phone };
        db.Users.Add(actor);
        var order = new Appointment(Guid.NewGuid(), actor.Id, Start.AddDays(-30).AddTicks(Random.Shared.Next(1, 10000000)), null, "Test", "Car", "Issue", Start.AddDays(-40));
        order.RecordInspection(Day(18), actor.Id, Start.AddDays(-1));
        order.SetRegistrationNumber("TEST-01");
        order.Schedule(new RepairPlan(order.Id, 12000m, RepairCapacityStore.MidnightUtc(Day(25)), RepairCapacityStore.MidnightUtc(Day(31)), Start.AddDays(-1), true), true);
        db.Appointments.Add(order);
        db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(order.Id, AppointmentStatus.AwaitingInspection, AppointmentStatus.Scheduled, actor.Id, Start.AddDays(-1)));
        await db.SaveChangesAsync();
        created.Add(order.Id);
        return (order.Id, actor.Id);
    }

    private async Task<uint> VersionAsync(Guid id)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Appointments.Where(a => a.Id == id).Select(a => EF.Property<uint>(a, "Version")).SingleAsync();
    }

    private async Task<AdminAppointmentResult> RunAsync(FakeTimeProvider clock, Func<AdminAppointmentCommands, Task<AdminAppointmentResult>> action)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>();
        var planning = new RepairPlanning(db, audit, clock);
        return await action(new AdminAppointmentCommands(new AdminAppointmentStore(db, audit, clock, planning: planning)));
    }

    private async Task<Appointment> ReadAsync(Guid id)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Appointments.AsNoTracking().Include(a => a.RepairPlan).SingleAsync(a => a.Id == id);
    }

    private async Task<AdminAppointmentResult> Transition(FakeTimeProvider clock, Guid id, string actor, AppointmentStatus target, bool payment = false, bool handover = false)
    {
        var version = await VersionAsync(id);
        return await RunAsync(clock, c => c.TransitionAsync(id, version, actor, new(target, false, payment, handover), default));
    }

    private async Task<AdminAppointmentResult> Correct(FakeTimeProvider clock, Guid id, string actor, AppointmentStatus target)
    {
        var version = await VersionAsync(id);
        return await RunAsync(clock, c => c.CorrectStatusAsync(id, version, actor, target, "Correction", true, null, default));
    }

    [PostgresFact]
    public async Task EarlyStartPauseCompletionAndCorrectionsKeepDistinctFactsAndHistory()
    {
        var clock = new FakeTimeProvider(Start); var (id, actor) = await CreateScheduledAsync();
        var before = await ReadAsync(id); Assert.Null(before.ActualRepairStartedOn); Assert.Null(before.ActualRepairFinishedOn);
        Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.InProgress));
        var started = await ReadAsync(id); Assert.Equal(Day(19), started.ActualRepairStartedOn); Assert.Equal(Day(25), RepairCapacityStore.LocalDate(started.RepairPlan!.PlannedStartUtc));
        clock.SetUtcNow(Start.AddMinutes(2)); // 00:01 in Kyiv on December 20.
        var version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(clock, c => c.PauseAsync(id, version, actor, new("Parts", 1, true, 2, Day(21)), default)));
        Assert.Equal(Day(19), (await ReadAsync(id)).ActualRepairStartedOn);
        clock.SetUtcNow(At(21)); version = await VersionAsync(id);
        Assert.Equal(AdminAppointmentResult.Success, await RunAsync(clock, c => c.ResumeAsync(id, version, actor, default)));
        Assert.Equal(Day(19), (await ReadAsync(id)).ActualRepairStartedOn);
        clock.SetUtcNow(At(22)); Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.AwaitingPayment));
        Assert.Equal(Day(22), (await ReadAsync(id)).ActualRepairFinishedOn);
        clock.SetUtcNow(At(23)); Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.Completed, true, true));
        clock.SetUtcNow(At(24)); Assert.Equal(AdminAppointmentResult.Success, await Correct(clock, id, actor, AppointmentStatus.AwaitingPayment));
        Assert.Equal(Day(22), (await ReadAsync(id)).ActualRepairFinishedOn);
        Assert.Equal(AdminAppointmentResult.Conflict, await Transition(clock, id, actor, AppointmentStatus.Completed, true, false));
        Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.Completed, true, true));
        Assert.Equal(Day(22), (await ReadAsync(id)).ActualRepairFinishedOn);
        Assert.Equal(AdminAppointmentResult.Success, await Correct(clock, id, actor, AppointmentStatus.AwaitingPayment));
        clock.SetUtcNow(At(25)); Assert.Equal(AdminAppointmentResult.Success, await Correct(clock, id, actor, AppointmentStatus.InProgress));
        var working = await ReadAsync(id); Assert.Equal(Day(19), working.ActualRepairStartedOn); Assert.Null(working.ActualRepairFinishedOn);
        clock.SetUtcNow(At(26)); Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.AwaitingPayment));
        Assert.Equal(Day(26), (await ReadAsync(id)).ActualRepairFinishedOn);
        clock.SetUtcNow(At(27)); Assert.Equal(AdminAppointmentResult.Success, await Correct(clock, id, actor, AppointmentStatus.Scheduled));
        var cleared = await ReadAsync(id); Assert.Null(cleared.ActualRepairStartedOn); Assert.Null(cleared.ActualRepairFinishedOn);
        clock.SetUtcNow(At(28)); Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.InProgress));
        var restarted = await ReadAsync(id); Assert.Equal(Day(28), restarted.ActualRepairStartedOn); Assert.Equal(Day(25), RepairCapacityStore.LocalDate(restarted.RepairPlan!.PlannedStartUtc));
        await using var scope = fixture.Factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var events = await db.AppointmentStatusEvents.AsNoTracking().Where(e => e.AppointmentId == id).ToListAsync();
        Assert.Equal(2, events.Count(e => e.ToStatus == AppointmentStatus.AwaitingPayment && !e.IsCorrection));
        Assert.Equal(4, events.Count(e => e.IsCorrection));
        Assert.Equal(2, await db.PaymentHandoverConfirmations.CountAsync(p => p.AppointmentId == id));
        var queries = new AppointmentQueries(db, new RepairPlanning(db, scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock), scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>(), clock);
        Assert.Equal(Day(28), (await queries.GetForAdminAsync(id, default))!.ActualRepairStartedOn);
        Assert.Equal(Day(28), (await queries.GetOwnAsync(id, actor, default))!.ActualRepairStartedOn);
        Assert.Null(await queries.GetOwnAsync(id, "another-user", default));
        Assert.Equal(Day(28), Assert.Single(await queries.GetMineAsync(actor, null, default)).ActualRepairStartedOn);
    }

    [PostgresFact]
    public async Task DirectCorrectionFromCompletedToWorkClearsFinishWithoutChangingStart()
    {
        var clock = new FakeTimeProvider(Start); var (id, actor) = await CreateScheduledAsync();
        Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.InProgress));
        clock.SetUtcNow(At(20)); Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.AwaitingPayment));
        clock.SetUtcNow(At(21)); Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.Completed, true, true));
        clock.SetUtcNow(At(22)); Assert.Equal(AdminAppointmentResult.Success, await Correct(clock, id, actor, AppointmentStatus.InProgress));
        var order = await ReadAsync(id); Assert.Equal(Day(19), order.ActualRepairStartedOn); Assert.Null(order.ActualRepairFinishedOn);
    }

    [PostgresFact]
    public async Task CancelAndRestoreScheduledActiveAndPausedOrdersPreserveOnlyKnownFacts()
    {
        foreach (var stage in new[] { AppointmentStatus.Scheduled, AppointmentStatus.InProgress, AppointmentStatus.Paused })
        {
            var clock = new FakeTimeProvider(Start); var (id, actor) = await CreateScheduledAsync();
            if (stage != AppointmentStatus.Scheduled) Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.InProgress));
            clock.SetUtcNow(Start.AddMinutes(2));
            if (stage == AppointmentStatus.Paused)
            {
                var v = await VersionAsync(id);
                Assert.Equal(AdminAppointmentResult.Success, await RunAsync(clock, c => c.PauseAsync(id, v, actor, new("Parts", 1, false, 2, Day(21)), default)));
            }
            var version = await VersionAsync(id);
            Assert.Equal(AdminAppointmentResult.Success, await RunAsync(clock, c => c.CancelAsync(id, version, actor, true, "Cancelled", default, workplaceReleased: true)));
            var cancelled = await ReadAsync(id);
            Assert.Equal(stage == AppointmentStatus.Scheduled ? null : Day(19), cancelled.ActualRepairStartedOn);
            Assert.Equal(stage == AppointmentStatus.Scheduled ? null : Day(20), cancelled.ActualRepairFinishedOn);
            await using (var reportScope = fixture.Factory.Services.CreateAsyncScope())
            {
                var reportDb = reportScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var report = await new FinanceReports(reportDb, reportScope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock)
                    .ReportAsync(2032, 12, new(null, null, null, null), "date", false, 1, 100, default);
                Assert.DoesNotContain(report.Orders, o => o.Id == id);
            }
            Assert.Equal(AdminAppointmentResult.Success, await Correct(clock, id, actor, stage));
            var restored = await ReadAsync(id);
            Assert.Equal(stage == AppointmentStatus.Scheduled ? null : Day(19), restored.ActualRepairStartedOn); Assert.Null(restored.ActualRepairFinishedOn);
            await using var scope = fixture.Factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var events = await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id).ToListAsync();
            Assert.Contains(events, e => e.ToStatus == AppointmentStatus.Cancelled && e.FromStatus == stage);
            Assert.Contains(events, e => e.IsCorrection && e.FromStatus == AppointmentStatus.Cancelled && e.ToStatus == stage);
        }
    }

    [PostgresFact]
    public async Task PaidTerminationFromActiveAndPauseReportsOnlyConfirmedAmount()
    {
        foreach (var paused in new[] { false, true })
        {
            var clock = new FakeTimeProvider(Start); var (id, actor) = await CreateScheduledAsync();
            Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.InProgress));
            clock.SetUtcNow(Start.AddMinutes(2));
            if (paused)
            {
                var v = await VersionAsync(id);
                Assert.Equal(AdminAppointmentResult.Success, await RunAsync(clock, c => c.PauseAsync(id, v, actor, new("Parts", 1, false, 2, Day(21)), default)));
            }
            await using var scope = fixture.Factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reports = new FinanceReports(db, scope.ServiceProvider.GetRequiredService<IAdminAuditWriter>(), clock);
            var before = await reports.ReportAsync(2032, 12, new(null, null, null, null), "date", false, 1, 100, default);
            var version = await VersionAsync(id);
            Assert.Equal(AdminAppointmentResult.Success, await RunAsync(clock, c => c.TerminateAsync(id, version, actor, 3000m, "Agreed", true, default)));
            var ended = await ReadAsync(id); Assert.True(ended.RepairTerminated); Assert.Equal(Day(19), ended.ActualRepairStartedOn); Assert.Equal(Day(20), ended.ActualRepairFinishedOn); Assert.Equal(3000m, ended.RepairPlan!.AgreedPrice);
            var interim = await reports.ReportAsync(2032, 12, new(null, null, null, null), "date", false, 1, 100, default);
            Assert.Equal(before.CompletedCount, interim.CompletedCount); Assert.Equal(before.Revenue, interim.Revenue);
            clock.SetUtcNow(At(22)); Assert.Equal(AdminAppointmentResult.Conflict, await Transition(clock, id, actor, AppointmentStatus.Completed, true, false));
            Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.Completed, true, true));
            Assert.Equal(Day(20), (await ReadAsync(id)).ActualRepairFinishedOn);
            var after = await reports.ReportAsync(2032, 12, new(null, null, null, null), "date", false, 1, 100, default);
            Assert.Equal(before.CompletedCount + 1, after.CompletedCount); Assert.Equal(before.Revenue + 3000m, after.Revenue);
            Assert.Single(after.Orders, x => x.Id == id && x.Amount == 3000m);
            clock.SetUtcNow(At(23)); Assert.Equal(AdminAppointmentResult.Success, await Correct(clock, id, actor, AppointmentStatus.AwaitingPayment));
            var reversed = await ReadAsync(id); Assert.True(reversed.RepairTerminated); Assert.Equal(Day(20), reversed.ActualRepairFinishedOn);
            var removed = await reports.ReportAsync(2032, 12, new(null, null, null, null), "date", false, 1, 100, default);
            Assert.Equal(before.CompletedCount, removed.CompletedCount); Assert.Equal(before.Revenue, removed.Revenue);
            Assert.Equal(AdminAppointmentResult.Conflict, await Transition(clock, id, actor, AppointmentStatus.Completed, false, true));
            clock.SetUtcNow(At(24)); Assert.Equal(AdminAppointmentResult.Success, await Transition(clock, id, actor, AppointmentStatus.Completed, true, true));
            Assert.Equal(Day(20), (await ReadAsync(id)).ActualRepairFinishedOn);
            var repeated = await reports.ReportAsync(2032, 12, new(null, null, null, null), "date", false, 1, 100, default);
            Assert.Equal(before.CompletedCount + 1, repeated.CompletedCount); Assert.Equal(before.Revenue + 3000m, repeated.Revenue);
            Assert.Equal(2, await db.PaymentHandoverConfirmations.CountAsync(p => p.AppointmentId == id));
            Assert.Single(await db.RepairPriceChanges.Where(c => c.AppointmentId == id && c.OldPrice == 12000m && c.NewPrice == 3000m).ToListAsync());
        }
    }

    [PostgresFact]
    public async Task ConcurrentStartsRecordOneKyivDateAndOneHistoryEvent()
    {
        var clock = new FakeTimeProvider(Start.AddMinutes(2)); var (id, actor) = await CreateScheduledAsync(); var version = await VersionAsync(id);
        var results = await Task.WhenAll(
            RunAsync(clock, c => c.TransitionAsync(id, version, actor, new(AppointmentStatus.InProgress, false, false, false), default)),
            RunAsync(clock, c => c.TransitionAsync(id, version, actor, new(AppointmentStatus.InProgress, false, false, false), default)));
        Assert.Single(results, r => r == AdminAppointmentResult.Success); Assert.Single(results, r => r == AdminAppointmentResult.Conflict);
        Assert.Equal(Day(20), (await ReadAsync(id)).ActualRepairStartedOn);
        await using var scope = fixture.Factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id && e.FromStatus == AppointmentStatus.Scheduled && e.ToStatus == AppointmentStatus.InProgress).ToListAsync());
    }
}
