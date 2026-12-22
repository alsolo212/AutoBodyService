using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Domain.Assignments;
using AutoBodyService.Domain.Employees;
using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Notifications;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AutoBodyService.IntegrationTests;

[Collection("PostgresIdentity")]
public sealed class AdminAppointmentCommandsPostgresTests(PostgresIdentityFixture fixture) : IDisposable
{
    private readonly WebApplicationFactory<Program> factory = fixture.Factory.WithWebHostBuilder(_ => { });
    private const string Password = "Example-password-123!";
    private static readonly DateTimeOffset PlanStart = DateTimeOffset.UtcNow.AddDays(15);
    public void Dispose() => factory.Dispose();

    private async Task<(string Id, string Phone)> User(string role)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var phone = "+380" + RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        var user = new ApplicationUser { Name = "Test", UserName = phone, PhoneNumber = phone, PhoneNormalized = phone };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
        return (user.Id, phone);
    }
    private HttpClient Client() => factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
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
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/auth/login", new { phone, password = Password })).StatusCode);
        await Token(client); return client;
    }
    private async Task<Guid> Add(string owner, AppointmentStatus state = AppointmentStatus.AwaitingInspection, bool past = false)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var slot = (past ? new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero) : PlanStart).AddSeconds(RandomNumberGenerator.GetInt32(1, 10_000_000));
        var appointment = new Appointment(Guid.NewGuid(), owner, slot, "1HGCM82633A123456", "Test", "Model", "Issue", slot.AddDays(-2));
        if (state != AppointmentStatus.AwaitingInspection)
        {
            appointment.Schedule(new RepairPlan(appointment.Id, 100m, PlanStart, PlanStart.AddDays(1), DateTimeOffset.UtcNow.AddDays(-1)), true);
            if (state is AppointmentStatus.InProgress or AppointmentStatus.AwaitingPayment or AppointmentStatus.Completed) appointment.StartRepair();
            if (state is AppointmentStatus.AwaitingPayment or AppointmentStatus.Completed) appointment.FinishRepair();
            if (state == AppointmentStatus.Completed) appointment.Complete(true, true);
            if (state == AppointmentStatus.Cancelled) appointment.CancelByAdmin(true, "Test reason");
        }
        db.Appointments.Add(appointment); await db.SaveChangesAsync(); return appointment.Id;
    }
    private static string Url(Guid id) => $"/api/admin/appointments/{id}";
    private static object Plan(uint version, bool inspected = true, decimal price = 100m) => new { version, price, plannedStartUtc = PlanStart, estimatedFinishUtc = PlanStart.AddDays(1), inspectionPerformed = inspected, priceReason = "Additional work" };
    private static async Task<JsonElement> Details(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"/api/appointments/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<uint> Version(HttpClient client, Guid id) => (await Details(client, id)).GetProperty("version").GetUInt32();
    private static Task<HttpResponseMessage> Transition(HttpClient client, Guid id, uint version, string target, bool inspection = false, bool payment = false, bool handover = false) =>
        client.PostAsJsonAsync(Url(id) + "/transition", new { version, target, inspectionPerformed = inspection, paymentReceived = payment, vehicleHandedOver = handover, registrationNumber = target == "InProgress" ? "TEST-01" : null });
    private static Task<HttpResponseMessage> Cancel(HttpClient client, Guid id, uint version, bool confirmed = true, string reason = "Customer request") =>
        client.PostAsJsonAsync(Url(id) + "/cancel", new { version, confirmed, reason, workplaceReleased = true });
    private static Task<HttpResponseMessage> Schedule(HttpClient client, Guid id, uint version) =>
        client.PostAsJsonAsync(Url(id) + "/schedule", new { version, price = 100m, start = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(PlanStart, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime), durationDays = 1, inspectionPerformed = true });

    [PostgresFact]
    public async Task FuturePauseApiKeepsWorkActiveAndAllowsCancellation()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id, AppointmentStatus.InProgress);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var version = await Version(actor, id);
        var request = new { version, reason = "Parts", start = today.AddDays(2), expectedReturn = today.AddDays(4), remainingWorkDays = 3, workplaceReleased = false };
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync(Url(id) + "/pause", request)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/pause", request)).StatusCode);
        var scheduled = await Details(actor, id);
        Assert.Equal("InProgress", scheduled.GetProperty("status").GetString());
        Assert.True(scheduled.GetProperty("activePause").GetProperty("isScheduled").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/pause/scheduled/cancel", new { version = scheduled.GetProperty("version").GetUInt32() })).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Details(actor, id)).GetProperty("activePause").ValueKind);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Appointments.SingleAsync(a => a.Id == id)).FinishRepair(); await db.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task MistakenInspectionCanBeClearedByStaffWithAuditAndVersionCheck()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        var version = await Version(actor, id);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/inspection-performed", new { version })).StatusCode);
        Assert.Equal(today.ToString("yyyy-MM-dd"), (await Details(actor, id)).GetProperty("inspectionPerformedOn").GetString());
        var performedVersion = await Version(actor, id);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync(Url(id) + "/inspection-performed/clear", new { version = performedVersion })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/inspection-performed/clear", new { version })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/inspection-performed/clear", new { version = performedVersion })).StatusCode);
        Assert.False((await Details(actor, id)).GetProperty("inspectionPerformed").GetBoolean());
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await db.AdminAuditEvents.Where(e => e.ObjectId == id.ToString() && e.Action == "InspectionCleared").ToListAsync());
    }

    [PostgresFact]
    public async Task PerformedInspectionWaitsForAgreementWithoutPlanOrOwnerCancellation()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        var version = await Version(actor, id);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var inspectedOn = today.AddDays(-3);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.ScheduledReminders.Add(new ScheduledReminder { Id = Guid.NewGuid(), AppointmentId = id, RecipientId = owner.Id, Type = "Client2Hours", DueAtUtc = DateTimeOffset.UtcNow.AddHours(1), EventKey = "test:" + id });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync(Url(id) + "/inspection-performed", new { version, date = inspectedOn })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(Url(id) + "/inspection-performed", new { version, date = today.AddDays(1) })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/inspection-performed", new { version, date = inspectedOn })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/inspection-performed", new { version, date = inspectedOn })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await customer.PostAsync($"/api/appointments/{id}/cancel", null)).StatusCode);
        var details = await Details(actor, id);
        Assert.Equal("AwaitingInspection", details.GetProperty("status").GetString());
        Assert.True(details.GetProperty("inspectionPerformed").GetBoolean());
        Assert.Equal(inspectedOn.ToString("yyyy-MM-dd"), details.GetProperty("inspectionPerformedOn").GetString());
        Assert.Equal(JsonValueKind.Null, details.GetProperty("repairPlan").ValueKind);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var reminder = await db.ScheduledReminders.SingleAsync(r => r.AppointmentId == id);
            Assert.NotNull(reminder.ProcessedAtUtc); Assert.Equal("SkippedInspectionPerformed", reminder.Outcome);
            var calendar = scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>();
            Assert.Single(await calendar.GetDayAsync(inspectedOn, default), a => a.Id == id && a.InspectionPerformed);
            var booked = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(details.GetProperty("inspectionStartUtc").GetDateTimeOffset(), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
            Assert.DoesNotContain(await calendar.GetDayAsync(booked, default), a => a.Id == id);
            var overview = scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>();
            Assert.Single((await overview.GetContactTasksAsync(0, 10000, default)).Items, t => t.AppointmentId == id && t.Reason == ManualContactReason.AwaitingAgreement);
            var all = await overview.GetAppointmentsAsync(new(AppointmentStatus.AwaitingInspection, owner.Phone, null, null, "inspection", false, 1, 25), default);
            Assert.Single(all.Items, a => a.Id == id && a.InspectionPerformed);
            var uninspected = await overview.GetAppointmentsAsync(new(AppointmentStatus.AwaitingInspection, owner.Phone, null, null, "inspection", false, 1, 25, OnlyUninspected: true), default);
            Assert.DoesNotContain(uninspected.Items, a => a.Id == id);
        }
        var currentVersion = details.GetProperty("version").GetUInt32();
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/manual-contact", new { version = currentVersion, reason = "AwaitingAgreement", customerName = "Test", customerPhone = owner.Phone })).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var overview = scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>();
            Assert.Single((await overview.GetContactTasksAsync(0, 10000, default)).Items, t => t.AppointmentId == id && t.Reason == ManualContactReason.AwaitingAgreement);
        }
        var start = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(PlanStart, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/schedule", new { version = currentVersion, price = 100m, start, durationDays = 1, inspectionPerformed = false })).StatusCode);
        var scheduled = await Details(actor, id);
        Assert.Equal("Scheduled", scheduled.GetProperty("status").GetString());
        Assert.Equal(inspectedOn.ToString("yyyy-MM-dd"), scheduled.GetProperty("inspectionPerformedOn").GetString());
        await using var last = factory.Services.CreateAsyncScope();
        var overviewAfter = last.ServiceProvider.GetRequiredService<IAdminOverviewQueries>();
        Assert.DoesNotContain((await overviewAfter.GetContactTasksAsync(0, 10000, default)).Items, t => t.AppointmentId == id && t.Reason == ManualContactReason.AwaitingAgreement);
    }

    [PostgresFact]
    public async Task GuestInspectionCreatesAgreementTaskWithoutCustomerAccount()
    {
        var admin = await User("Admin"); var id = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Appointments.Add(Appointment.ForGuest(id, admin.Id, "Guest", "+380000000001", PlanStart.AddSeconds(RandomNumberGenerator.GetInt32(1, 100000)), null, "Test", "Car", "Issue", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }
        using var actor = await Login(admin.Phone);
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/inspection-performed", new { version = await Version(actor, id), date })).StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var tasks = await scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>().GetContactTasksAsync(0, 10000, default);
            Assert.Single(tasks.Items, t => t.AppointmentId == id && t.Reason == ManualContactReason.AwaitingAgreement);
            Assert.DoesNotContain(await db.Notifications.Where(n => n.AppointmentId == id).ToListAsync(), n => n.Audience == NotificationAudience.Personal);
        }
        Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, id, await Version(actor, id), reason: "Guest declined")).StatusCode);
    }

    [PostgresFact]
    public async Task OperatorCanCancelAfterInspectionOrNoShowWithReason()
    {
        var owner = await User("User"); var admin = await User("Admin");
        var declined = await Add(owner.Id); var absent = await Add(owner.Id);
        using var actor = await Login(admin.Phone);
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(declined) + "/inspection-performed", new { version = await Version(actor, declined), date })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, declined, await Version(actor, declined), reason: "Declined")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, absent, await Version(actor, absent), reason: "No show")).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var rows = await db.AppointmentStatusEvents.Where(e => e.AppointmentId == declined || e.AppointmentId == absent).ToListAsync();
        Assert.Single(rows, e => e.AppointmentId == declined && e.ToStatus == AppointmentStatus.Cancelled && e.Reason == "Declined");
        Assert.Single(rows, e => e.AppointmentId == absent && e.ToStatus == AppointmentStatus.Cancelled && e.Reason == "No show");
        var tasks = await scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>().GetContactTasksAsync(0, 10000, default);
        Assert.DoesNotContain(tasks.Items, t => t.AppointmentId == declined && t.Reason == ManualContactReason.AwaitingAgreement);
    }

    [PostgresFact]
    public async Task ImmediateAgreementRecordsInspectionWithSchedule()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id);
        using var actor = await Login(admin.Phone);
        Assert.Equal(HttpStatusCode.NoContent, (await Schedule(actor, id, await Version(actor, id))).StatusCode);
        var details = await Details(actor, id);
        Assert.Equal("Scheduled", details.GetProperty("status").GetString());
        Assert.True(details.GetProperty("inspectionPerformed").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, details.GetProperty("inspectionPerformedOn").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, details.GetProperty("repairPlan").ValueKind);
    }

    [PostgresFact]
    public async Task CorrectRegisteredDetailsEnforcesRoleCsrfVersionAndAccountContacts()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id, AppointmentStatus.InProgress);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        var original = await Details(actor, id); var version = original.GetProperty("version").GetUInt32();
        Assert.False(original.GetProperty("isGuest").GetBoolean());
        object Request(uint v) => new { version = v, make = "Corrected", model = "Model", vin = "1HGCM82633A123456", registrationNumber = "TEST-42", problemDescription = "Corrected problem" };
        using var forbidden = await customer.PutAsJsonAsync(Url(id) + "/details", Request(version));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        actor.DefaultRequestHeaders.Remove("RequestVerificationToken");
        using var csrf = await actor.PutAsJsonAsync(Url(id) + "/details", Request(version));
        Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode); await Token(actor);
        using var contacts = await actor.PutAsJsonAsync(Url(id) + "/details", new { version, make = "Corrected", model = "Model", vin = "1HGCM82633A123456", registrationNumber = "TEST-42", problemDescription = "Corrected problem", customerName = "Other", customerPhone = "+380000000001" });
        Assert.Equal(HttpStatusCode.BadRequest, contacts.StatusCode);
        using var success = await actor.PutAsJsonAsync(Url(id) + "/details", Request(version));
        Assert.Equal(HttpStatusCode.NoContent, success.StatusCode);
        using var stale = await actor.PutAsJsonAsync(Url(id) + "/details", Request(version));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var updated = await Details(actor, id);
        Assert.Equal("Corrected", updated.GetProperty("make").GetString());
        Assert.Equal(original.GetProperty("inspectionStartUtc").GetString(), updated.GetProperty("inspectionStartUtc").GetString());
        Assert.Equal(original.GetProperty("customerPhone").GetString(), updated.GetProperty("customerPhone").GetString());
        await using var scope = factory.Services.CreateAsyncScope();
        var audit = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().AdminAuditEvents.AsNoTracking()
            .SingleAsync(e => e.ObjectId == id.ToString() && e.Action == "AppointmentDetailsChanged");
        Assert.DoesNotContain("Corrected problem", audit.Details); Assert.DoesNotContain(owner.Phone, audit.Details);
    }

    [PostgresFact]
    public async Task CorrectGuestDetailsAddsVinAndUpdatesGuestContacts()
    {
        var admin = await User("Admin"); var id = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Appointments.Add(Appointment.ForGuest(id, admin.Id, "Guest", "+380000000001", PlanStart.AddSeconds(RandomNumberGenerator.GetInt32(1, 10_000_000)), null, "Old", "Model", "Issue", DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
        }
        using var actor = await Login(admin.Phone); var before = await Details(actor, id);
        Assert.True(before.GetProperty("isGuest").GetBoolean());
        using var response = await actor.PutAsJsonAsync(Url(id) + "/details", new { version = before.GetProperty("version").GetUInt32(), make = "New", model = "Model", vin = "1HGCM82633A123456", registrationNumber = "TEST-42", problemDescription = "Issue updated", customerName = "Guest updated", customerPhone = "0501234567" });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var updated = await Details(actor, id);
        Assert.Equal("1HGCM82633A123456", updated.GetProperty("vin").GetString());
        Assert.Equal("Guest updated", updated.GetProperty("customerName").GetString());
        Assert.Equal("+380501234567", updated.GetProperty("customerPhone").GetString());
        Assert.Equal(before.GetProperty("inspectionStartUtc").GetString(), updated.GetProperty("inspectionStartUtc").GetString());
    }

    [PostgresFact]
    public async Task RegistrationNumberIsOptionalWhenSchedulingAndRequiredWhenStarting()
    {
        var owner = await User("User"); var admin = await User("Admin");
        var id = await Add(owner.Id); var withNumber = await Add(owner.Id);
        using var actor = await Login(admin.Phone);
        Assert.Equal(HttpStatusCode.NoContent, (await Schedule(actor, id, await Version(actor, id))).StatusCode);
        var details = await Details(actor, id); Assert.Equal(JsonValueKind.Null, details.GetProperty("registrationNumber").ValueKind);
        var version = details.GetProperty("version").GetUInt32();
        using var missing = await actor.PostAsJsonAsync(Url(id) + "/transition", new { version, target = "InProgress" });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var blank = await actor.PostAsJsonAsync(Url(id) + "/transition", new { version, target = "InProgress", registrationNumber = "   " });
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        Assert.Equal("Scheduled", (await Details(actor, id)).GetProperty("status").GetString());
        using var start = await actor.PostAsJsonAsync(Url(id) + "/transition", new { version, target = "InProgress", registrationNumber = "  TEST-Ä 42  " });
        Assert.Equal(HttpStatusCode.NoContent, start.StatusCode);
        var started = await Details(actor, id);
        Assert.Equal("TEST-Ä 42", started.GetProperty("registrationNumber").GetString());
        Assert.Equal("1HGCM82633A123456", started.GetProperty("vin").GetString());
        Assert.Equal("InProgress", started.GetProperty("status").GetString());
        var startDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(PlanStart, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        using var schedule = await actor.PostAsJsonAsync(Url(withNumber) + "/schedule", new { version = await Version(actor, withNumber), price = 100m, start = startDate, durationDays = 1, inspectionPerformed = true, registrationNumber = "ZZ 12-34" });
        Assert.Equal(HttpStatusCode.NoContent, schedule.StatusCode);
        Assert.Equal("ZZ 12-34", (await Details(actor, withNumber)).GetProperty("registrationNumber").GetString());
        using var board = await actor.GetAsync("/api/admin/appointments?status=Scheduled&pageSize=100");
        Assert.Contains((await board.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == withNumber && item.GetProperty("registrationNumber").GetString() == "ZZ 12-34");
    }

    [PostgresFact]
    public async Task RegistrationNumberEditChecksRoleValidationAndVersion()
    {
        var owner = await User("User"); var admin = await User("Admin"); var super = await User("SuperAdmin");
        var id = await Add(owner.Id, AppointmentStatus.InProgress);
        using var actor = await Login(admin.Phone); using var supervisor = await Login(super.Phone); using var customer = await Login(owner.Phone);
        var version = await Version(actor, id);
        using var denied = await customer.PutAsJsonAsync(Url(id) + "/registration-number", new { version, registrationNumber = "TEST" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var bad = await actor.PutAsJsonAsync(Url(id) + "/registration-number", new { version, registrationNumber = "AB\nCD" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        using var tooLong = await actor.PutAsJsonAsync(Url(id) + "/registration-number", new { version, registrationNumber = new string('A', 33) });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        actor.DefaultRequestHeaders.Remove("RequestVerificationToken");
        using var noCsrf = await actor.PutAsJsonAsync(Url(id) + "/registration-number", new { version, registrationNumber = "TEST" });
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode); await Token(actor);
        using var edit = await supervisor.PutAsJsonAsync(Url(id) + "/registration-number", new { version, registrationNumber = "  ZZ-TEST  " });
        Assert.Equal(HttpStatusCode.NoContent, edit.StatusCode);
        using var stale = await actor.PutAsJsonAsync(Url(id) + "/registration-number", new { version, registrationNumber = "OTHER" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("ZZ-TEST", (await Details(actor, id)).GetProperty("registrationNumber").GetString());
        using var corrected = await actor.PutAsJsonAsync(Url(id) + "/registration-number", new { version = await Version(actor, id), registrationNumber = "TEST 123" });
        Assert.Equal(HttpStatusCode.NoContent, corrected.StatusCode);
        Assert.Equal("TEST 123", (await Details(actor, id)).GetProperty("registrationNumber").GetString());
    }

    [PostgresFact]
    public async Task CorrectionBackToScheduledRequiresNumberForReentryButLegacyWorkCanContinue()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id, AppointmentStatus.InProgress);
        var legacy = await Add(owner.Id, AppointmentStatus.InProgress);
        using var actor = await Login(admin.Phone);
        using var finishLegacy = await Transition(actor, legacy, await Version(actor, legacy), "AwaitingPayment");
        Assert.Equal(HttpStatusCode.NoContent, finishLegacy.StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(id, AppointmentStatus.Scheduled, AppointmentStatus.InProgress, admin.Id, DateTimeOffset.UtcNow.AddMinutes(-1)));
            await db.SaveChangesAsync();
        }
        var version = await Version(actor, id);
        using var correction = await actor.PostAsJsonAsync(Url(id) + "/correct-status", new { version, target = "Scheduled", reason = "Correction", confirmed = true });
        Assert.Equal(HttpStatusCode.NoContent, correction.StatusCode);
        version = await Version(actor, id);
        using var bypass = await actor.PostAsJsonAsync(Url(id) + "/correct-status", new { version, target = "InProgress", reason = "Correction", confirmed = true });
        Assert.Equal(HttpStatusCode.BadRequest, bypass.StatusCode);
        using var missing = await actor.PostAsJsonAsync(Url(id) + "/transition", new { version, target = "InProgress" });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var start = await actor.PostAsJsonAsync(Url(id) + "/transition", new { version, target = "InProgress", registrationNumber = "TEST-42" });
        Assert.Equal(HttpStatusCode.NoContent, start.StatusCode);
        Assert.Equal("TEST-42", (await Details(actor, id)).GetProperty("registrationNumber").GetString());
    }

    [PostgresFact]
    public async Task RestorationRejectsOccupiedSlotAllowsAnotherAndPreservesBothTimesAndCancellation()
    {
        var owner = await User("User"); var admin = await User("Admin");
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var schedules = scope.ServiceProvider.GetRequiredService<IInspectionScheduleService>();
        var old = await schedules.GetAsync(default);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var date = new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(20);
        Assert.Equal(ScheduleUpdateResult.Success, await schedules.UpdateAsync(old.Version, [new(date.DayOfWeek, new(9, 0), new(17, 0))], default));
        try
        {
            var slots = await actor.GetFromJsonAsync<JsonElement>($"/api/inspection-slots?date={date:yyyy-MM-dd}");
            var first = slots.GetProperty("slots")[0].GetProperty("startUtc").GetDateTimeOffset();
            var second = slots.GetProperty("slots")[1].GetProperty("startUtc").GetDateTimeOffset();
            async Task<Guid> Book(DateTimeOffset slot)
            {
                var result = await customer.PostAsJsonAsync("/api/appointments", new { inspectionStartUtc = slot, make = "Test", model = "Car", problemDescription = "Issue" });
                Assert.Equal(HttpStatusCode.Created, result.StatusCode); return (await result.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            }
            var id = await Book(first);
            Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, id, await Version(actor, id))).StatusCode);
            _ = await Book(first);
            var version = await Version(actor, id);
            object Restore(DateTimeOffset slot) => new { version, target = "AwaitingInspection", reason = "Mistake", confirmed = true, inspectionStartUtc = slot };
            Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", Restore(first))).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", Restore(DateTimeOffset.UtcNow.AddDays(-1)))).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", Restore(second))).StatusCode);
            var detail = await Details(actor, id); Assert.Equal(second, detail.GetProperty("inspectionStartUtc").GetDateTimeOffset());
            Assert.Contains(detail.GetProperty("history").EnumerateArray(), e => e.GetProperty("toStatus").GetString() == "Cancelled");
            var restored = Assert.Single(detail.GetProperty("history").EnumerateArray(), e => e.GetProperty("isCorrection").GetBoolean());
            Assert.Equal(first, restored.GetProperty("previousInspectionStartUtc").GetDateTimeOffset());
            Assert.Equal(second, restored.GetProperty("newInspectionStartUtc").GetDateTimeOffset());

            var freeSlot = slots.GetProperty("slots")[2].GetProperty("startUtc").GetDateTimeOffset();
            var one = await Book(freeSlot); Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, one, await Version(actor, one))).StatusCode);
            var two = await Book(freeSlot); Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, two, await Version(actor, two))).StatusCode);
            var oneVersion = await Version(actor, one); var twoVersion = await Version(actor, two);
            var attempts = await Task.WhenAll(
                actor.PostAsJsonAsync(Url(one) + "/correct-status", new { version = oneVersion, target = "AwaitingInspection", reason = "Mistake", confirmed = true, inspectionStartUtc = freeSlot }),
                actor.PostAsJsonAsync(Url(two) + "/correct-status", new { version = twoVersion, target = "AwaitingInspection", reason = "Mistake", confirmed = true, inspectionStartUtc = freeSlot }));
            Assert.Equal(1, attempts.Count(r => r.StatusCode == HttpStatusCode.NoContent));
            Assert.Equal(1, attempts.Count(r => r.StatusCode == HttpStatusCode.Conflict));

            var remainingSlots = await actor.GetFromJsonAsync<JsonElement>($"/api/inspection-slots?date={date:yyyy-MM-dd}");
            var inspectedSlot = remainingSlots.GetProperty("slots")[0].GetProperty("startUtc").GetDateTimeOffset();
            var inspected = await Book(inspectedSlot);
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(inspected) + "/inspection-performed", new { version = await Version(actor, inspected), date = today })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, inspected, await Version(actor, inspected))).StatusCode);
            var restoreInspected = new { version = await Version(actor, inspected), target = "AwaitingInspection", reason = "Mistake", confirmed = true, inspectionStartUtc = inspectedSlot };
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(inspected) + "/correct-status", restoreInspected)).StatusCode);
            await using var verifyScope = factory.Services.CreateAsyncScope();
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.False(await db.ScheduledReminders.AnyAsync(r => r.AppointmentId == inspected && r.ProcessedAtUtc == null));
        }
        finally { var current = await schedules.GetAsync(default); await schedules.UpdateAsync(current.Version, old.Intervals, default); }
    }

    [PostgresFact]
    public async Task RestoringInspectedOrderPreservesPastInspectionAndAwaitingAgreement()
    {
        var owner = await User("User"); var admin = await User("Admin");
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); var inspection = now.AddDays(-15);
        var performedOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now.AddDays(-14), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var id = Guid.NewGuid();
        await using (var setup = factory.Services.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var order = new Appointment(id, owner.Id, inspection, null, "Test", "Car", "Issue", inspection.AddDays(-1));
            order.RecordInspection(performedOn, admin.Id, now.AddDays(-13));
            db.Appointments.Add(order); await db.SaveChangesAsync();
        }
        using var actor = await Login(admin.Phone);
        Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, id, await Version(actor, id))).StatusCode);
        var version = await Version(actor, id);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", new { version, target = "Scheduled", reason = "Mistake", confirmed = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", new { version, target = "AwaitingInspection", reason = "Mistake", confirmed = true })).StatusCode);
        var detail = await Details(actor, id);
        Assert.True(detail.GetProperty("inspectionPerformed").GetBoolean());
        Assert.Equal(performedOn.ToString("yyyy-MM-dd"), detail.GetProperty("inspectionPerformedOn").GetString());
        Assert.Equal(inspection, detail.GetProperty("inspectionStartUtc").GetDateTimeOffset());
        Assert.Contains(detail.GetProperty("history").EnumerateArray(), e => e.GetProperty("toStatus").GetString() == "Cancelled");
        var correction = Assert.Single(detail.GetProperty("history").EnumerateArray(), e => e.GetProperty("isCorrection").GetBoolean());
        Assert.Equal(JsonValueKind.Null, correction.GetProperty("previousInspectionStartUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, correction.GetProperty("newInspectionStartUtc").ValueKind);
        await using var verify = factory.Services.CreateAsyncScope(); var verifiedDb = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await verifiedDb.ScheduledReminders.AnyAsync(r => r.AppointmentId == id && r.ProcessedAtUtc == null));
    }

    [PostgresFact]
    public async Task RestoringScheduledRepairRequiresCurrentAgreedDatesAndAvailableCapacity()
    {
        var owner = await User("User"); var admin = await User("Admin");
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); var inspection = now.AddDays(-30); var id = Guid.NewGuid();
        var performedOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now.AddDays(-29), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var nextStart = now.AddDays(60); var nextFinish = now.AddDays(62);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var order = new Appointment(id, owner.Id, inspection, null, "Test", "Car", "Issue", inspection.AddDays(-1));
        order.RecordInspection(performedOn, admin.Id, now.AddDays(-28));
        order.Schedule(new RepairPlan(id, 100m, now.AddDays(-20), now.AddDays(-18), now.AddDays(-27)), true);
        db.Appointments.Add(order);
        db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(id, AppointmentStatus.AwaitingInspection, AppointmentStatus.Scheduled, admin.Id, now.AddDays(-27)));
        var competitorId = Guid.NewGuid();
        var competitor = new Appointment(competitorId, owner.Id, now.AddDays(-40), null, "Test", "Other", "Issue", now.AddDays(-41));
        competitor.Schedule(new RepairPlan(competitorId, 100m, nextStart, nextFinish, now.AddDays(-1)), true);
        db.Appointments.Add(competitor);
        var capacity = await db.RepairCapacity.SingleAsync(); var previousCapacity = capacity.Workplaces;
        capacity.Workplaces = 1; await db.SaveChangesAsync();
        try
        {
            using var actor = await Login(admin.Phone);
            Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, id, await Version(actor, id))).StatusCode);
            var version = await Version(actor, id);
            object Restore(uint v) => new { version = v, target = "Scheduled", reason = "Mistake", confirmed = true };
            Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", Restore(version))).StatusCode);
            object Plan(bool agreed) => new { version, price = 100m, plannedStartUtc = nextStart, estimatedFinishUtc = nextFinish, customerAgreed = agreed };
            Assert.Equal(HttpStatusCode.Conflict, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(false))).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(true))).StatusCode);
            version = await Version(actor, id);
            Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", Restore(version))).StatusCode);
            Assert.Equal("Cancelled", (await Details(actor, id)).GetProperty("status").GetString());
            capacity.Workplaces = 10000; await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", Restore(version))).StatusCode);
            var restored = await Details(actor, id);
            Assert.Equal("Scheduled", restored.GetProperty("status").GetString());
            Assert.Equal(inspection, restored.GetProperty("inspectionStartUtc").GetDateTimeOffset());
            Assert.Equal(performedOn.ToString("yyyy-MM-dd"), restored.GetProperty("inspectionPerformedOn").GetString());
            Assert.Equal(nextStart, restored.GetProperty("repairPlan").GetProperty("plannedStartUtc").GetDateTimeOffset());
            Assert.Contains(restored.GetProperty("history").EnumerateArray(), e => e.GetProperty("toStatus").GetString() == "Cancelled");
            var correction = Assert.Single(restored.GetProperty("history").EnumerateArray(), e => e.GetProperty("isCorrection").GetBoolean());
            Assert.Equal(JsonValueKind.Null, correction.GetProperty("newInspectionStartUtc").ValueKind);
        }
        finally
        {
            await db.Entry(order).ReloadAsync();
            if (order.Status == AppointmentStatus.Scheduled) order.CancelByAdmin(true, "Test cleanup");
            competitor.CancelByAdmin(true, "Test cleanup"); capacity.Workplaces = previousCapacity; await db.SaveChangesAsync();
        }
    }

    [PostgresFact]
    public async Task RestoringInProgressRepairRequiresActualWorkplace()
    {
        var owner = await User("User"); var admin = await User("Admin");
        var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()); var id = Guid.NewGuid();
        var performedOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now.AddDays(-6), TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var order = new Appointment(id, owner.Id, now.AddDays(-7), null, "Test", "Car", "Issue", now.AddDays(-8));
        order.RecordInspection(performedOn, admin.Id, now.AddDays(-5));
        order.Schedule(new RepairPlan(id, 100m, now.AddDays(-4), now.AddDays(4), now.AddDays(-4)), true);
        order.StartRepair(); db.Appointments.Add(order);
        db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(id, AppointmentStatus.AwaitingInspection, AppointmentStatus.Scheduled, admin.Id, now.AddDays(-4)));
        db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(id, AppointmentStatus.Scheduled, AppointmentStatus.InProgress, admin.Id, now.AddDays(-3)));
        var otherId = Guid.NewGuid();
        var other = new Appointment(otherId, owner.Id, now.AddDays(-10), null, "Test", "Other", "Issue", now.AddDays(-11));
        other.Schedule(new RepairPlan(otherId, 100m, now.AddDays(-1), now.AddDays(5), now.AddDays(-1)), true);
        other.StartRepair(); db.Appointments.Add(other);
        var capacity = await db.RepairCapacity.SingleAsync(); var previousCapacity = capacity.Workplaces;
        capacity.Workplaces = 1; await db.SaveChangesAsync();
        try
        {
            using var actor = await Login(admin.Phone);
            Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, id, await Version(actor, id))).StatusCode);
            var version = await Version(actor, id);
            var restore = new { version, target = "InProgress", reason = "Mistake", confirmed = true };
            Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", restore)).StatusCode);
            Assert.Equal("Cancelled", (await Details(actor, id)).GetProperty("status").GetString());
            capacity.Workplaces = 10000; await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", restore)).StatusCode);
            var restored = await Details(actor, id);
            Assert.Equal("InProgress", restored.GetProperty("status").GetString());
            Assert.Equal(performedOn.ToString("yyyy-MM-dd"), restored.GetProperty("inspectionPerformedOn").GetString());
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/pause", new { version = restored.GetProperty("version").GetUInt32(), reason = "Parts", expectedReturn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(2), workplaceReleased = false })).StatusCode);
            var paused = await Details(actor, id); var expectedReturn = paused.GetProperty("activePause").GetProperty("expectedReturn").GetString();
            Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, id, paused.GetProperty("version").GetUInt32())).StatusCode);
            var restorePause = new { version = await Version(actor, id), target = "Paused", reason = "Mistake", confirmed = true };
            capacity.Workplaces = 1; await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", restorePause)).StatusCode);
            capacity.Workplaces = 10000; await db.SaveChangesAsync();
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", restorePause)).StatusCode);
            var restoredPause = await Details(actor, id);
            Assert.Equal("Paused", restoredPause.GetProperty("status").GetString());
            Assert.Equal(expectedReturn, restoredPause.GetProperty("activePause").GetProperty("expectedReturn").GetString());
        }
        finally
        {
            await db.Entry(order).ReloadAsync();
            if (order.Status is AppointmentStatus.InProgress or AppointmentStatus.Paused)
                order.CancelByAdmin(true, "Test cleanup");
            var activePause = await db.RepairPauses.SingleOrDefaultAsync(p => p.AppointmentId == id && p.EndedAtUtc == null);
            activePause?.End(admin.Id, DateTimeOffset.UtcNow);
            other.CancelByAdmin(true, "Test cleanup"); capacity.Workplaces = previousCapacity; await db.SaveChangesAsync();
        }
    }

    [PostgresFact]
    public async Task CorrectingBackToPausedPreservesExpectedReturnAndPauseHistory()
    {
        var owner = await User("User"); var admin = await User("SuperAdmin"); var id = await Add(owner.Id, AppointmentStatus.InProgress);
        using var actor = await Login(admin.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var previous = capacity.Workplaces; capacity.Workplaces = 1000; await db.SaveChangesAsync();
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/pause", new { version = await Version(actor, id), reason = "Parts", expectedReturn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(10), workplaceReleased = true })).StatusCode);
            var paused = await Details(actor, id); var original = paused.GetProperty("activePause").GetProperty("expectedReturn").GetString();
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/resume", new { version = paused.GetProperty("version").GetUInt32() })).StatusCode);
            var correction = new { version = await Version(actor, id), target = "Paused", reason = "Resumed by mistake", confirmed = true };
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", correction)).StatusCode);
            var restored = await Details(actor, id); Assert.Equal(original, restored.GetProperty("activePause").GetProperty("expectedReturn").GetString());
            Assert.Equal(2, restored.GetProperty("pauseHistory").GetArrayLength());
            Assert.Equal("Paused", restored.GetProperty("status").GetString());
        }
        finally { capacity.Workplaces = previous; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task CorrectionToInProgressRejectsOccupiedWorkplacesWithoutChangingHistory()
    {
        var owner = await User("User"); var admin = await User("Admin");
        var id = await Add(owner.Id, AppointmentStatus.AwaitingPayment); _ = await Add(owner.Id, AppointmentStatus.InProgress);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(id, AppointmentStatus.InProgress, AppointmentStatus.AwaitingPayment, admin.Id, DateTimeOffset.UtcNow.AddMinutes(-1)));
        var capacity = await db.RepairCapacity.SingleAsync(); var old = capacity.Workplaces;
        capacity.Workplaces = await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress) +
            await db.RepairPauses.CountAsync(p => p.EndedAtUtc == null && !p.WorkplaceReleased);
        await db.SaveChangesAsync();
        try
        {
            var version = await Version(actor, id);
            var correction = new { version, target = "InProgress", reason = "Wrong stage", confirmed = true };
            Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync(Url(id) + "/correct-status", correction)).StatusCode);
            actor.DefaultRequestHeaders.Remove("RequestVerificationToken");
            Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", correction)).StatusCode);
            await Token(actor);
            Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/correct-status", correction)).StatusCode);
            Assert.Equal("AwaitingPayment", (await Details(actor, id)).GetProperty("status").GetString());
            Assert.False(await db.AppointmentStatusEvents.AnyAsync(e => e.AppointmentId == id && e.IsCorrection));
        }
        finally { capacity.Workplaces = old; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task PriceChangeRequiresReasonAndOnlyOwnerSeesIt()
    {
        var owner = await User("User"); var outsider = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone); using var other = await Login(outsider.Phone);
        var version = await Version(actor, id);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", new { version, price = 100m, plannedStartUtc = PlanStart, estimatedFinishUtc = PlanStart.AddDays(1) })).StatusCode);
        object Change(string reason) => new { version, price = 200m, plannedStartUtc = PlanStart, estimatedFinishUtc = PlanStart.AddDays(1), priceReason = reason };
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", Change("  "))).StatusCode);
        Assert.Equal(version, await Version(actor, id));
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", Change("Additional work"))).StatusCode);
        var own = await customer.GetFromJsonAsync<JsonElement>($"/api/appointments/my/{id}");
        Assert.Equal(200m, own.GetProperty("repairPlan").GetProperty("agreedPrice").GetDecimal());
        Assert.Equal("Additional work", Assert.Single(own.GetProperty("priceChanges").EnumerateArray()).GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/appointments/my/{id}")).StatusCode);
    }

    [PostgresFact]
    public async Task PauseBufferApiEnforcesBoundsAndPersistsValidValues()
    {
        var admin = await User("Admin"); using var actor = await Login(admin.Phone);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var original = (await db.RepairCapacity.AsNoTracking().SingleAsync()).PauseBufferDays;
        try
        {
            foreach (var valid in new[] { 1, 15 })
            {
                Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync("/api/admin/repair-planning/pause-buffer", new { days = valid })).StatusCode);
                var overview = await actor.GetFromJsonAsync<JsonElement>("/api/admin/repair-planning");
                Assert.Equal(valid, overview.GetProperty("pauseBufferDays").GetInt32());
            }
            foreach (var invalid in new[] { 0, 16 })
            {
                Assert.Equal(HttpStatusCode.BadRequest, (await actor.PutAsJsonAsync("/api/admin/repair-planning/pause-buffer", new { days = invalid })).StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync($"/api/admin/repair-planning/{Guid.NewGuid()}/accept-earlier", new { version = 1, pauseId = Guid.NewGuid(), customerAgreed = true, start = "2090-01-01", pauseBufferDays = invalid, pauseReturn = "2090-01-15" })).StatusCode);
            }
        }
        finally { await actor.PutAsJsonAsync("/api/admin/repair-planning/pause-buffer", new { days = original }); }
    }

    [PostgresFact]
    public async Task RepairPlanningRequiresAdministratorAndAntiforgeryToken()
    {
        var owner = await User("User"); var admin = await User("Admin");
        var id = await Add(owner.Id, AppointmentStatus.InProgress);
        using var customer = await Login(owner.Phone); using var actor = await Login(admin.Phone); using var anonymous = Client();
        var version = await Version(actor, id);
        var pause = new { version, reason = "Parts", expectedReturn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(10), workplaceReleased = true };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/repair-planning")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/admin/repair-planning")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PutAsJsonAsync("/api/admin/repair-planning/pause-buffer", new { days = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync(Url(id) + "/pause", pause)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync($"/api/admin/repair-planning/{id}/accept-earlier", new { version, customerAgreed = true })).StatusCode);
        actor.DefaultRequestHeaders.Remove("RequestVerificationToken");
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PutAsJsonAsync("/api/admin/repair-planning/pause-buffer", new { days = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(Url(id) + "/pause", pause)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync($"/api/admin/repair-planning/{id}/delay", new { version, finish = "2027-01-01", confirmationToken = new string('A', 64), confirmed = true })).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(AppointmentStatus.InProgress, (await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).Status);
        Assert.False(await db.RepairPauses.AnyAsync(p => p.AppointmentId == id));
    }

    [PostgresFact]
    public async Task PauseRetainsHistoryAndOnlyReleasedPlaceChangesActualLoad()
    {
        var owner = await User("User"); var admin = await User("Admin");
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        foreach (var released in new[] { false, true })
        {
            var id = await Add(owner.Id, AppointmentStatus.InProgress);
            await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var before = await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress) +
                await db.RepairPauses.CountAsync(p => p.EndedAtUtc == null && !p.WorkplaceReleased);
            var version = await Version(actor, id);
            var denied = await customer.PostAsJsonAsync(Url(id) + "/pause", new { version, reason = "Parts", expectedReturn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(10), workplaceReleased = released });
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/pause", new { version, reason = "Parts", expectedReturn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(10), workplaceReleased = released })).StatusCode);
            var detail = await Details(actor, id); Assert.Equal("Paused", detail.GetProperty("status").GetString());
            var pause = detail.GetProperty("activePause"); Assert.Equal("Parts", pause.GetProperty("reason").GetString());
            Assert.Equal(released, pause.GetProperty("workplaceReleased").GetBoolean());
            Assert.Equal(10, DateOnly.Parse(pause.GetProperty("expectedReturn").GetString()!).DayNumber - DateOnly.Parse(pause.GetProperty("startedOn").GetString()!).DayNumber);
            var after = await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress) +
                await db.RepairPauses.CountAsync(p => p.EndedAtUtc == null && !p.WorkplaceReleased);
            Assert.Equal(before - (released ? 1 : 0), after);
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/resume", new { version = detail.GetProperty("version").GetUInt32() })).StatusCode);
            var history = await db.RepairPauses.AsNoTracking().SingleAsync(p => p.AppointmentId == id);
            Assert.NotNull(history.EndedAtUtc); Assert.Equal(admin.Id, history.EndedById);
        }
    }

    [PostgresFact]
    public async Task PauseReturnDelayAndResumeNotifyTheOwnerOncePerOperation()
    {
        var owner = await User("User"); var outsider = await User("User"); var admin = await User("Admin");
        var id = await Add(owner.Id, AppointmentStatus.InProgress);
        using var actor = await Login(admin.Phone);
        var version = await Version(actor, id);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/pause", new { version, reason = "Parts", expectedReturn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(3), workplaceReleased = false })).StatusCode);
        var paused = await Details(actor, id);
        var expectedReturn = DateOnly.Parse(paused.GetProperty("activePause").GetProperty("expectedReturn").GetString()!).AddDays(1);
        version = paused.GetProperty("version").GetUInt32();
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(Url(id) + "/pause/expected-return", new { version, expectedReturn })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PutAsJsonAsync(Url(id) + "/pause/expected-return", new { version, expectedReturn })).StatusCode);
        var extended = await Details(actor, id);
        var current = extended.GetProperty("repairPlan").GetProperty("forecastFinishUtc").GetDateTimeOffset();
        var finish = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(current, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(1);
        var preview = await actor.GetFromJsonAsync<JsonElement>($"/api/admin/repair-planning/{id}/delay-preview?finish={finish:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync($"/api/admin/repair-planning/{id}/delay", new { version = extended.GetProperty("version").GetUInt32(), finish, confirmationToken = preview.GetProperty("confirmationToken").GetString(), confirmed = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/resume", new { version = await Version(actor, id) })).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var notes = await db.Notifications.AsNoTracking().Where(n => n.AppointmentId == id && n.Audience == NotificationAudience.Personal).ToListAsync();
        Assert.Single(notes, n => n.RecipientId == owner.Id && n.Type == "AppointmentPaused");
        Assert.Single(notes, n => n.RecipientId == owner.Id && n.Type == "RepairPauseReturnChanged");
        Assert.Single(notes, n => n.RecipientId == owner.Id && n.Type == "RepairPlanChanged");
        var resumed = Assert.Single(notes, n => n.RecipientId == owner.Id && n.Type == "AppointmentInProgress");
        Assert.Equal("Роботу відновлено", resumed.Title);
        Assert.DoesNotContain(notes, n => n.RecipientId == outsider.Id);
    }

    [PostgresFact]
    public async Task RepairConflictApiKeepsCustomerAgreementUntilConfirmed()
    {
        var owner = await User("User"); var admin = await User("Admin");
        var simulatedNow = new DateTimeOffset(5001, 1, 1, 10, 0, 0, TimeSpan.Zero);
        using var isolatedClockFactory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddSingleton<TimeProvider>(new Microsoft.Extensions.Time.Testing.FakeTimeProvider(simulatedNow))));
        async Task<HttpClient> LoginWithClock(string phone)
        {
            var client = isolatedClockFactory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
            await Token(client);
            Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/auth/login", new { phone, password = Password })).StatusCode);
            await Token(client); return client;
        }
        using var actor = await LoginWithClock(admin.Phone); using var customer = await LoginWithClock(owner.Phone);
        await using var scope = isolatedClockFactory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var previous = capacity.Workplaces;
        capacity.Workplaces = 1; await db.SaveChangesAsync();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(simulatedNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var start = today.AddMonths(9);
        var oldStart = AutoBodyService.Infrastructure.Appointments.RepairCapacityStore.MidnightUtc(start);
        var blocker = new Appointment(Guid.NewGuid(), owner.Id, PlanStart.AddYears(3), null, "Test", "Blocker", "Issue", DateTimeOffset.UtcNow.AddDays(-2));
        blocker.Schedule(new RepairPlan(blocker.Id, 100, AutoBodyService.Infrastructure.Appointments.RepairCapacityStore.MidnightUtc(start.AddDays(-2)), AutoBodyService.Infrastructure.Appointments.RepairCapacityStore.MidnightUtc(start.AddDays(1)), DateTimeOffset.UtcNow.AddDays(-1), true), true); blocker.StartRepair();
        var order = new Appointment(Guid.NewGuid(), owner.Id, PlanStart.AddYears(4), null, "Test", "Conflict", "Issue", DateTimeOffset.UtcNow.AddDays(-2));
        order.Schedule(new RepairPlan(order.Id, 100, oldStart, AutoBodyService.Infrastructure.Appointments.RepairCapacityStore.MidnightUtc(start.AddDays(2)), DateTimeOffset.UtcNow.AddDays(-1), true), true);
        db.Appointments.AddRange(blocker, order); await db.SaveChangesAsync();
        try
        {
            var path = $"/api/admin/repair-planning/{order.Id}";
            var preview = await actor.GetFromJsonAsync<JsonElement>(path + "/reschedule-preview");
            var candidate = preview.GetProperty("alternativeStart").GetString(); Assert.NotNull(candidate);
            var version = preview.GetProperty("version").GetUInt32();
            var before = await Details(customer, order.Id);
            Assert.Equal(oldStart, before.GetProperty("repairPlan").GetProperty("plannedStartUtc").GetDateTimeOffset());
            Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(path + "/reschedule", new { version, start = candidate, customerAgreed = false })).StatusCode);
            Assert.Equal(oldStart, (await Details(customer, order.Id)).GetProperty("repairPlan").GetProperty("plannedStartUtc").GetDateTimeOffset());
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(path + "/reschedule", new { version, start = candidate, customerAgreed = true })).StatusCode);
            var after = await Details(customer, order.Id);
            Assert.Equal(DateOnly.Parse(candidate!), AutoBodyService.Infrastructure.Appointments.RepairCapacityStore.LocalDate(after.GetProperty("repairPlan").GetProperty("plannedStartUtc").GetDateTimeOffset()));
            Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(path + "/reschedule", new { version, start = candidate, customerAgreed = true })).StatusCode);
        }
        finally
        {
            db.ChangeTracker.Clear();
            foreach (var item in await db.Appointments.Where(a => a.Id == blocker.Id || a.Id == order.Id).ToListAsync())
                if (item.Status is AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused) item.CancelByAdmin(true, "Test cleanup");
            (await db.RepairCapacity.SingleAsync()).Workplaces = previous;
            await db.SaveChangesAsync();
        }
    }

    [PostgresFact]
    public async Task ConcurrentResumeAndStartCannotOccupyTheLastPlaceTwice()
    {
        var owner = await User("User"); var admin = await User("Admin"); var secondAdmin = await User("SuperAdmin");
        var pausedId = await Add(owner.Id, AppointmentStatus.InProgress); var candidateId = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var first = await Login(admin.Phone); using var second = await Login(secondAdmin.Phone);
        Assert.Equal(HttpStatusCode.NoContent, (await first.PostAsJsonAsync(Url(pausedId) + "/pause", new { version = await Version(first, pausedId), reason = "Parts", expectedReturn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(10), workplaceReleased = true })).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var previous = capacity.Workplaces; var previousExtra = capacity.AdditionalOrders;
        capacity.Workplaces = await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress) +
            await db.RepairPauses.CountAsync(p => p.EndedAtUtc == null && !p.WorkplaceReleased) + 1;
        capacity.AdditionalOrders = 0; await db.SaveChangesAsync();
        try
        {
            var pauseVersion = await Version(first, pausedId); var candidateVersion = await Version(second, candidateId);
            var results = await Task.WhenAll(first.PostAsJsonAsync(Url(pausedId) + "/resume", new { version = pauseVersion }), Transition(second, candidateId, candidateVersion, "InProgress"));
            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.NoContent));
            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        }
        finally { capacity.Workplaces = previous; capacity.AdditionalOrders = previousExtra; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task ParallelSchedulesForLastPlaceHaveOneWinnerAndPreserveLoser()
    {
        var owner = await User("User"); var admin = await User("Admin"); var other = await User("SuperAdmin");
        var firstId = await Add(owner.Id); var secondId = await Add(owner.Id);
        using var first = await Login(admin.Phone); using var second = await Login(other.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var item = await db.RepairCapacity.SingleAsync(); var previous = item.Workplaces;
        var local = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var start = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, local).DateTime).AddDays(100);
        var workload = scope.ServiceProvider.GetRequiredService<IRepairCapacity>();
        var firstDay = await workload.OverviewAsync(start, default);
        var secondDay = await workload.OverviewAsync(start.AddDays(1), default);
        var concurrent = Math.Max(firstDay.Days.Single(d => d.Date == start).Reserved,
            secondDay.Days.Single(d => d.Date == start.AddDays(1)).Reserved);
        item.Workplaces = concurrent + 1; await db.SaveChangesAsync();
        try
        {
            var v1 = await Version(first, firstId); var v2 = await Version(second, secondId);
            object Body(uint version) => new { version, start, durationDays = 1, price = 123.45m, inspectionPerformed = true };
            var responses = await Task.WhenAll(first.PostAsJsonAsync(Url(firstId) + "/schedule", Body(v1)), second.PostAsJsonAsync(Url(secondId) + "/schedule", Body(v2)));
            Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.NoContent));
            Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
            var rows = await db.Appointments.AsNoTracking().Include(a => a.RepairPlan).Where(a => a.Id == firstId || a.Id == secondId).ToListAsync();
            Assert.Single(rows, a => a.Status == AppointmentStatus.Scheduled && a.RepairPlan != null && a.InspectionPerformed);
            Assert.Single(rows, a => a.Status == AppointmentStatus.AwaitingInspection && a.RepairPlan == null && !a.InspectionPerformed);
            Assert.Single(await db.AppointmentStatusEvents.Where(e => (e.AppointmentId == firstId || e.AppointmentId == secondId) && e.ToStatus == AppointmentStatus.Scheduled).ToListAsync());
        }
        finally { item.Workplaces = previous; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task ScheduleEnforcesKyivHorizonAndAuthorization()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id);
        using var customer = await Login(owner.Phone); using var actor = await Login(admin.Phone); using var anonymous = Client();
        var version = await Version(actor, id);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
        object Body(DateOnly start) => new { version, start, durationDays = 10, price = 10m, inspectionPerformed = true };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/repair-capacity?date=" + today)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/admin/repair-capacity?date=" + today)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync(Url(id) + "/schedule", Body(today))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PutAsJsonAsync("/api/admin/repair-capacity", new { workplaces = 1 })).StatusCode);
        actor.DefaultRequestHeaders.Remove("RequestVerificationToken");
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PutAsJsonAsync("/api/admin/repair-capacity", new { workplaces = 1 })).StatusCode);
        await Token(actor);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(Url(id) + "/schedule", Body(today.AddYears(1).AddDays(1)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(Url(id) + "/schedule", Body(today.AddDays(-1)))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/schedule", Body(today.AddYears(1)))).StatusCode);
        var detail = await Details(actor, id);
        Assert.Equal("Scheduled", detail.GetProperty("status").GetString());
        Assert.True(detail.GetProperty("repairPlan").GetProperty("calendarDatesOnly").GetBoolean());
        var finish = detail.GetProperty("repairPlan").GetProperty("estimatedFinishUtc").GetDateTimeOffset();
        Assert.Equal(today.AddYears(1).AddDays(9), DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(finish, zone).DateTime));
        var initialStart = detail.GetProperty("repairPlan").GetProperty("plannedStartUtc").GetDateTimeOffset();
        var correction = new { version = detail.GetProperty("version").GetUInt32(), price = 10m, plannedStartUtc = initialStart.AddDays(2), estimatedFinishUtc = finish.AddDays(2), inspectionPerformed = true, customerAgreed = true };
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", correction)).StatusCode);
    }

    [PostgresFact]
    public async Task EarlyActualStartAppearsInTodaysPlannedWorkloadWithoutChangingAgreement()
    {
        var owner = await User("User");
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = scope.ServiceProvider.GetRequiredService<IRepairCapacity>();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var before = await capacity.OverviewAsync(today, default);
        var id = await Add(owner.Id, AppointmentStatus.InProgress);
        try
        {
            var after = await capacity.OverviewAsync(today, default);
            Assert.Equal(before.Days.Single(d => d.Date == today).Reserved + 1, after.Days.Single(d => d.Date == today).Reserved);
            Assert.Equal(before.InProgress + 1, after.InProgress);
            var order = await db.Appointments.AsNoTracking().Include(a => a.RepairPlan).SingleAsync(a => a.Id == id);
            Assert.Equal(PlanStart.ToUnixTimeMilliseconds(), order.RepairPlan!.PlannedStartUtc.ToUnixTimeMilliseconds());
        }
        finally { var order = await db.Appointments.SingleAsync(a => a.Id == id); order.FinishRepair(); await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task ActualPlaceIsFreedOnlyWhenRepairLeavesInProgress()
    {
        var owner = await User("User"); var admin = await User("Admin");
        var firstId = await Add(owner.Id, AppointmentStatus.Scheduled); var secondId = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var actor = await Login(admin.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var previous = capacity.Workplaces; var previousExtra = capacity.AdditionalOrders;
        var occupied = await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress);
        capacity.Workplaces = occupied + 1; capacity.AdditionalOrders = 0; await db.SaveChangesAsync();
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await Transition(actor, firstId, await Version(actor, firstId), "InProgress")).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, secondId, await Version(actor, secondId), "InProgress")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Transition(actor, firstId, await Version(actor, firstId), "AwaitingPayment")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Transition(actor, secondId, await Version(actor, secondId), "InProgress")).StatusCode);
        }
        finally { capacity.Workplaces = previous; capacity.AdditionalOrders = previousExtra; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task ParallelStartsForLastPhysicalPlaceHaveOneWinner()
    {
        var owner = await User("User"); var admin = await User("Admin"); var other = await User("SuperAdmin");
        var firstId = await Add(owner.Id, AppointmentStatus.Scheduled); var secondId = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var first = await Login(admin.Phone); using var second = await Login(other.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var previous = capacity.Workplaces; var previousExtra = capacity.AdditionalOrders;
        capacity.Workplaces = (await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress)) + 1;
        capacity.AdditionalOrders = 0;
        await db.SaveChangesAsync();
        try
        {
            var v1 = await Version(first, firstId); var v2 = await Version(second, secondId);
            var results = await Task.WhenAll(Transition(first, firstId, v1, "InProgress"), Transition(second, secondId, v2, "InProgress"));
            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.NoContent));
            Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
            var states = await db.Appointments.AsNoTracking().Where(a => a.Id == firstId || a.Id == secondId).Select(a => a.Status).ToListAsync();
            Assert.Contains(AppointmentStatus.Scheduled, states); Assert.Contains(AppointmentStatus.InProgress, states);
        }
        finally { capacity.Workplaces = previous; capacity.AdditionalOrders = previousExtra; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task ExtraWorkplaceLimitMarksLatestOrderAndClearsAfterRelease()
    {
        var owner = await User("User"); var admin = await User("Admin");
        var first = await Add(owner.Id, AppointmentStatus.Scheduled); var extra = await Add(owner.Id, AppointmentStatus.Scheduled); var blocked = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var actor = await Login(admin.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var previous = capacity.Workplaces; var previousExtra = capacity.AdditionalOrders;
        var existing = await db.Appointments.AsNoTracking().Where(a => a.Status == AppointmentStatus.InProgress || a.Status == AppointmentStatus.Paused)
            .Select(a => new { a.Id, a.Status }).ToListAsync();
        var existingIds = existing.Select(x => x.Id).ToArray();
        await db.Appointments.Where(a => existingIds.Contains(a.Id)).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, AppointmentStatus.Cancelled));
        capacity.Workplaces = 1; capacity.AdditionalOrders = 1; await db.SaveChangesAsync();
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await Transition(actor, first, await Version(actor, first), "InProgress")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Transition(actor, extra, await Version(actor, extra), "InProgress")).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, blocked, await Version(actor, blocked), "InProgress")).StatusCode);
            var overview = scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>();
            var filter = new AdminAppointmentFilter(AppointmentStatus.InProgress, null, null, null, "inspection", false, 1, 5000, true);
            var page = await overview.GetAppointmentsAsync(filter, default);
            Assert.False(page.Items.Single(x => x.Id == first).IsOverCapacity);
            Assert.True(page.Items.Single(x => x.Id == extra).IsOverCapacity);
            Assert.Equal(HttpStatusCode.NoContent, (await Transition(actor, first, await Version(actor, first), "AwaitingPayment")).StatusCode);
            page = await overview.GetAppointmentsAsync(filter, default);
            Assert.False(page.Items.Single(x => x.Id == extra).IsOverCapacity);
        }
        finally
        {
            capacity.Workplaces = previous; capacity.AdditionalOrders = previousExtra; await db.SaveChangesAsync();
            foreach (var group in existing.GroupBy(x => x.Status))
            {
                var ids = group.Select(x => x.Id).ToArray();
                await db.Appointments.Where(a => ids.Contains(a.Id)).ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, group.Key));
            }
        }
    }

    [PostgresFact]
    public async Task ConcurrentStartsCompeteForLastExtraOrder()
    {
        var owner = await User("User"); var admin = await User("Admin"); var other = await User("SuperAdmin");
        var occupiedId = await Add(owner.Id, AppointmentStatus.InProgress);
        var firstId = await Add(owner.Id, AppointmentStatus.Scheduled); var secondId = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var first = await Login(admin.Phone); using var second = await Login(other.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var previous = capacity.Workplaces; var previousExtra = capacity.AdditionalOrders;
        capacity.Workplaces = await db.Appointments.CountAsync(a => a.Status == AppointmentStatus.InProgress ||
            a.Status == AppointmentStatus.Paused && db.RepairPauses.Any(p => p.AppointmentId == a.Id && p.EndedAtUtc == null && !p.WorkplaceReleased));
        capacity.AdditionalOrders = 1; await db.SaveChangesAsync();
        try
        {
            var v1 = await Version(first, firstId); var v2 = await Version(second, secondId);
            var results = await Task.WhenAll(Transition(first, firstId, v1, "InProgress"), Transition(second, secondId, v2, "InProgress"));
            Assert.Single(results, response => response.StatusCode == HttpStatusCode.NoContent);
            Assert.Single(results, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally
        {
            capacity.Workplaces = previous; capacity.AdditionalOrders = previousExtra;
            foreach (var order in await db.Appointments.Where(a => a.Id == occupiedId || a.Id == firstId || a.Id == secondId).ToListAsync())
                if (order.Status == AppointmentStatus.InProgress) order.FinishRepair();
            await db.SaveChangesAsync();
        }
    }

    [PostgresFact]
    public async Task CapacityCanReflectRealityWhenExistingPlansExceedIt()
    {
        var owner = await User("User"); var admin = await User("Admin");
        await Add(owner.Id, AppointmentStatus.Scheduled); await Add(owner.Id, AppointmentStatus.Scheduled);
        using var actor = await Login(admin.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var previous = capacity.Workplaces;
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync("/api/admin/repair-capacity", new { workplaces = 1 })).StatusCode);
            Assert.Contains(await db.AdminAuditEvents.AsNoTracking().Where(e => e.Action == "RepairCapacityChanged").ToListAsync(), e => e.ActorId == admin.Id);
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(PlanStart, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
            var result = await actor.GetFromJsonAsync<JsonElement>("/api/admin/repair-capacity?date=" + date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(1, result.GetProperty("workplaces").GetInt32());
            var day = Assert.Single(result.GetProperty("days").EnumerateArray(), x => x.GetProperty("date").GetDateTime().Date == date.ToDateTime(TimeOnly.MinValue));
            Assert.True(day.GetProperty("reserved").GetInt32() >= 2);
            var id = await Add(owner.Id);
            Assert.Equal(HttpStatusCode.Conflict, (await Schedule(actor, id, await Version(actor, id))).StatusCode);
        }
        finally { capacity.Workplaces = previous; db.Entry(capacity).Property(x => x.Workplaces).IsModified = true; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task ExactRepairPriceRoundTripsAndUnrepresentableInputIsAtomic()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        async Task<HttpResponseMessage> Save(uint version, string literal)
        {
            var body = $"{{\"version\":{version},\"price\":{literal},\"plannedStartUtc\":\"{PlanStart:O}\",\"estimatedFinishUtc\":\"{PlanStart.AddDays(1):O}\",\"inspectionPerformed\":true,\"priceReason\":\"Additional work\"}}";
            return await actor.PutAsync(Url(id) + "/repair-plan", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        }
        foreach (var literal in new[] { "0", "0.01", "1", "123.45", "999999.99", "9007199254740993.01", "79228162514264337593543950335", "0.0000000000000000000000000001", "1e-28", "1e2", "1.00000000000000000000000000000", "7922816251426433759354395033.5" })
        {
            var version = await Version(actor, id);
            Assert.Equal(HttpStatusCode.NoContent, (await Save(version, literal)).StatusCode);
            var expected = decimal.Parse(literal, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
            var detail = await Details(actor, id);
            Assert.Equal(expected, detail.GetProperty("repairPlan").GetProperty("agreedPrice").GetDecimal());
            Assert.False(detail.GetProperty("repairPlan").GetProperty("calendarDatesOnly").GetBoolean());
            Assert.Equal(expected, decimal.Parse(detail.GetProperty("repairPlan").GetProperty("agreedPriceExact").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(expected, (await db.Set<RepairPlan>().AsNoTracking().SingleAsync(x => x.AppointmentId == id)).AgreedPrice);
        }
        var before = await Details(actor, id); var beforeVersion = before.GetProperty("version").GetUInt32();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var auditCount = await db.AdminAuditEvents.CountAsync(x => x.ObjectId == id.ToString());
            var historyCount = await db.AppointmentStatusEvents.CountAsync(x => x.AppointmentId == id);
            foreach (var invalid in new[] { "0.12345678901234567890123456789", "79228162514264337593543950336", "0.00000000000000000000000000001", "1e-29", "1e29", "-1", "null", "\"1.2\"" })
                Assert.Equal(HttpStatusCode.BadRequest, (await Save(beforeVersion, invalid)).StatusCode);
            Assert.Equal(auditCount, await db.AdminAuditEvents.CountAsync(x => x.ObjectId == id.ToString()));
            Assert.Equal(historyCount, await db.AppointmentStatusEvents.CountAsync(x => x.AppointmentId == id));
            Assert.Equal(7922816251426433759354395033.5m, (await db.Set<RepairPlan>().AsNoTracking().SingleAsync(x => x.AppointmentId == id)).AgreedPrice);
        }
        Assert.Equal(beforeVersion, await Version(actor, id));
        var own = await (await customer.GetAsync($"/api/appointments/my/{id}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("7922816251426433759354395033.5", own.GetProperty("repairPlan").GetProperty("agreedPriceExact").GetString());
        var list = await (await customer.GetAsync("/api/appointments/my")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(list.EnumerateArray(), x => x.GetProperty("id").GetGuid() == id && x.GetProperty("repairPlan").GetProperty("agreedPriceExact").GetString() == "7922816251426433759354395033.5");
        var board = await (await actor.GetAsync("/api/admin/appointments?status=Scheduled&search=" + Uri.EscapeDataString(owner.Phone))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(board.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == id && x.GetProperty("repairPlan").GetProperty("agreedPriceExact").GetString() == "7922816251426433759354395033.5");
    }

    [PostgresFact]
    public async Task ExactPriceConcurrentCorrectionsHaveOneWinnerAndOneConflict()
    {
        var owner = await User("User"); var admin = await User("Admin"); var otherAdmin = await User("Admin"); var id = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var first = await Login(admin.Phone); using var second = await Login(otherAdmin.Phone);
        Assert.Equal(HttpStatusCode.NoContent, (await first.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(await Version(first, id), price: 123.45m))).StatusCode);
        var version = await Version(first, id);
        var results = await Task.WhenAll(first.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(version, price: 9007199254740993.01m)),
            second.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(version, price: 9007199254740993.02m)));
        Assert.Equal(1, results.Count(x => x.StatusCode == HttpStatusCode.NoContent));
        Assert.Equal(1, results.Count(x => x.StatusCode == HttpStatusCode.Conflict));
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var price = (await db.Set<RepairPlan>().SingleAsync(x => x.AppointmentId == id)).AgreedPrice;
        Assert.Equal(results[0].StatusCode == HttpStatusCode.NoContent ? 9007199254740993.01m : 9007199254740993.02m, price);
        var audits = await db.AdminAuditEvents.Where(x => x.ObjectId == id.ToString() && x.Action == "RepairPlanChanged").OrderBy(x => x.OccurredAtUtc).ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.Equal(admin.Id, audits[0].ActorId);
        Assert.Equal(results[0].StatusCode == HttpStatusCode.NoContent ? admin.Id : otherAdmin.Id, audits[1].ActorId);
    }

    [PostgresFact]
    public async Task RealApiPersistsGuardedLifecycleAuditAndPaymentHandover()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        var version = await Version(actor, id);
        Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, id, version, "Cancelled")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, id, version, "Scheduled", inspection: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(version, false))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(version, price: -1m))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", new { version, price = 5, plannedStartUtc = PlanStart, estimatedFinishUtc = PlanStart.AddDays(-1), inspectionPerformed = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", new { version, price = 5, plannedStartUtc = PlanStart, estimatedFinishUtc = PlanStart, inspectionPerformed = true, status = "Completed" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Schedule(actor, id, version)).StatusCode);
        var details = await Details(actor, id);
        Assert.Equal("Scheduled", details.GetProperty("status").GetString());
        Assert.Equal(100m, details.GetProperty("repairPlan").GetProperty("agreedPrice").GetDecimal());
        var newVersion = details.GetProperty("version").GetUInt32(); Assert.NotEqual(version, newVersion);
        Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, id, version, "Scheduled", inspection: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, id, newVersion, "Scheduled")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, id, newVersion, "Scheduled", inspection: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, id, await Version(actor, id), "Completed", payment: true, handover: true)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Transition(actor, id, await Version(actor, id), "InProgress")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Transition(actor, id, await Version(actor, id), "AwaitingPayment")).StatusCode);
        version = await Version(actor, id);
        foreach (var (payment, handover) in new[] { (false, false), (true, false), (false, true) })
            Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, id, version, "Completed", payment: payment, handover: handover)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(Url(id) + "/transition", new { version, target = "Completed", paymentReceived = true, vehicleHandedOver = true, paidAtUtc = PlanStart })).StatusCode);
        var before = DateTimeOffset.UtcNow;
        Assert.Equal(HttpStatusCode.NoContent, (await Transition(actor, id, version, "Completed", payment: true, handover: true)).StatusCode);
        var after = DateTimeOffset.UtcNow;
        Assert.Equal(HttpStatusCode.Conflict, (await Cancel(actor, id, await Version(actor, id))).StatusCode);
        var customerDetails = await Details(customer, id);
        Assert.Equal("Completed", customerDetails.GetProperty("status").GetString());
        Assert.Equal(100m, customerDetails.GetProperty("repairPlan").GetProperty("agreedPrice").GetDecimal());
        Assert.False(customerDetails.TryGetProperty("customerPhone", out _));
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var events = await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id).ToListAsync();
        Assert.Equal(5, events.Count);
        Assert.Equal(new[] { AppointmentStatus.Scheduled, AppointmentStatus.InProgress, AppointmentStatus.AwaitingPayment, AppointmentStatus.Completed },
            events.Where(e => e.FromStatus != null).OrderBy(e => e.ChangedAtUtc).Select(e => e.ToStatus));
        var notifications = await db.Notifications.AsNoTracking().Where(n => n.AppointmentId == id).ToListAsync();
        foreach (var type in new[] { "RepairPlanChanged", "AppointmentScheduled", "AppointmentInProgress", "AppointmentAwaitingPayment", "AppointmentCompleted" })
            Assert.Single(notifications, n => n.RecipientId == owner.Id && n.Type == type);
        Assert.Single(notifications, n => n.RecipientId == admin.Id && n.Type == "AdminReadyForPayment");
        Assert.Single(notifications, n => n.RecipientId == admin.Id && n.Type == "AdminContactAgreement");
        Assert.All(notifications, n => Assert.Equal(n.RecipientId == owner.Id ? NotificationAudience.Personal : NotificationAudience.Administrator, n.Audience));
        Assert.Equal(notifications.Count, notifications.Select(n => n.EventKey).Distinct().Count());
        var completed = Assert.Single(events, e => e.ToStatus == AppointmentStatus.Completed);
        Assert.Equal(admin.Id, completed.ActorId);
        var confirmation = await db.PaymentHandoverConfirmations.SingleAsync(x => x.AppointmentId == id);
        Assert.Equal(admin.Id, confirmation.ActorId);
        Assert.Equal(completed.ChangedAtUtc, confirmation.PaidAtUtc);
        Assert.Equal(completed.ChangedAtUtc, confirmation.HandedOverAtUtc);
        Assert.InRange(confirmation.PaidAtUtc, before.AddSeconds(-1), after.AddSeconds(1));
        Assert.Equal(TimeSpan.Zero, confirmation.PaidAtUtc.Offset);
        var audit = await db.AdminAuditEvents.Where(e => e.ObjectId == id.ToString()).ToListAsync();
        Assert.Equal(7, audit.Count);
        Assert.Single(audit, e => e.Action == "InspectionPerformed");
        Assert.Equal(4, audit.Count(e => e.Action == "AppointmentStatusChanged"));
        Assert.Single(audit, e => e.Action == "RepairPlanChanged");
        Assert.Single(audit, e => e.Action == "AppointmentRegistrationNumberChanged");
        Assert.All(audit, e => Assert.Equal(admin.Id, e.ActorId));
        foreach (var statusEvent in events.Where(e => e.FromStatus != null))
        {
            var matching = audit.Where(e => e.Action == "AppointmentStatusChanged").Where(e =>
            {
                using var payload = JsonDocument.Parse(e.Details);
                return payload.RootElement.GetProperty("from").GetString() == statusEvent.FromStatus!.Value.ToString()
                    && payload.RootElement.GetProperty("to").GetString() == statusEvent.ToStatus.ToString();
            });
            var auditEvent = Assert.Single(matching);
            Assert.Equal(statusEvent.ActorId, auditEvent.ActorId);
            Assert.Equal("Appointment", auditEvent.ObjectType);
            using var detailsPayload = JsonDocument.Parse(auditEvent.Details);
            Assert.Equal(3, detailsPayload.RootElement.EnumerateObject().Count());
            Assert.Equal(statusEvent.Id, detailsPayload.RootElement.GetProperty("statusEventId").GetGuid());
        }
    }

    [PostgresFact]
    public async Task NotificationFailureRollsBackOperatorCancellationAndAudit()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id);
        using var actor = await Login(admin.Phone); var version = await Version(actor, id);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION notification_operator_reject() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW."Type" = 'AppointmentCancelled' THEN RAISE EXCEPTION 'test failure'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER notification_operator_reject_trigger BEFORE INSERT ON "Notifications" FOR EACH ROW EXECUTE FUNCTION notification_operator_reject();
            """);
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, (await Cancel(actor, id, version)).StatusCode);
            Assert.Equal(AppointmentStatus.AwaitingInspection, (await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).Status);
            Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id).ToListAsync());
            Assert.Empty(await db.AdminAuditEvents.Where(e => e.ObjectId == id.ToString()).ToListAsync());
            Assert.Empty(await db.Notifications.Where(n => n.AppointmentId == id).ToListAsync());
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER notification_operator_reject_trigger ON \"Notifications\"; DROP FUNCTION notification_operator_reject();"); }
    }

    [PostgresFact]
    public async Task PlanCorrectionPersistsWithoutTransitionAndUsesVersion()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        var version = await Version(actor, id);
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(version))).StatusCode);
        Assert.Equal(version, await Version(actor, id));
        Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(version, price: 235.50m))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(version, price: 300m))).StatusCode);
        var details = await Details(actor, id);
        Assert.Equal("Scheduled", details.GetProperty("status").GetString());
        Assert.Equal(235.50m, details.GetProperty("repairPlan").GetProperty("agreedPrice").GetDecimal());
        Assert.Equal(235.50m, (await Details(customer, id)).GetProperty("repairPlan").GetProperty("agreedPrice").GetDecimal());
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id).ToListAsync());
        Assert.Single(await db.AdminAuditEvents.Where(e => e.ObjectId == id.ToString() && e.Action == "RepairPlanChanged").ToListAsync());
        Assert.Single(await db.Notifications.Where(n => n.AppointmentId == id && n.RecipientId == owner.Id && n.Type == "RepairPlanChanged").ToListAsync());
        Assert.Single(await db.Notifications.Where(n => n.AppointmentId == id && n.RecipientId == admin.Id && n.Type == "AdminContactPlanChanged").ToListAsync());
    }

    [PostgresFact]
    public async Task GuestDateChangesWhileWorkingOrPausedCreateManualContactTasksWithoutPersonalNotification()
    {
        var admin = await User("Admin"); using var actor = await Login(admin.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var previous = capacity.Workplaces; capacity.Workplaces = 1000; await db.SaveChangesAsync();
        var id = Guid.NewGuid(); var guest = Appointment.ForGuest(id, admin.Id, "Guest test", "+380000000001", PlanStart.AddDays(100), null, "Test", "Guest car", "Issue", DateTimeOffset.UtcNow.AddDays(-2));
        guest.Schedule(new RepairPlan(id, 100m, PlanStart, PlanStart.AddDays(1), DateTimeOffset.UtcNow.AddDays(-1)), true); guest.StartRepair();
        db.Appointments.Add(guest); await db.SaveChangesAsync();
        try
        {
            var version = await Version(actor, id);
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", new { version, price = 100m, plannedStartUtc = PlanStart, estimatedFinishUtc = PlanStart.AddDays(2) })).StatusCode);
            async Task<JsonElement> Dashboard() => await actor.GetFromJsonAsync<JsonElement>("/api/admin/dashboard");
            Assert.Contains((await Dashboard()).GetProperty("contactTasks").EnumerateArray(), x => x.GetProperty("appointmentId").GetGuid() == id && x.GetProperty("reason").GetString() == "Agreement");
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/manual-contact", new { version = await Version(actor, id), reason = "Agreement", customerName = "Guest test", customerPhone = "+380000000001" })).StatusCode);
            Assert.DoesNotContain((await Dashboard()).GetProperty("contactTasks").EnumerateArray(), x => x.GetProperty("appointmentId").GetGuid() == id && x.GetProperty("reason").GetString() == "Agreement");
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/pause", new { version = await Version(actor, id), reason = "Parts", expectedReturn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(3), workplaceReleased = false })).StatusCode);
            Assert.Contains((await Dashboard()).GetProperty("contactTasks").EnumerateArray(), x => x.GetProperty("appointmentId").GetGuid() == id && x.GetProperty("reason").GetString() == "Agreement");
            var paused = await Details(actor, id);
            var expectedReturn = DateOnly.Parse(paused.GetProperty("activePause").GetProperty("expectedReturn").GetString()!).AddDays(1);
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(Url(id) + "/pause/expected-return", new { version = paused.GetProperty("version").GetUInt32(), expectedReturn })).StatusCode);
            Assert.Equal(expectedReturn.ToString("yyyy-MM-dd"), (await Details(actor, id)).GetProperty("activePause").GetProperty("expectedReturn").GetString());
            var currentForecast = (await Details(actor, id)).GetProperty("repairPlan").GetProperty("forecastFinishUtc").GetDateTimeOffset();
            var finish = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(currentForecast, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(1);
            var preview = await actor.GetFromJsonAsync<JsonElement>($"/api/admin/repair-planning/{id}/delay-preview?finish={finish:yyyy-MM-dd}");
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync($"/api/admin/repair-planning/{id}/delay", new { version = await Version(actor, id), finish, confirmationToken = preview.GetProperty("confirmationToken").GetString(), confirmed = true })).StatusCode);
            Assert.Contains((await Dashboard()).GetProperty("contactTasks").EnumerateArray(), x => x.GetProperty("appointmentId").GetGuid() == id && x.GetProperty("reason").GetString() == "Agreement");
            var notifications = await db.Notifications.AsNoTracking().Where(n => n.AppointmentId == id).ToListAsync();
            Assert.DoesNotContain(notifications, n => n.Audience == NotificationAudience.Personal);
            Assert.Contains(notifications, n => n.Type == "AdminContactPlanChanged" && n.Audience == NotificationAudience.Administrator);
        }
        finally
        {
            var detail = await Details(actor, id);
            if (detail.GetProperty("status").GetString() is "InProgress" or "Paused")
                await Cancel(actor, id, detail.GetProperty("version").GetUInt32());
            capacity.Workplaces = previous; await db.SaveChangesAsync();
        }
    }

    [PostgresFact]
    public async Task ChangingOnlyRepairStartNotifiesOwnerAndDoesNotNotifyAnOutsider()
    {
        var owner = await User("User"); var outsider = await User("User"); var admin = await User("Admin");
        var id = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone); using var other = await Login(outsider.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var capacity = await db.RepairCapacity.SingleAsync(); var previous = capacity.Workplaces; capacity.Workplaces = 1000; await db.SaveChangesAsync();
        try
        {
            var version = await Version(actor, id);
            var changed = new { version, price = 100m, plannedStartUtc = PlanStart.AddHours(1), estimatedFinishUtc = PlanStart.AddDays(1), customerAgreed = true };
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", changed)).StatusCode);
            var ownerHistory = (await customer.GetFromJsonAsync<JsonElement[]>("/api/notifications"))!;
            var item = Assert.Single(ownerHistory, n => n.GetProperty("type").GetString() == "RepairPlanChanged" && n.GetProperty("link").GetString() == $"/account/appointments/{id}");
            Assert.Contains("Test Model", item.GetProperty("appointmentLabel").GetString());
            Assert.DoesNotContain((await other.GetFromJsonAsync<JsonElement[]>("/api/notifications"))!, n => n.GetProperty("id").GetGuid() == item.GetProperty("id").GetGuid());
        }
        finally { capacity.Workplaces = previous; await db.SaveChangesAsync(); }
    }

    [PostgresFact]
    public async Task DateOnlyPlanChangeTargetsOwnerAndAdministratorsAndContactDoesNotReadNotifications()
    {
        var owner = await User("Admin"); var actor = await User("Admin"); var super = await User("SuperAdmin");
        var outsider = await User("User"); var blocked = await User("Admin");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var blockedUser = await db.Users.SingleAsync(u => u.Id == blocked.Id);
            blockedUser.IsBlocked = true;
            await db.SaveChangesAsync();
        }
        var id = await Add(owner.Id, AppointmentStatus.Scheduled);
        using var operatorClient = await Login(actor.Phone); using var ownerClient = await Login(owner.Phone);
        using var outsiderClient = await Login(outsider.Phone);
        var version = await Version(operatorClient, id);
        Assert.Equal(HttpStatusCode.NoContent, (await operatorClient.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(version))).StatusCode);
        var revised = new { version, price = 100m, plannedStartUtc = PlanStart, estimatedFinishUtc = PlanStart.AddDays(2), inspectionPerformed = true, customerAgreed = true };
        Assert.Equal(HttpStatusCode.NoContent, (await operatorClient.PutAsJsonAsync(Url(id) + "/repair-plan", revised)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await operatorClient.PutAsJsonAsync(Url(id) + "/repair-plan", revised)).StatusCode);
        await using var verify = factory.Services.CreateAsyncScope();
        var dbContext = verify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var notifications = await dbContext.Notifications.AsNoTracking().Where(n => n.AppointmentId == id).ToListAsync();
        var personal = Assert.Single(notifications, n => n.RecipientId == owner.Id && n.Type == "RepairPlanChanged");
        Assert.Single(notifications, n => n.RecipientId == owner.Id && n.Type == "AdminContactPlanChanged");
        Assert.Single(notifications, n => n.RecipientId == actor.Id && n.Type == "AdminContactPlanChanged");
        Assert.Single(notifications, n => n.RecipientId == super.Id && n.Type == "AdminContactPlanChanged");
        Assert.DoesNotContain(notifications, n => n.RecipientId == outsider.Id || n.RecipientId == blocked.Id);
        Assert.Single(notifications, n => n.Type == "RepairPlanChanged");
        Assert.Equal(notifications.Count, notifications.Select(n => n.EventKey).Distinct().Count());
        var ownerHistory = (await ownerClient.GetFromJsonAsync<JsonElement[]>("/api/notifications"))!;
        Assert.Equal($"/account/appointments/{id}", Assert.Single(ownerHistory, n => n.GetProperty("id").GetGuid() == personal.Id).GetProperty("link").GetString());
        Assert.Contains(ownerHistory, n => n.GetProperty("type").GetString() == "AdminContactPlanChanged" && n.GetProperty("link").GetString() == $"/admin/appointments/{id}");
        Assert.DoesNotContain((await outsiderClient.GetFromJsonAsync<JsonElement[]>("/api/notifications"))!, n => n.GetProperty("id").GetGuid() == personal.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await outsiderClient.PatchAsync($"/api/notifications/{personal.Id}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await operatorClient.PostAsJsonAsync(Url(id) + "/manual-contact", new { reason = "Agreement", version = await Version(operatorClient, id), customerPhone = owner.Phone, customerName = "Test" })).StatusCode);
        var afterContact = await dbContext.Notifications.AsNoTracking().Where(n => n.AppointmentId == id).ToListAsync();
        Assert.Equal(notifications.Select(n => n.Id).Order(), afterContact.Select(n => n.Id).Order());
        Assert.All(afterContact, n => Assert.Null(n.ReadAtUtc));
        Assert.Single(await dbContext.ManualContactEvents.Where(e => e.AppointmentId == id).ToListAsync());
    }

    [PostgresFact]
    public async Task AuthenticationRolesCsrfAndSeparateCancellationRulesAreEnforced()
    {
        var owner = await User("User"); var admin = await User("Admin"); var super = await User("SuperAdmin");
        var id = await Add(admin.Id, past: true);
        using var anonymous = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(1))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Transition(anonymous, id, 1, "InProgress")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Cancel(anonymous, id, 1)).StatusCode);
        using var customer = await Login(owner.Phone); using var actor = await Login(admin.Phone); using var supervisor = await Login(super.Phone);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Transition(customer, id, 1, "Scheduled", inspection: true)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Cancel(customer, id, 1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Cancel(actor, Guid.NewGuid(), 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsync($"/api/appointments/{id}/cancel", null)).StatusCode);
        var version = await Version(actor, id);
        actor.DefaultRequestHeaders.Remove("RequestVerificationToken");
        Assert.Equal(HttpStatusCode.BadRequest, (await Cancel(actor, id, version)).StatusCode);
        await Token(actor);
        Assert.Equal(HttpStatusCode.Conflict, (await Cancel(actor, id, version, false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Cancel(actor, id, version, reason: "  ")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, id, version, reason: "  Operator reason  ")).StatusCode);
        foreach (var state in new[] { AppointmentStatus.Scheduled, AppointmentStatus.InProgress, AppointmentStatus.AwaitingPayment, AppointmentStatus.Completed, AppointmentStatus.Cancelled })
        {
            var other = await Add(owner.Id, state);
            var result = await Cancel(supervisor, other, await Version(supervisor, other));
            Assert.Equal(state is AppointmentStatus.Scheduled or AppointmentStatus.InProgress ? HttpStatusCode.NoContent : HttpStatusCode.Conflict, result.StatusCode);
        }
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await db.Notifications.Where(n => n.AppointmentId == id && n.RecipientId == admin.Id && n.Type == "AppointmentCancelled").ToListAsync());
        var history = await db.AppointmentStatusEvents.SingleAsync(e => e.AppointmentId == id && e.ToStatus == AppointmentStatus.Cancelled);
        Assert.Equal(admin.Id, history.ActorId); Assert.Equal("Operator reason", history.Reason);
        var audit = await db.AdminAuditEvents.SingleAsync(e => e.ObjectId == id.ToString());
        Assert.DoesNotContain("Operator reason", audit.Details);
        using (var safe = JsonDocument.Parse(audit.Details)) Assert.Equal(history.Id, safe.RootElement.GetProperty("statusEventId").GetGuid());
        var auditPage = await supervisor.GetFromJsonAsync<JsonElement>($"/api/admin/audit-log?actorId={admin.Id}&action=AppointmentStatusChanged&pageSize=100");
        var entry = Assert.Single(auditPage.GetProperty("items").EnumerateArray(), e => e.GetProperty("objectId").GetString() == id.ToString());
        Assert.Equal(history.Id, entry.GetProperty("details").GetProperty("statusEventId").GetGuid());
        Assert.DoesNotContain("Operator reason", entry.ToString());
        var appointmentDetails = await Details(supervisor, id);
        Assert.Contains(appointmentDetails.GetProperty("history").EnumerateArray(), e => e.GetProperty("reason").ValueKind == JsonValueKind.String && e.GetProperty("reason").GetString() == "Operator reason");
    }

    [PostgresFact]
    public async Task ConcurrentOperatorsWithSameVersionProduceOnlyOneCommittedChange()
    {
        var owner = await User("User"); var admin = await User("Admin"); var otherAdmin = await User("Admin");
        var id = await Add(owner.Id);
        using var first = await Login(admin.Phone); using var second = await Login(otherAdmin.Phone);
        Assert.Equal(HttpStatusCode.NoContent, (await Schedule(first, id, await Version(first, id))).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var beforeHistory = await db.AppointmentStatusEvents.AsNoTracking().Where(e => e.AppointmentId == id).Select(e => e.Id).ToListAsync();
        Assert.Equal(2, beforeHistory.Count);
        var beforeAudit = await db.AdminAuditEvents.AsNoTracking().Where(e => e.ObjectId == id.ToString()).Select(e => e.Id).ToListAsync();
        Assert.Equal(3, beforeAudit.Count);
        var version = await Version(first, id);
        var board = await first.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/admin/appointments?status=Scheduled&search={Uri.EscapeDataString(owner.Phone)}");
        var card = Assert.Single(board.GetProperty("items").EnumerateArray());
        Assert.Equal(id, card.GetProperty("id").GetGuid());
        Assert.Equal(version, card.GetProperty("version").GetUInt32());
        var results = await Task.WhenAll(Transition(first, id, version, "InProgress"), Cancel(second, id, version));
        Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict }.Order(), results.Select(r => r.StatusCode).Order());
        var appointment = await db.Appointments.SingleAsync(a => a.Id == id);
        var winningState = results[0].StatusCode == HttpStatusCode.NoContent ? AppointmentStatus.InProgress : AppointmentStatus.Cancelled;
        var winningActor = results[0].StatusCode == HttpStatusCode.NoContent ? admin.Id : otherAdmin.Id;
        Assert.Equal(winningState, appointment.Status);
        var history = await db.AppointmentStatusEvents.AsNoTracking().Where(e => e.AppointmentId == id).ToListAsync();
        Assert.Equal(3, history.Count);
        Assert.All(beforeHistory, eventId => Assert.Contains(history, e => e.Id == eventId));
        var winningEvent = Assert.Single(history, e => e.FromStatus == AppointmentStatus.Scheduled);
        Assert.Equal(winningState, winningEvent.ToStatus);
        Assert.Equal(winningActor, winningEvent.ActorId);
        var audit = await db.AdminAuditEvents.AsNoTracking().Where(e => e.ObjectId == id.ToString()).ToListAsync();
        Assert.Equal(winningState == AppointmentStatus.InProgress ? 5 : 4, audit.Count);
        Assert.All(beforeAudit, eventId => Assert.Contains(audit, e => e.Id == eventId));
        var newAudit = audit.Where(e => !beforeAudit.Contains(e.Id)).ToArray();
        Assert.All(newAudit, e => Assert.Equal(winningActor, e.ActorId));
        Assert.Single(newAudit, e => e.Action == "AppointmentStatusChanged");
        if (winningState == AppointmentStatus.InProgress) Assert.Single(newAudit, e => e.Action == "AppointmentRegistrationNumberChanged");
        foreach (var result in results) result.Dispose();
    }

    [PostgresFact]
    public async Task AuditInsertFailureRollsBackPlanTransitionAndCompletion()
    {
        var owner = await User("User"); var admin = await User("Admin");
        using var actor = await Login(admin.Phone);
        var ids = new[] { await Add(owner.Id), await Add(owner.Id, AppointmentStatus.Scheduled), await Add(owner.Id, AppointmentStatus.AwaitingPayment), await Add(owner.Id, AppointmentStatus.InProgress) };
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_appointment_audit_test() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW."Action" IN ('AppointmentStatusChanged', 'RepairPlanChanged') THEN RAISE EXCEPTION 'simulated audit failure'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER reject_appointment_audit_test BEFORE INSERT ON "AdminAuditEvents" FOR EACH ROW EXECUTE FUNCTION reject_appointment_audit_test();
            """);
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, (await Schedule(actor, ids[0], await Version(actor, ids[0]))).StatusCode);
            Assert.Equal(HttpStatusCode.InternalServerError, (await Transition(actor, ids[1], await Version(actor, ids[1]), "InProgress")).StatusCode);
            Assert.Equal(HttpStatusCode.InternalServerError, (await Transition(actor, ids[2], await Version(actor, ids[2]), "Completed", payment: true, handover: true)).StatusCode);
            Assert.Equal(HttpStatusCode.InternalServerError, (await Cancel(actor, ids[3], await Version(actor, ids[3]))).StatusCode);
            foreach (var (id, state) in ids.Zip(new[] { AppointmentStatus.AwaitingInspection, AppointmentStatus.Scheduled, AppointmentStatus.AwaitingPayment, AppointmentStatus.InProgress }))
            {
                var item = await db.Appointments.AsNoTracking().Include(a => a.RepairPlan).SingleAsync(a => a.Id == id);
                Assert.Equal(state, item.Status);
                if (state == AppointmentStatus.AwaitingInspection) Assert.Null(item.RepairPlan);
                Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id).ToListAsync());
                Assert.Empty(await db.AdminAuditEvents.Where(e => e.ObjectId == id.ToString()).ToListAsync());
                Assert.Empty(await db.PaymentHandoverConfirmations.Where(e => e.AppointmentId == id).ToListAsync());
            }
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_appointment_audit_test ON \"AdminAuditEvents\"; DROP FUNCTION reject_appointment_audit_test();"); }
    }
    [PostgresFact]
    public async Task TerminationFromWorkAndPausePreservesPrivacyReleasesResourcesAndReportsPaymentOnce()
    {
        var owner = await User("User"); var admin = await User("SuperAdmin");
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));
        var reportPath = $"/api/admin/reports/finance?year={local.Year}&month={local.Month}&pageSize=100";
        foreach (var paused in new[] { false, true })
        {
            var id = await Add(owner.Id, AppointmentStatus.InProgress);
            var version = await Version(actor, id);
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PutAsJsonAsync(Url(id) + "/repair-plan", Plan(version, price: 12000m))).StatusCode);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var appointment = await db.Appointments.SingleAsync(a => a.Id == id);
                var employee = new Employee(Guid.NewGuid(), "Test worker", "Repair", true); db.Employees.Add(employee);
                db.EmployeeAssignments.Add(EmployeeAssignment.Assign(appointment, employee, admin.Id, DateTimeOffset.UtcNow.AddMinutes(-1)));
                await db.SaveChangesAsync();
            }
            if (paused)
            {
                version = await Version(actor, id);
                Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/pause", new { version, reason = "Parts", expectedReturn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime).AddDays(10), workplaceReleased = false, remainingWorkDays = 2 })).StatusCode);
                Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, id, await Version(actor, id), "AwaitingPayment")).StatusCode);
            }
            version = await Version(actor, id);
            object Terminate(decimal price, bool released = true) => new { version, price, reason = "Internal operator note", workplaceReleased = released };
            Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync(Url(id) + "/terminate", Terminate(3000m))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(Url(id) + "/terminate", Terminate(0m))).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(Url(id) + "/terminate", Terminate(3000m, false))).StatusCode);
            var before = await actor.GetFromJsonAsync<JsonElement>(reportPath);
            Assert.Equal(HttpStatusCode.NoContent, (await actor.PostAsJsonAsync(Url(id) + "/terminate", Terminate(3000m))).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(Url(id) + "/terminate", Terminate(3000m))).StatusCode);
            var waiting = await Details(actor, id);
            Assert.Equal("AwaitingPayment", waiting.GetProperty("status").GetString()); Assert.True(waiting.GetProperty("repairTerminated").GetBoolean());
            Assert.Equal(3000m, waiting.GetProperty("repairPlan").GetProperty("agreedPrice").GetDecimal());
            var client = await customer.GetFromJsonAsync<JsonElement>($"/api/appointments/my/{id}");
            Assert.True(client.GetProperty("repairTerminated").GetBoolean()); Assert.DoesNotContain("Internal operator note", client.GetRawText());
            var mine = await customer.GetFromJsonAsync<JsonElement>("/api/appointments/my");
            Assert.Single(mine.EnumerateArray(), item => item.GetProperty("id").GetGuid() == id && item.GetProperty("repairTerminated").GetBoolean());
            var board = await actor.GetFromJsonAsync<JsonElement>($"/api/admin/appointments?status=AwaitingPayment&search={Uri.EscapeDataString(owner.Phone)}");
            Assert.Single(board.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == id && item.GetProperty("repairTerminated").GetBoolean());
            var priceHistory = client.GetProperty("priceChanges").EnumerateArray().ToArray();
            Assert.Single(priceHistory, h => h.GetProperty("oldPrice").GetDecimal() == 12000m && h.GetProperty("newPrice").GetDecimal() == 3000m);
            Assert.Contains("Internal operator note", waiting.GetRawText());
            var interim = await actor.GetFromJsonAsync<JsonElement>(reportPath);
            Assert.Equal(before.GetProperty("completedCount").GetInt32(), interim.GetProperty("completedCount").GetInt32());
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                Assert.NotNull((await db.EmployeeAssignments.SingleAsync(a => a.AppointmentId == id)).ReleasedAtUtc);
                if (paused) Assert.NotNull((await db.RepairPauses.SingleAsync(p => p.AppointmentId == id)).EndedAtUtc);
                var notification = Assert.Single(await db.Notifications.Where(n => n.AppointmentId == id && n.RecipientId == owner.Id && n.Type == "AppointmentAwaitingPayment").ToListAsync());
                Assert.Equal("Ремонт припинено", notification.Title);
                Assert.DoesNotContain("Internal operator note", notification.Message);
            }
            var waitingVersion = waiting.GetProperty("version").GetUInt32();
            Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, id, waitingVersion, "Completed", payment: true, handover: false)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await Transition(actor, id, waitingVersion, "Completed", payment: true, handover: true)).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await Transition(actor, id, waitingVersion, "Completed", payment: true, handover: true)).StatusCode);
            Assert.True((await Details(actor, id)).GetProperty("repairTerminated").GetBoolean());
            Assert.True((await customer.GetFromJsonAsync<JsonElement>($"/api/appointments/my/{id}")).GetProperty("repairTerminated").GetBoolean());
            var after = await actor.GetFromJsonAsync<JsonElement>(reportPath);
            Assert.Equal(before.GetProperty("completedCount").GetInt32() + 1, after.GetProperty("completedCount").GetInt32());
            Assert.Equal(before.GetProperty("revenue").GetDecimal() + 3000m, after.GetProperty("revenue").GetDecimal());
            Assert.Single(after.GetProperty("orders").EnumerateArray(), o => o.GetProperty("id").GetGuid() == id && o.GetProperty("amount").GetDecimal() == 3000m);
        }
    }

    [PostgresFact]
    public async Task CancelWithoutWorkReleasesAssignmentAndDoesNotCreateTerminationOrRevenue()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id, AppointmentStatus.InProgress);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(); var order = await db.Appointments.SingleAsync(a => a.Id == id);
            var employee = new Employee(Guid.NewGuid(), "Test worker", "Repair", true); db.Employees.Add(employee);
            db.EmployeeAssignments.Add(EmployeeAssignment.Assign(order, employee, admin.Id, DateTimeOffset.UtcNow.AddMinutes(-1))); await db.SaveChangesAsync();
        }
        using var actor = await Login(admin.Phone); var version = await Version(actor, id);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(Url(id) + "/cancel", new { version, confirmed = true, reason = "No work performed" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Cancel(actor, id, version, reason: "No work performed")).StatusCode);
        var cancelled = await Details(actor, id); Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString()); Assert.False(cancelled.GetProperty("repairTerminated").GetBoolean());
        Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("actualRepairStartedOn").ValueKind);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        Assert.Equal(today.ToString("yyyy-MM-dd"), cancelled.GetProperty("actualRepairFinishedOn").GetString());
        await using var check = factory.Services.CreateAsyncScope(); var context = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.NotNull((await context.EmployeeAssignments.SingleAsync(a => a.AppointmentId == id)).ReleasedAtUtc);
        Assert.False(await context.PaymentHandoverConfirmations.AnyAsync(p => p.AppointmentId == id));
    }

    [PostgresFact]
    public async Task ConcurrentTerminationWritesOnePriceAndOneStatusEvent()
    {
        var owner = await User("User"); var admin = await User("Admin"); var id = await Add(owner.Id, AppointmentStatus.InProgress);
        using var first = await Login(admin.Phone); using var second = await Login(admin.Phone); var version = await Version(first, id);
        var request = new { version, price = 3000m, reason = "Agreed", workplaceReleased = true };
        var results = await Task.WhenAll(first.PostAsJsonAsync(Url(id) + "/terminate", request), second.PostAsJsonAsync(Url(id) + "/terminate", request));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Single(await db.RepairPriceChanges.Where(c => c.AppointmentId == id).ToListAsync());
        Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id && e.ToStatus == AppointmentStatus.AwaitingPayment).ToListAsync());
    }

}
