using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.Notifications;
using AutoBodyService.Infrastructure.Notifications;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Appointments;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AutoBodyService.IntegrationTests;

[Collection("PostgresIdentity")]
public sealed class CancelAppointmentPostgresTests(PostgresIdentityFixture fixture) : IDisposable
{
    private readonly WebApplicationFactory<Program> factory = fixture.Factory.WithWebHostBuilder(_ => { });
    private const string Password = "Example-password-123!";
    private static readonly DateTimeOffset BaseTime = FutureSlot();
    private static DateTimeOffset FutureSlot() { var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"); var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime); var day = new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(23); var local = day.ToDateTime(new TimeOnly(9, 0)); return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime(); }
    public void Dispose() => factory.Dispose();
    private HttpClient Client() => factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
    private async Task<(string Id, string Phone)> User(string role)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var phone = "+380" + RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        var user = new ApplicationUser { Name = "Test", PhoneNormalized = phone, PhoneNumber = phone, UserName = phone };
        Assert.True((await manager.CreateAsync(user, Password)).Succeeded);
        Assert.True((await manager.AddToRoleAsync(user, role)).Succeeded);
        return (user.Id, phone);
    }
    private static async Task Token(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/antiforgery");
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), s => s.StartsWith("XSRF-TOKEN="));
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        client.DefaultRequestHeaders.Add("RequestVerificationToken", Uri.UnescapeDataString(cookie.Split(';')[0]["XSRF-TOKEN=".Length..]));
    }
    private async Task<HttpClient> Login(string phone)
    {
        var client = Client(); await Token(client);
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { phone, password = Password });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode); await Token(client); return client;
    }
    private async Task<Guid> Add(string owner, DateTimeOffset start, AppointmentStatus status = AppointmentStatus.AwaitingInspection)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var appointment = new Appointment(Guid.NewGuid(), owner, start, "1HGCM82633A123456", "Test", "Model", "Issue", start.AddDays(-2));
        db.Appointments.Add(appointment); db.Entry(appointment).Property(a => a.Status).CurrentValue = status;
        await db.SaveChangesAsync(); return appointment.Id;
    }
    private static string Url(Guid id) => $"/api/appointments/{id}/cancel";

    [PostgresFact]
    public async Task CancellationPersistsHistoryNotificationsAndReleasesSlotForBooking()
    {
        var owner = await User(ApplicationRoles.User); var admin = await User(ApplicationRoles.Admin); var super = await User(ApplicationRoles.SuperAdmin);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(BaseTime, zone).DateTime);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var schedules = scope.ServiceProvider.GetRequiredService<IInspectionScheduleService>(); var state = await schedules.GetAsync(default);
            Assert.Equal(ScheduleUpdateResult.Success, await schedules.UpdateAsync(state.Version, [new(date.DayOfWeek, new TimeOnly(9, 0), new TimeOnly(10, 0))], default));
        }
        var id = await Add(owner.Id, BaseTime);
        using var client = await Login(owner.Phone);
        var before = await client.GetFromJsonAsync<SlotsResponse>($"/api/inspection-slots?date={date:yyyy-MM-dd}");
        Assert.DoesNotContain(before!.Slots, slot => slot.StartUtc == BaseTime);
        using var response = await client.PostAsync(Url(id), null); Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using var again = await client.PostAsync(Url(id), null); Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var after = await client.GetFromJsonAsync<SlotsResponse>($"/api/inspection-slots?date={date:yyyy-MM-dd}");
        Assert.Contains(after!.Slots, slot => slot.StartUtc == BaseTime);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(AppointmentStatus.Cancelled, (await db.Appointments.SingleAsync(a => a.Id == id)).Status);
            var events = await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id).ToListAsync();
            Assert.Equal(2, events.Count); var cancel = Assert.Single(events, e => e.ToStatus == AppointmentStatus.Cancelled);
            Assert.Equal(AppointmentStatus.AwaitingInspection, cancel.FromStatus); Assert.Equal(owner.Id, cancel.ActorId); Assert.Null(cancel.Reason);
            var notifications = await db.Notifications.Where(n => n.AppointmentId == id).ToListAsync();
            Assert.Contains(notifications, n => n.RecipientId == owner.Id && n.Type == "AppointmentCancelled");
            Assert.Contains(notifications, n => n.RecipientId == admin.Id && n.Type == "AdminAppointmentCancelled");
            Assert.Contains(notifications, n => n.RecipientId == super.Id && n.Type == "AdminAppointmentCancelled");
            Assert.All(notifications, n => Assert.Equal(n.Type == "AppointmentCancelled" ? NotificationAudience.Personal : NotificationAudience.Administrator, n.Audience));
            Assert.Equal(notifications.Count, notifications.Select(n => n.EventKey).Distinct().Count());
        }
        using var booking = await client.PostAsJsonAsync("/api/appointments", new { inspectionStartUtc = BaseTime, vin = "1HGCM82633A123456", make = "Test", model = "Model", problemDescription = "Issue" });
        Assert.Equal(HttpStatusCode.Created, booking.StatusCode);
        await using var verifyScope = factory.Services.CreateAsyncScope();
        Assert.Equal(2, await verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Appointments.CountAsync(a => a.InspectionStartUtc == BaseTime));
    }
    [PostgresFact]
    public async Task RestoredOwnerCancellationPreservesEachEventAndRollsBackFailures()
    {
        var admin = await User(ApplicationRoles.SuperAdmin);
        using var actor = await Login(admin.Phone);
        await using var scheduleScope = factory.Services.CreateAsyncScope();
        var schedules = scheduleScope.ServiceProvider.GetRequiredService<IInspectionScheduleService>();
        var previousSchedule = await schedules.GetAsync(default);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var date = new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(15);
        Assert.Equal(ScheduleUpdateResult.Success, await schedules.UpdateAsync(previousSchedule.Version, [new(date.DayOfWeek, new(9, 0), new(14, 0))], default));
        try
        {
            foreach (var role in new[] { ApplicationRoles.User, ApplicationRoles.Admin, ApplicationRoles.SuperAdmin })
            {
                var owner = await User(role);
                using var customer = await Login(owner.Phone);
                using var concurrent = await Login(owner.Phone);
                var slots = await customer.GetFromJsonAsync<SlotsResponse>($"/api/inspection-slots?date={date:yyyy-MM-dd}");
                var slot = slots!.Slots.First().StartUtc;
                using var booked = await customer.PostAsJsonAsync("/api/appointments", new { inspectionStartUtc = slot, make = "Test", model = "Model", problemDescription = "Issue" });
                Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
                var id = (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

                using var first = await customer.PostAsync(Url(id), null);
                Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
                using var repeated = await customer.PostAsync(Url(id), null);
                Assert.Equal(HttpStatusCode.Conflict, repeated.StatusCode);
                var conflict = await repeated.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Contains("Час огляду настав або статус запису змінився", conflict.GetProperty("title").GetString());
                await using var scope = factory.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var firstNoticeIds = await db.Notifications.AsNoTracking().Where(n => n.AppointmentId == id &&
                    (n.Type == "AppointmentCancelled" || n.Type == "AdminAppointmentCancelled")).Select(n => n.Id).ToListAsync();
                Assert.NotEmpty(firstNoticeIds);
                var originalReminders = await db.ScheduledReminders.AsNoTracking().Where(r => r.AppointmentId == id).ToListAsync();
                Assert.Equal(3, originalReminders.Count);
                Assert.All(originalReminders, r => { Assert.Equal("SkippedCancelled", r.Outcome); Assert.NotNull(r.ProcessedAtUtc); });
                var detail = await actor.GetFromJsonAsync<JsonElement>($"/api/appointments/{id}");
                using var restored = await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/correct-status", new {
                    version = detail.GetProperty("version").GetUInt32(), target = "AwaitingInspection", reason = "Mistake", confirmed = true, inspectionStartUtc = slot
                });
                Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);
                var remindersAfterRestore = await db.ScheduledReminders.AsNoTracking().Where(r => r.AppointmentId == id).ToListAsync();
                Assert.Equal(6, remindersAfterRestore.Count);
                Assert.Equal(3, remindersAfterRestore.Count(r => r.ProcessedAtUtc == null));
                Assert.Equal(3, remindersAfterRestore.Count(r => r.Outcome == "SkippedCancelled"));
                Assert.Equal(6, remindersAfterRestore.Select(r => r.EventKey).Distinct().Count());

                if (role == ApplicationRoles.User)
                {
                    await db.Database.ExecuteSqlRawAsync("""
                        CREATE FUNCTION repeat_cancel_test_reject() RETURNS trigger LANGUAGE plpgsql AS $$
                        BEGIN IF NEW."Type" = 'AppointmentCancelled' AND EXISTS
                          (SELECT 1 FROM "Notifications" WHERE "AppointmentId" = NEW."AppointmentId" AND "Type" = 'AppointmentCancelled')
                          THEN RAISE EXCEPTION 'simulated failure'; END IF; RETURN NEW; END $$;
                        CREATE TRIGGER repeat_cancel_test_reject_trigger BEFORE INSERT ON "Notifications" FOR EACH ROW EXECUTE FUNCTION repeat_cancel_test_reject();
                        """);
                    try
                    {
                        var beforeEvents = await db.AppointmentStatusEvents.CountAsync(e => e.AppointmentId == id);
                        var beforeNotifications = await db.Notifications.CountAsync(n => n.AppointmentId == id);
                        using var failed = await customer.PostAsync(Url(id), null);
                        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
                        Assert.Equal(AppointmentStatus.AwaitingInspection, (await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).Status);
                        Assert.Equal(beforeEvents, await db.AppointmentStatusEvents.CountAsync(e => e.AppointmentId == id));
                        Assert.Equal(beforeNotifications, await db.Notifications.CountAsync(n => n.AppointmentId == id));
                        Assert.Equal(3, await db.ScheduledReminders.CountAsync(r => r.AppointmentId == id && r.ProcessedAtUtc == null));
                    }
                    finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER repeat_cancel_test_reject_trigger ON \"Notifications\"; DROP FUNCTION repeat_cancel_test_reject();"); }
                }
                var results = await Task.WhenAll(customer.PostAsync(Url(id), null), concurrent.PostAsync(Url(id), null));
                Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict }.Order(), results.Select(r => r.StatusCode).Order());
                foreach (var result in results) result.Dispose();
                Assert.Equal(AppointmentStatus.Cancelled, (await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).Status);
                var events = await db.AppointmentStatusEvents.AsNoTracking().Where(e => e.AppointmentId == id).ToListAsync();
                Assert.Equal(4, events.Count);
                var cancellations = events.Where(e => e.ToStatus == AppointmentStatus.Cancelled).ToList();
                Assert.Equal(2, cancellations.Count);
                Assert.All(cancellations, e => { Assert.Equal(owner.Id, e.ActorId); Assert.Equal(AppointmentStatus.AwaitingInspection, e.FromStatus); });
                Assert.Single(events, e => e.IsCorrection && e.FromStatus == AppointmentStatus.Cancelled && e.ToStatus == AppointmentStatus.AwaitingInspection);
                var notices = await db.Notifications.AsNoTracking().Where(n => n.AppointmentId == id && (n.Type == "AppointmentCancelled" || n.Type == "AdminAppointmentCancelled")).ToListAsync();
                Assert.Equal(2, notices.Count(n => n.RecipientId == owner.Id && n.Type == "AppointmentCancelled"));
                Assert.Equal(2, notices.Count(n => n.RecipientId == admin.Id && n.Type == "AdminAppointmentCancelled"));
                Assert.Equal(notices.Count, notices.Select(n => n.EventKey).Distinct().Count());
                Assert.All(firstNoticeIds, firstId => Assert.Contains(notices, n => n.Id == firstId));
                foreach (var e in cancellations)
                {
                    Assert.Contains(notices, n => n.RecipientId == owner.Id && n.Type == "AppointmentCancelled" && n.EventKey == $"status:{e.Id}:AppointmentCancelled:{owner.Id}");
                    Assert.Contains(notices, n => n.RecipientId == admin.Id && n.Type == "AdminAppointmentCancelled" && n.EventKey == $"status:{e.Id}:AdminAppointmentCancelled:{admin.Id}");
                }
                var allReminders = await db.ScheduledReminders.AsNoTracking().Where(r => r.AppointmentId == id).ToListAsync();
                Assert.Equal(6, allReminders.Count);
                Assert.All(originalReminders, original => Assert.Contains(allReminders, r => r.Id == original.Id && r.ProcessedAtUtc == original.ProcessedAtUtc));
                Assert.All(allReminders, r => { Assert.Equal("SkippedCancelled", r.Outcome); Assert.NotNull(r.ProcessedAtUtc); });
            }
        }
        finally { var current = await schedules.GetAsync(default); await schedules.UpdateAsync(current.Version, previousSchedule.Intervals, default); }
    }

    [PostgresFact]
    public async Task RestoredRemindersDeliverOnceAndSecondCancellationSkipsFutureJobs()
    {
        var owner = await User(ApplicationRoles.User); var admin = await User(ApplicationRoles.Admin);
        using var customer = await Login(owner.Phone); using var actor = await Login(admin.Phone);
        await using var scheduleScope = factory.Services.CreateAsyncScope();
        var schedules = scheduleScope.ServiceProvider.GetRequiredService<IInspectionScheduleService>();
        var oldSchedule = await schedules.GetAsync(default);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        var date = new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(19);
        Assert.Equal(ScheduleUpdateResult.Success, await schedules.UpdateAsync(oldSchedule.Version, [new(date.DayOfWeek, new(9, 0), new(11, 0))], default));
        try
        {
            var slots = await customer.GetFromJsonAsync<SlotsResponse>($"/api/inspection-slots?date={date:yyyy-MM-dd}");
            var slot = slots!.Slots.First().StartUtc;
            using var booked = await customer.PostAsJsonAsync("/api/appointments", new { inspectionStartUtc = slot, make = "Test", model = "Model", problemDescription = "Issue" });
            Assert.Equal(HttpStatusCode.Created, booked.StatusCode);
            var id = (await booked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            using var cancelled = await customer.PostAsync(Url(id), null);
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
            var detail = await actor.GetFromJsonAsync<JsonElement>($"/api/appointments/{id}");
            using var restored = await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/correct-status", new {
                version = detail.GetProperty("version").GetUInt32(), target = "AwaitingInspection", reason = "Mistake", confirmed = true, inspectionStartUtc = slot
            });
            Assert.Equal(HttpStatusCode.NoContent, restored.StatusCode);

            var due = slot.AddHours(-24);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var processor = new ReminderProcessor(db, new FixedClock(due));
                await processor.ProcessDueAsync(due, default);
                await processor.ProcessDueAsync(due, default);
            }
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var reminders = await db.ScheduledReminders.AsNoTracking().Where(r => r.AppointmentId == id).ToListAsync();
                Assert.Single(reminders, r => r.Type == "Client24Hours" && r.Outcome == "Sent");
                Assert.Equal(2, reminders.Count(r => r.ProcessedAtUtc == null));
                Assert.Single(await db.Notifications.Where(n => n.AppointmentId == id && n.Type == "InspectionReminder24Hours" && n.RecipientId == owner.Id).ToListAsync());
                Assert.Equal(CancelAppointmentResult.Cancelled, await new CancelAppointmentService(db, new FixedClock(due.AddMinutes(1))).CancelOwnAsync(id, owner.Id, default));
            }
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await new ReminderProcessor(db, new FixedClock(slot.AddMinutes(-30))).ProcessDueAsync(slot.AddMinutes(-30), default);
                var reminders = await db.ScheduledReminders.AsNoTracking().Where(r => r.AppointmentId == id).ToListAsync();
                Assert.Single(reminders, r => r.Type == "Client24Hours" && r.Outcome == "Sent");
                Assert.Equal(5, reminders.Count(r => r.Outcome == "SkippedCancelled"));
                var delivered = await db.Notifications.Where(n => n.AppointmentId == id && n.Type.Contains("Reminder")).ToListAsync();
                Assert.Single(delivered, n => n.Type == "InspectionReminder24Hours" && n.RecipientId == owner.Id);
                Assert.Single(delivered);
            }
        }
        finally { var current = await schedules.GetAsync(default); await schedules.UpdateAsync(current.Version, oldSchedule.Intervals, default); }
    }

    private sealed record SlotsResponse(IReadOnlyList<Slot> Slots);
    private sealed record Slot(DateTimeOffset StartUtc, DateTimeOffset EndUtc);

    [PostgresFact]
    public async Task AllRolesAreLimitedToOwnFutureAwaitingInspections()
    {
        var other = await User(ApplicationRoles.User); var foreign = await Add(other.Id, BaseTime.AddDays(30));
        foreach (var role in new[] { ApplicationRoles.User, ApplicationRoles.Admin, ApplicationRoles.SuperAdmin })
        {
            var owner = await User(role); using var client = await Login(owner.Phone);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(Url(foreign), null)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync(Url(Guid.NewGuid()), null)).StatusCode);
            var future = await Add(owner.Id, BaseTime.AddDays(31 + Array.IndexOf(new[] { "User", "Admin", "SuperAdmin" }, role)));
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync(Url(future), null)).StatusCode);
            var past = await Add(owner.Id, new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(Array.IndexOf(new[] { "User", "Admin", "SuperAdmin" }, role)));
            Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(Url(past), null)).StatusCode);
            foreach (var status in new[] { AppointmentStatus.Scheduled, AppointmentStatus.InProgress, AppointmentStatus.AwaitingPayment, AppointmentStatus.Completed, AppointmentStatus.Cancelled })
            {
                var id = await Add(owner.Id, BaseTime.AddDays(40 + Array.IndexOf(new[] { "User", "Admin", "SuperAdmin" }, role)).AddMinutes((int)status), status);
                Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(Url(id), null)).StatusCode);
                await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Assert.Equal(status, (await db.Appointments.SingleAsync(a => a.Id == id)).Status);
                Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id).ToListAsync());
            }
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    [PostgresFact]
    public async Task CancellationUsesServerClockAtTheInspectionBoundary()
    {
        var owner = await User(ApplicationRoles.User);
        var at = BaseTime.AddDays(55); var exactId = await Add(owner.Id, at); var beforeId = await Add(owner.Id, at.AddHours(1));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var service = new CancelAppointmentService(db, new FixedClock(at));
            Assert.Equal(CancelAppointmentResult.Conflict, await service.CancelOwnAsync(exactId, owner.Id, default));
        }
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var service = new CancelAppointmentService(db, new FixedClock(at.AddHours(1).AddTicks(-10)));
            Assert.Equal(CancelAppointmentResult.Cancelled, await service.CancelOwnAsync(beforeId, owner.Id, default));
        }
        await using var verifyScope = factory.Services.CreateAsyncScope(); var verify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(AppointmentStatus.AwaitingInspection, (await verify.Appointments.SingleAsync(a => a.Id == exactId)).Status);
        Assert.Single(await verify.AppointmentStatusEvents.Where(e => e.AppointmentId == exactId).ToListAsync());
        Assert.Equal(AppointmentStatus.Cancelled, (await verify.Appointments.SingleAsync(a => a.Id == beforeId)).Status);
    }

    [PostgresFact]
    public async Task AuthenticationAndAntiforgeryAreRequired()
    {
        var owner = await User(ApplicationRoles.User); var id = await Add(owner.Id, BaseTime.AddDays(50));
        using var anonymous = Client(); Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync(Url(id), null)).StatusCode);
        using var client = await Login(owner.Phone); client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(Url(id), null)).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(AppointmentStatus.AwaitingInspection, (await db.Appointments.SingleAsync(a => a.Id == id)).Status);
    }

    [PostgresFact]
    public async Task ConcurrentCancellationProducesOneTransitionAndPreventsStaleUpdates()
    {
        var owner = await User(ApplicationRoles.User); var id = await Add(owner.Id, BaseTime.AddDays(60));
        using var first = await Login(owner.Phone); using var second = await Login(owner.Phone);
        await using var staleScope = factory.Services.CreateAsyncScope(); var staleDb = staleScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stale = await staleDb.Appointments.SingleAsync(a => a.Id == id);
        var results = await Task.WhenAll(first.PostAsync(Url(id), null), second.PostAsync(Url(id), null));
        Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict }.Order(), results.Select(r => r.StatusCode).Order());
        foreach (var result in results) result.Dispose();
        staleDb.Entry(stale).Property(a => a.Status).CurrentValue = AppointmentStatus.Scheduled;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => staleDb.SaveChangesAsync());
        await using var verifyScope = factory.Services.CreateAsyncScope(); var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(AppointmentStatus.Cancelled, (await db.Appointments.SingleAsync(a => a.Id == id)).Status);
        Assert.Equal(1, await db.AppointmentStatusEvents.CountAsync(e => e.AppointmentId == id && e.ToStatus == AppointmentStatus.Cancelled));
        Assert.Equal(1, await db.Notifications.CountAsync(n => n.AppointmentId == id && n.RecipientId == owner.Id && n.Type == "AppointmentCancelled"));
    }

    private sealed class CheckingPublisher(Func<IReadOnlyCollection<string>, Task> onPublish) : INotificationRealtimePublisher
    {
        public Task PublishAsync(IReadOnlyCollection<string> recipients) => onPublish(recipients);
    }

    [PostgresFact]
    public async Task DeliveryRunsAfterCommitAndFailureDoesNotEraseHistory()
    {
        var owner = await User(ApplicationRoles.User); var id = await Add(owner.Id, BaseTime.AddDays(71));
        var called = false;
        var publisher = new CheckingPublisher(async recipients =>
        {
            Assert.Contains(owner.Id, recipients);
            await using var verifyScope = factory.Services.CreateAsyncScope();
            var verify = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(AppointmentStatus.Cancelled, (await verify.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).Status);
            Assert.Single(await verify.Notifications.Where(n => n.AppointmentId == id && n.RecipientId == owner.Id).ToListAsync());
            called = true;
            throw new InvalidOperationException("Simulated transport failure");
        });
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = new CancelAppointmentService(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), TimeProvider.System, publisher);
            Assert.Equal(CancelAppointmentResult.Cancelled, await service.CancelOwnAsync(id, owner.Id, default));
        }
        Assert.True(called);
        await using var finalScope = factory.Services.CreateAsyncScope();
        Assert.Single(await finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Notifications
            .Where(n => n.AppointmentId == id && n.RecipientId == owner.Id).ToListAsync());
    }

    [PostgresFact]
    public async Task NotificationFailureRollsBackStatusAndHistory()
    {
        var owner = await User(ApplicationRoles.User); var id = await Add(owner.Id, BaseTime.AddDays(70)); using var client = await Login(owner.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION cancel_test_reject_notification() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW."Type" = 'AppointmentCancelled' THEN RAISE EXCEPTION 'simulated failure'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER cancel_test_reject BEFORE INSERT ON "Notifications" FOR EACH ROW EXECUTE FUNCTION cancel_test_reject_notification();
            """);
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, (await client.PostAsync(Url(id), null)).StatusCode);
            Assert.Equal(AppointmentStatus.AwaitingInspection, (await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).Status);
            Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id).ToListAsync());
            Assert.Empty(await db.Notifications.Where(n => n.AppointmentId == id).ToListAsync());
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER cancel_test_reject ON \"Notifications\"; DROP FUNCTION cancel_test_reject_notification();"); }
    }
}
