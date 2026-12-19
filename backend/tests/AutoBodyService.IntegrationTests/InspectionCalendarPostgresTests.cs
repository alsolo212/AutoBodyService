using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Application.Appointments;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Notifications;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace AutoBodyService.IntegrationTests;

[Collection("PostgresIdentity")]
public sealed class InspectionCalendarPostgresTests(PostgresIdentityFixture fixture) : IDisposable
{
    private readonly WebApplicationFactory<Program> factory = fixture.Factory.WithWebHostBuilder(_ => { });
    private const string Password = "Example-password-123!";
    private static int dateSequence;
    private readonly DateOnly date = NextMonthDay(Interlocked.Increment(ref dateSequence));
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
    private static DateOnly NextMonthDay(int sequence)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Zone).DateTime);
        var month = new DateOnly(today.Year, today.Month, 1).AddMonths(1);
        // Keep these days separate from booking and cancellation fixtures sharing the database.
        int[] days = [13, 14, 15, 17, 18, 19, 23, 25, 26, 27, 28];
        return month.AddDays(days[(sequence - 1) % days.Length] - 1);
    }
    public void Dispose() => factory.Dispose();
    private HttpClient Client() => factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
    private DateTimeOffset Start(int hour, int minute) => new DateTimeOffset(date.ToDateTime(new TimeOnly(hour, minute)), Zone.GetUtcOffset(date.ToDateTime(new TimeOnly(hour, minute)))).ToUniversalTime();
    private async Task<(string Id, string Phone)> User(string role)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var phone = "+380" + RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        var user = new ApplicationUser { Name = role, PhoneNormalized = phone, PhoneNumber = phone, UserName = phone };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded); Assert.True((await users.AddToRoleAsync(user, role)).Succeeded); return (user.Id, phone);
    }
    private static async Task Token(HttpClient client)
    {
        using var r = await client.GetAsync("/api/auth/antiforgery"); var cookie = Assert.Single(r.Headers.GetValues("Set-Cookie"), s => s.StartsWith("XSRF-TOKEN="));
        client.DefaultRequestHeaders.Remove("RequestVerificationToken"); client.DefaultRequestHeaders.Add("RequestVerificationToken", Uri.UnescapeDataString(cookie.Split(';')[0]["XSRF-TOKEN=".Length..]));
    }
    private async Task<HttpClient> Login(string phone)
    {
        var client = Client(); await Token(client); Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/auth/login", new { phone, password = Password })).StatusCode); await Token(client); return client;
    }
    private async Task<Guid> Initialize(string owner)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var weekly = scope.ServiceProvider.GetRequiredService<IInspectionScheduleService>(); var current = await weekly.GetAsync(default);
        Assert.Equal(ScheduleUpdateResult.Success, await weekly.UpdateAsync(current.Version, [new(date.DayOfWeek, new(9, 0), new(10, 0))], default));
        var appt = new Appointment(Guid.NewGuid(), owner, Start(9, 0), "1HGCM82633A123456", "Марка", "Модель", "Проблема", DateTimeOffset.UtcNow);
        db.Appointments.Add(appt); await db.SaveChangesAsync(); return appt.Id;
    }
    private static async Task<JsonElement> Read(HttpResponseMessage r) { Assert.Equal(HttpStatusCode.OK, r.StatusCode); return await r.Content.ReadFromJsonAsync<JsonElement>(); }
    private static object Exception(string mode, object[] slots) => new { mode, reason = (string?)null, intervals = Array.Empty<object>(), slots };

    [PostgresFact]
    public async Task PastUnperformedInspectionCanBeRescheduledToFutureSlot()
    {
        var owner = await User("User"); var admin = await User("Admin"); _ = await Initialize(owner.Id);
        var id = Guid.NewGuid(); var previous = DateTimeOffset.UtcNow.AddDays(-30).AddSeconds(RandomNumberGenerator.GetInt32(1, 10000));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Appointments.Add(new Appointment(id, owner.Id, previous, null, "Test", "Past", "Issue", previous.AddDays(-2)));
            await db.SaveChangesAsync();
        }
        await using (var scope = factory.Services.CreateAsyncScope())
            _ = await scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>().GetConflictingIdsAsync([id], default);
        using var actor = await Login(admin.Phone); var detail = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/reschedule-inspection", new { version = detail.GetProperty("version").GetUInt32(), inspectionStartUtc = Start(9, 30) })).StatusCode);
        var updated = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        Assert.Equal(Start(9, 30), updated.GetProperty("inspectionStartUtc").GetDateTimeOffset());
        Assert.False(updated.GetProperty("inspectionPerformed").GetBoolean());
    }

    [PostgresFact]
    public async Task GuestInspectionCanBeMovedWithoutPersonalNotification()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = Guid.NewGuid(); _ = await Initialize(owner.Id);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var weekly = scope.ServiceProvider.GetRequiredService<IInspectionScheduleService>(); var current = await weekly.GetAsync(default);
            Assert.Equal(ScheduleUpdateResult.Success, await weekly.UpdateAsync(current.Version, [new(date.DayOfWeek, new(9, 0), new(11, 0))], default));
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Appointments.Add(Appointment.ForGuest(id, admin.Id, "Guest", "+380000000001", Start(9, 30), null, "Test", "Guest", "Issue", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }
        using var actor = await Login(admin.Phone); var detail = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/reschedule-inspection", new { version = detail.GetProperty("version").GetUInt32(), inspectionStartUtc = Start(10, 0) })).StatusCode);
        await using var check = factory.Services.CreateAsyncScope(); var dbCheck = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await dbCheck.InspectionRescheduleEvents.Where(e => e.AppointmentId == id).ToListAsync());
        Assert.DoesNotContain(await dbCheck.ScheduledReminders.Where(r => r.AppointmentId == id).ToListAsync(), r => r.RecipientId != null);
        Assert.DoesNotContain(await dbCheck.Notifications.Where(n => n.AppointmentId == id).ToListAsync(), n => n.Audience == NotificationAudience.Personal);
    }

    [PostgresFact]
    public async Task ClosingAndReopeningScheduleKeepsBookingAndSuspendsUnsentReminders()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Initialize(owner.Id);
        var second = Guid.NewGuid();
        using var actor = await Login(admin.Phone);
        var due = Start(9, 0).AddHours(-2); var reminderId = Guid.NewGuid(); var staleId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Appointments.Add(new Appointment(second, owner.Id, Start(9, 30), null, "Test", "Second", "Issue", DateTimeOffset.UtcNow));
            db.ScheduledReminders.Add(new ScheduledReminder { Id = Guid.NewGuid(), AppointmentId = second, RecipientId = owner.Id,
                Type = "Client2Hours", DueAtUtc = Start(9, 30).AddHours(-2), EventKey = "close-second:" + second });
            db.ScheduledReminders.Add(new ScheduledReminder { Id = reminderId, AppointmentId = id, RecipientId = owner.Id,
                Type = "Client2Hours", DueAtUtc = due, EventKey = "close-test:" + id });
            db.ScheduledReminders.Add(new ScheduledReminder { Id = staleId, AppointmentId = id, Type = "Admin30Minutes",
                DueAtUtc = Start(9, 0).AddMinutes(-30), EventKey = "close-stale:" + id });
            db.ScheduledReminders.Add(new ScheduledReminder { Id = Guid.NewGuid(), AppointmentId = id, RecipientId = owner.Id,
                Type = "Client24Hours", DueAtUtc = Start(9, 0).AddHours(-24), ProcessedAtUtc = DateTimeOffset.UtcNow, Outcome = "Sent", EventKey = "close-sent:" + id });
            db.Notifications.Add(new Notification { Id = Guid.NewGuid(), AppointmentId = id, RecipientId = owner.Id, Type = "InspectionReminder24Hours", Audience = NotificationAudience.Personal,
                Title = "Test", Message = "Test", CreatedAtUtc = DateTimeOffset.UtcNow, EventKey = "close-notification:" + id });
            await db.SaveChangesAsync();
        }
        var schedule = await Read(await actor.GetAsync($"/api/admin/inspection-exceptions?date={date:yyyy-MM-dd}"));
        var version = schedule.GetProperty("version").GetGuid();
        var closed = new { version, date, exception = Exception("Closed", []) };
        var preview = await Read(await actor.PostAsJsonAsync("/api/admin/inspection-exceptions/preview", closed));
        Assert.Contains(preview.GetProperty("conflicts").EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        Assert.Contains(preview.GetProperty("conflicts").EnumerateArray(), x => x.GetProperty("id").GetGuid() == second);
        var token = preview.GetProperty("confirmationToken").GetString();
        Assert.Equal(HttpStatusCode.OK, (await actor.PutAsJsonAsync("/api/admin/inspection-exceptions", new { version, date, exception = Exception("Closed", []), confirmationToken = token })).StatusCode);
        var day = await Read(await actor.GetAsync($"/api/admin/inspection-calendar?date={date:yyyy-MM-dd}"));
        Assert.True(Assert.Single(day.EnumerateArray(), x => x.GetProperty("id").GetGuid() == id).GetProperty("needsReschedule").GetBoolean());
        Assert.True(Assert.Single(day.EnumerateArray(), x => x.GetProperty("id").GetGuid() == second).GetProperty("needsReschedule").GetBoolean());
        var detail = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        Assert.True(detail.GetProperty("needsReschedule").GetBoolean());
        var board = await Read(await actor.GetAsync($"/api/admin/appointments?status=AwaitingInspection&search={Uri.EscapeDataString(owner.Phone)}"));
        Assert.True(Assert.Single(board.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == id).GetProperty("needsReschedule").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/manual-contact", new { version = detail.GetProperty("version").GetUInt32(), reason = "ScheduleConflictOrReschedule", customerName = "User", customerPhone = owner.Phone })).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reminder = await db.ScheduledReminders.SingleAsync(r => r.Id == reminderId);
            Assert.Null(reminder.ProcessedAtUtc); Assert.Equal("SuspendedSchedule", reminder.Outcome);
            Assert.Equal("SuspendedSchedule", (await db.ScheduledReminders.SingleAsync(r => r.AppointmentId == second)).Outcome);
            var tasks = await scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>().GetContactTasksAsync(0, 10000, default);
            Assert.Single(tasks.Items, t => t.AppointmentId == id && t.Reason == ManualContactReason.ScheduleConflictOrReschedule);
            await new ReminderProcessor(db, new FakeTimeProvider(due)).ProcessDueAsync(due, default);
            Assert.Empty(await db.Notifications.Where(n => n.AppointmentId == id && n.Type == "InspectionReminder2Hours").ToListAsync());
        }
        schedule = await Read(await actor.GetAsync($"/api/admin/inspection-exceptions?date={date:yyyy-MM-dd}"));
        version = schedule.GetProperty("version").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await actor.PutAsJsonAsync("/api/admin/inspection-exceptions", new { version, date, exception = (object?)null })).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reminder = await db.ScheduledReminders.SingleAsync(r => r.Id == reminderId);
            Assert.Equal("ResumedSchedule", reminder.Outcome);
            await new ReminderProcessor(db, new FakeTimeProvider(due)).ProcessDueAsync(due, default);
            Assert.Equal("Sent", (await db.ScheduledReminders.AsNoTracking().SingleAsync(r => r.Id == reminderId)).Outcome);
            Assert.Single(await db.Notifications.Where(n => n.AppointmentId == id && n.Type == "InspectionReminder2Hours").ToListAsync());
            Assert.Single(await db.Notifications.Where(n => n.AppointmentId == id && n.Type == "InspectionReminder24Hours").ToListAsync());
            var late = Start(9, 0).AddMinutes(-29);
            await new ReminderProcessor(db, new FakeTimeProvider(late)).ProcessDueAsync(late, default);
            Assert.Equal("SkippedLate", (await db.ScheduledReminders.AsNoTracking().SingleAsync(r => r.Id == staleId)).Outcome);
            var tasks = await scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>().GetContactTasksAsync(0, 10000, default);
            Assert.DoesNotContain(tasks.Items, t => t.AppointmentId == id && t.Reason == ManualContactReason.ScheduleConflictOrReschedule);
        }
    }

    [PostgresFact]
    public async Task ReschedulePreservesOrderHistoryAndReplacesReminders()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Initialize(owner.Id);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        var detail = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        var version = detail.GetProperty("version").GetUInt32();
        var old = Start(9, 0); var next = Start(9, 30);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.ScheduledReminders.Add(new ScheduledReminder { Id = Guid.NewGuid(), AppointmentId = id, RecipientId = owner.Id,
                Type = "Client2Hours", DueAtUtc = old.AddHours(-2), EventKey = "reschedule-test:" + id });
            await db.SaveChangesAsync();
        }
        var body = new { version, inspectionStartUtc = next };
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync($"/api/admin/appointments/{id}/reschedule-inspection", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/reschedule-inspection", new { version, inspectionStartUtc = old.AddDays(-100) })).StatusCode);
        await using (var unchangedScope = factory.Services.CreateAsyncScope())
        {
            var unchanged = unchangedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(old, (await unchanged.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).InspectionStartUtc);
            Assert.Empty(await unchanged.InspectionRescheduleEvents.Where(e => e.AppointmentId == id).ToListAsync());
            Assert.Null((await unchanged.ScheduledReminders.SingleAsync(r => r.AppointmentId == id)).ProcessedAtUtc);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/reschedule-inspection", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/reschedule-inspection", body)).StatusCode);
        var updated = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        Assert.Equal(next, updated.GetProperty("inspectionStartUtc").GetDateTimeOffset());
        var history = Assert.Single(updated.GetProperty("inspectionReschedules").EnumerateArray());
        Assert.Equal(old, history.GetProperty("previousStartUtc").GetDateTimeOffset());
        Assert.Equal(next, history.GetProperty("newStartUtc").GetDateTimeOffset());
        var customerDetail = await Read(await customer.GetAsync($"/api/appointments/my/{id}"));
        Assert.Equal(next, customerDetail.GetProperty("inspectionStartUtc").GetDateTimeOffset());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reminders = await db.ScheduledReminders.Where(r => r.AppointmentId == id).ToListAsync();
            Assert.Single(reminders, r => r.EventKey == "reschedule-test:" + id && r.Outcome == "SkippedRescheduled");
            Assert.Equal(3, reminders.Count(r => r.ProcessedAtUtc == null));
            var notification = await db.Notifications.SingleAsync(n => n.AppointmentId == id && n.Type == "InspectionRescheduled");
            Assert.Contains(TimeZoneInfo.ConvertTime(next, Zone).ToString("dd.MM.yyyy HH:mm"), notification.Message);
            var available = await scope.ServiceProvider.GetRequiredService<IInspectionSlotsService>().GetAvailableAsync(date, default);
            Assert.Contains(available, s => s.StartUtc == old);
            Assert.DoesNotContain(available, s => s.StartUtc == next);
        }
        var nextVersion = updated.GetProperty("version").GetUInt32();
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/reschedule-inspection", new { version = nextVersion, inspectionStartUtc = old })).StatusCode);
        var repeated = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        Assert.Equal(2, repeated.GetProperty("inspectionReschedules").GetArrayLength());
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Zone).DateTime);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/inspection-performed", new { version = repeated.GetProperty("version").GetUInt32(), date = today })).StatusCode);
        var inspected = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/reschedule-inspection", new { version = inspected.GetProperty("version").GetUInt32(), inspectionStartUtc = next })).StatusCode);
    }

    [PostgresFact]
    public async Task ConcurrentReschedulesToOneSlotPreserveTheLosingBooking()
    {
        var owner = await User("User"); var admin = await User("Admin"); var other = await User("SuperAdmin");
        var first = await Initialize(owner.Id);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var schedule = scope.ServiceProvider.GetRequiredService<IInspectionScheduleService>(); var current = await schedule.GetAsync(default);
            Assert.Equal(ScheduleUpdateResult.Success, await schedule.UpdateAsync(current.Version, [new(date.DayOfWeek, new(9, 0), new(11, 0))], default));
        }
        var second = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Appointments.Add(new Appointment(second, owner.Id, Start(9, 30), null, "Test", "Second", "Issue", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }
        using var a = await Login(admin.Phone); using var b = await Login(other.Phone);
        var v1 = (await Read(await a.GetAsync($"/api/appointments/{first}"))).GetProperty("version").GetUInt32();
        var v2 = (await Read(await b.GetAsync($"/api/appointments/{second}"))).GetProperty("version").GetUInt32();
        var responses = await Task.WhenAll(a.PostAsJsonAsync($"/api/admin/appointments/{first}/reschedule-inspection", new { version = v1, inspectionStartUtc = Start(10, 0) }),
            b.PostAsJsonAsync($"/api/admin/appointments/{second}/reschedule-inspection", new { version = v2, inspectionStartUtc = Start(10, 0) }));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        await using var check = factory.Services.CreateAsyncScope(); var dbCheck = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var appointments = await dbCheck.Appointments.AsNoTracking().Where(a => a.Id == first || a.Id == second).ToListAsync();
        Assert.Single(appointments, a => a.InspectionStartUtc == Start(10, 0));
        Assert.Single(appointments, a => a.InspectionStartUtc == Start(9, 0) || a.InspectionStartUtc == Start(9, 30));
        Assert.Single(await dbCheck.InspectionRescheduleEvents.Where(e => e.AppointmentId == first || e.AppointmentId == second).ToListAsync());
    }

    [PostgresFact]
    public async Task CalendarShowsConfirmedInspectionAndDoesNotReuseConfirmationAfterRescheduling()
    {
        var owner = await User("User"); var admin = await User("Admin"); var waitingId = await Initialize(owner.Id);
        var now = DateTimeOffset.UtcNow; var confirmedId = Guid.NewGuid(); var rescheduledId = Guid.NewGuid(); var cancelledId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var confirmed = new Appointment(confirmedId, owner.Id, Start(9, 30), null, "Test", "Car", "Issue", now.AddMinutes(-30));
            confirmed.AgreeRepairPlan(new RepairPlan(confirmedId, 100m, Start(10, 0), Start(11, 0), now.AddMinutes(-20)), true);
            confirmed.RecordInspection(date, admin.Id, Start(12, 0));
            var rescheduled = new Appointment(rescheduledId, owner.Id, Start(10, 0), null, "Test", "Car", "Issue", now.AddMinutes(-30));
            rescheduled.AgreeRepairPlan(new RepairPlan(rescheduledId, 100m, Start(10, 0), Start(11, 0), now.AddMinutes(-20)), true);
            rescheduled.CancelByAdmin(true, "Test"); rescheduled.CorrectStatus(AppointmentStatus.AwaitingInspection, Start(10, 30));
            var cancelled = new Appointment(cancelledId, owner.Id, Start(11, 0), null, "Test", "Car", "Issue", now.AddMinutes(-30));
            cancelled.CancelByAdmin(true, "Test");
            db.Appointments.AddRange(confirmed, rescheduled, cancelled);
            db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForCorrection(rescheduledId, AppointmentStatus.Cancelled, AppointmentStatus.AwaitingInspection,
                admin.Id, now.AddMinutes(-10), "Test", Start(10, 0), Start(10, 30)));
            await db.SaveChangesAsync();
        }
        using var client = await Login(admin.Phone);
        var result = await Read(await client.GetAsync($"/api/admin/inspection-calendar?date={date:yyyy-MM-dd}"));
        var items = result.EnumerateArray().ToDictionary(x => x.GetProperty("id").GetGuid());
        Assert.False(items[waitingId].GetProperty("inspectionPerformed").GetBoolean());
        Assert.True(items[confirmedId].GetProperty("inspectionPerformed").GetBoolean());
        Assert.Equal("AwaitingInspection", items[confirmedId].GetProperty("status").GetString());
        Assert.False(items[rescheduledId].GetProperty("inspectionPerformed").GetBoolean());
        Assert.Equal("Cancelled", items[cancelledId].GetProperty("status").GetString());
    }

    [PostgresFact]
    public async Task DatePreviewRejectsStaleBookingSnapshotThenPreservesAppointmentsAndHistory()
    {
        var owner = await User("User"); var admin = await User("Admin"); var super = await User("SuperAdmin"); var id = await Initialize(owner.Id);
        await using (var scheduleScope = factory.Services.CreateAsyncScope())
        {
            var weekly = scheduleScope.ServiceProvider.GetRequiredService<IInspectionScheduleService>(); var current = await weekly.GetAsync(default);
            Assert.Equal(ScheduleUpdateResult.Success, await weekly.UpdateAsync(current.Version, [new(date.DayOfWeek, new(9, 0), new(23, 30))], default));
        }
        using var anonymous = Client(); Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/admin/inspection-calendar?date={date:yyyy-MM-dd}")).StatusCode);
        using var customer = await Login(owner.Phone); using var adminClient = await Login(admin.Phone); using var superClient = await Login(super.Phone);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync($"/api/admin/inspection-calendar?date={date:yyyy-MM-dd}")).StatusCode);
        var calendar = await Read(await adminClient.GetAsync($"/api/admin/inspection-calendar?date={date:yyyy-MM-dd}"));
        var shown = Assert.Single(calendar.EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        Assert.Equal("User", shown.GetProperty("customerName").GetString()); Assert.Equal("Марка", shown.GetProperty("make").GetString());
        Assert.False(shown.TryGetProperty("vin", out _)); Assert.False(shown.TryGetProperty("problemDescription", out _));
        Assert.Equal(HttpStatusCode.OK, (await superClient.GetAsync($"/api/admin/inspection-calendar?date={date:yyyy-MM-dd}")).StatusCode);
        var schedule = await Read(await adminClient.GetAsync($"/api/admin/inspection-exceptions?date={date:yyyy-MM-dd}")); var version = schedule.GetProperty("version").GetGuid();
        const string privateReason = "private reason must stay out of audit";
        var payload = new { version, date = date, exception = new { mode = "Closed", reason = privateReason, intervals = Array.Empty<object>(), slots = Array.Empty<object>() } };
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync("/api/admin/inspection-exceptions/preview", payload)).StatusCode);
        var unchanged = await Read(await adminClient.PostAsJsonAsync("/api/admin/inspection-exceptions/preview", new { version, date = date, exception = Exception("Weekly", []) }));
        Assert.DoesNotContain(unchanged.GetProperty("conflicts").EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        var first = await Read(await adminClient.PostAsJsonAsync("/api/admin/inspection-exceptions/preview", payload));
        Assert.Contains(first.GetProperty("conflicts").EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        var token = first.GetProperty("confirmationToken").GetString();
        Assert.Equal(HttpStatusCode.Conflict, (await adminClient.PutAsJsonAsync("/api/admin/inspection-exceptions", new { version, date = date, exception = Exception("Weekly", []), confirmationToken = token })).StatusCode);
        // A real booking after preview must invalidate confirmation while the schedule lock serializes writers.
        var available = await Read(await customer.GetAsync($"/api/inspection-slots?date={date:yyyy-MM-dd}"));
        var freeSlot = available.GetProperty("slots")[0].GetProperty("startUtc").GetDateTimeOffset();
        var created = await customer.PostAsJsonAsync("/api/appointments", new { inspectionStartUtc = freeSlot, vin = "1HGCM82633A123456", make = "Other", model = "Car", problemDescription = "Issue" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode); var secondId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await adminClient.PutAsJsonAsync("/api/admin/inspection-exceptions", new { version, date = date, exception = payload.exception, confirmationToken = token })).StatusCode);
        await using (var beforeScope = factory.Services.CreateAsyncScope())
            Assert.Empty(await beforeScope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AdminAuditEvents.Where(e => e.ActorId == admin.Id).ToListAsync());
        await using (var beforeNotifications = factory.Services.CreateAsyncScope())
            Assert.Empty(await beforeNotifications.ServiceProvider.GetRequiredService<ApplicationDbContext>().Notifications.Where(n => n.AppointmentId == id && n.Type == "AdminCalendarConflict").ToListAsync());
        var second = await Read(await adminClient.PostAsJsonAsync("/api/admin/inspection-exceptions/preview", payload));
        Assert.Contains(second.GetProperty("conflicts").EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        Assert.Contains(second.GetProperty("conflicts").EnumerateArray(), x => x.GetProperty("id").GetGuid() == secondId);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PutAsJsonAsync("/api/admin/inspection-exceptions", new { version, date = date, exception = payload.exception, confirmationToken = second.GetProperty("confirmationToken").GetString() })).StatusCode);
        var after = await Read(await adminClient.GetAsync($"/api/admin/inspection-calendar?date={date:yyyy-MM-dd}"));
        Assert.Contains(after.EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        Assert.Contains(after.EnumerateArray(), x => x.GetProperty("id").GetGuid() == secondId);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(AppointmentStatus.AwaitingInspection, (await db.Appointments.SingleAsync(a => a.Id == id)).Status);
        Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id).ToListAsync());
        Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == secondId).ToListAsync());
        var conflictNotifications = await db.Notifications.Where(n => (n.AppointmentId == id || n.AppointmentId == secondId) && n.Type == "AdminCalendarConflict").ToListAsync();
        Assert.Contains(conflictNotifications, n => n.AppointmentId == id && n.RecipientId == admin.Id);
        Assert.Contains(conflictNotifications, n => n.AppointmentId == secondId && n.RecipientId == admin.Id);
        Assert.Contains(conflictNotifications, n => n.AppointmentId == id && n.RecipientId == super.Id);
        Assert.All(conflictNotifications, n => Assert.DoesNotContain(privateReason, n.Message));
        Assert.All(conflictNotifications, n => Assert.Equal(NotificationAudience.Administrator, n.Audience));
        var audit = Assert.Single(await db.AdminAuditEvents.Where(e => e.ActorId == admin.Id).ToListAsync());
        Assert.Equal("InspectionExceptionChanged", audit.Action);
        Assert.Equal("InspectionDate", audit.ObjectType);
        Assert.Equal(date.ToString("yyyy-MM-dd"), audit.ObjectId);
        Assert.Equal(TimeSpan.Zero, audit.OccurredAtUtc.Offset);
        using var details = JsonDocument.Parse(audit.Details);
        Assert.Equal("Closed", details.RootElement.GetProperty("after").GetProperty("mode").GetString());
        Assert.DoesNotContain(privateReason, audit.Details);
        Assert.DoesNotContain(token!, audit.Details);
        Assert.DoesNotContain("customerName", audit.Details, StringComparison.OrdinalIgnoreCase);
        var result = await superClient.GetFromJsonAsync<JsonElement>($"/api/admin/audit-log?actorId={admin.Id}&action=InspectionExceptionChanged");
        var entry = Assert.Single(result.GetProperty("items").EnumerateArray());
        Assert.Equal("Closed", entry.GetProperty("details").GetProperty("after").GetProperty("mode").GetString());
        Assert.DoesNotContain(privateReason, result.ToString());
    }

    [PostgresFact]
    public async Task WeeklyAndIndividualSlotPreviewsFindExistingFutureInspections()
    {
        var owner = await User("User"); var admin = await User("Admin"); var super = await User("SuperAdmin"); var id = await Initialize(owner.Id); using var client = await Login(admin.Phone); using var supervisor = await Login(super.Phone);
        var weekly = await Read(await client.GetAsync("/api/admin/inspection-schedule")); var version = weekly.GetProperty("version").GetGuid();
        var weeklyPreview = await Read(await client.PostAsJsonAsync("/api/admin/inspection-schedule/preview", new { version, intervals = Array.Empty<object>() }));
        Assert.Contains(weeklyPreview.GetProperty("conflicts").EnumerateArray(), item => item.GetProperty("id").GetGuid() == id);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync("/api/admin/inspection-schedule", new { version, intervals = Array.Empty<object>() })).StatusCode);
        var rule = Exception("Weekly", [new { start = "09:00", mode = "Closed" }]);
        var slotPreview = await Read(await client.PostAsJsonAsync("/api/admin/inspection-exceptions/preview", new { version, date = date, exception = rule }));
        Assert.Equal(id, Assert.Single(slotPreview.GetProperty("conflicts").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/admin/inspection-exceptions", new { version, date = date, exception = rule, confirmationToken = slotPreview.GetProperty("confirmationToken").GetString() })).StatusCode);
        var latest = await Read(await client.GetAsync("/api/admin/inspection-schedule")); var latestVersion = latest.GetProperty("version").GetGuid();
        var finalPreview = await Read(await client.PostAsJsonAsync("/api/admin/inspection-schedule/preview", new { version = latestVersion, intervals = Array.Empty<object>() }));
        Assert.Contains(finalPreview.GetProperty("conflicts").EnumerateArray(), item => item.GetProperty("id").GetGuid() == id);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync("/api/admin/inspection-schedule", new { version = latestVersion, intervals = Array.Empty<object>(), confirmationToken = finalPreview.GetProperty("confirmationToken").GetString() })).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(AppointmentStatus.AwaitingInspection, (await db.Appointments.SingleAsync(a => a.Id == id)).Status);
        Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id).ToListAsync());
        Assert.Single(await db.Notifications.Where(n => n.AppointmentId == id && n.RecipientId == admin.Id && n.Type == "AdminCalendarConflict").ToListAsync());
        var events = await db.AdminAuditEvents.Where(e => e.ActorId == admin.Id).OrderBy(e => e.OccurredAtUtc).ToListAsync();
        Assert.Equal(2, events.Count);
        Assert.Equal(new[] { "InspectionExceptionChanged", "InspectionScheduleChanged" }, events.Select(e => e.Action));
        var weeklyEvent = events[1];
        Assert.Equal("InspectionSchedule", weeklyEvent.ObjectType);
        Assert.Equal("1", weeklyEvent.ObjectId);
        using var details = JsonDocument.Parse(weeklyEvent.Details);
        Assert.NotEmpty(details.RootElement.GetProperty("before").EnumerateArray());
        Assert.Empty(details.RootElement.GetProperty("after").EnumerateArray());
        var result = await supervisor.GetFromJsonAsync<JsonElement>($"/api/admin/audit-log?actorId={admin.Id}&action=InspectionScheduleChanged");
        var entry = Assert.Single(result.GetProperty("items").EnumerateArray());
        var firstInterval = entry.GetProperty("details").GetProperty("before").EnumerateArray().First();
        Assert.True(firstInterval.TryGetProperty("DayOfWeek", out _));
        Assert.True(firstInterval.TryGetProperty("Start", out _));
        Assert.True(firstInterval.TryGetProperty("End", out _));
        Assert.Empty(entry.GetProperty("details").GetProperty("after").EnumerateArray());
    }
}
