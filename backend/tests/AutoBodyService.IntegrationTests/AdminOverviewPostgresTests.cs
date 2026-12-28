using System.Net;
using System.Net.Http.Json;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Application.InspectionSchedule;
using AutoBodyService.Application.Appointments;
using AutoBodyService.Infrastructure.Audit;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.InspectionSchedule;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AutoBodyService.IntegrationTests;

[Collection("PostgresIdentity")]
public sealed class AdminOverviewPostgresTests(PostgresIdentityFixture fixture) : IDisposable
{
    private static readonly DateTimeOffset Now = new(2099, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const string Password = "Example-password-123!";
    private readonly WebApplicationFactory<Program> factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
    {
        services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(new FixedClock(Now));
    }));
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    public void Dispose() => factory.Dispose();
    private HttpClient Client() => factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
    private async Task<(string Id, string Phone)> User(string role, string name)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var phone = "+380" + RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        var user = new ApplicationUser { Name = name, UserName = phone, PhoneNumber = phone, PhoneNormalized = phone };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded); Assert.True((await users.AddToRoleAsync(user, role)).Succeeded); return (user.Id, phone);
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
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/auth/login", new { phone, password = Password })).StatusCode);
        await Token(client); return client;
    }
    private async Task<Guid> Add(string owner, AppointmentStatus status, DateTimeOffset slot, DateTimeOffset created, string? actorId = null)
    {
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var item = new Appointment(Guid.NewGuid(), owner, slot, "1HGCM82633A123456", "Make", "Model", "Private issue", created);
        if (status != AppointmentStatus.AwaitingInspection)
        {
            item.Schedule(new RepairPlan(item.Id, 777m, slot, slot.AddDays(1), created), true);
            if (status is AppointmentStatus.InProgress or AppointmentStatus.Paused or AppointmentStatus.AwaitingPayment or AppointmentStatus.Completed) item.StartRepair();
            if (status == AppointmentStatus.Paused) item.PauseRepair();
            if (status is AppointmentStatus.AwaitingPayment or AppointmentStatus.Completed) item.FinishRepair();
            if (status == AppointmentStatus.Completed) item.Complete(true, true);
            if (status == AppointmentStatus.Cancelled) item.CancelByAdmin(true, "reason");
        }
        db.Appointments.Add(item);
        if (status == AppointmentStatus.Paused) db.RepairPauses.Add(new RepairPause(item.Id, "Test", 2, true, DateOnly.FromDateTime(created.UtcDateTime), actorId!, created));
        if (status == AppointmentStatus.Scheduled) db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(item.Id, AppointmentStatus.AwaitingInspection, status, actorId!, created.AddSeconds(1)));
        if (status == AppointmentStatus.AwaitingPayment) db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(item.Id, AppointmentStatus.InProgress, status, actorId!, created.AddSeconds(1)));
        if (status == AppointmentStatus.Cancelled) db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(item.Id, AppointmentStatus.Scheduled, status, actorId!, Now.AddMinutes(-1), "reason"));
        if (status == AppointmentStatus.Completed) db.PaymentHandoverConfirmations.Add(new PaymentHandoverConfirmation(item.Id, actorId!, Now.AddHours(-1)));
        await db.SaveChangesAsync(); return item.Id;
    }
    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
    private static async Task<HttpResponseMessage> Contact(HttpClient client, Guid id, string reason)
    {
        var details = await Read(await client.GetAsync($"/api/appointments/{id}"));
        return await client.PostAsJsonAsync($"/api/admin/appointments/{id}/manual-contact", new
        { reason, version = details.GetProperty("version").GetUInt32(), customerPhone = details.GetProperty("customerPhone").GetString(), customerName = details.GetProperty("customerName").GetString() });
    }

    [PostgresFact]
    public async Task AwaitingColumnSortingAndPagingIgnoreAgreementBadge()
    {
        var tag = "MixedInspections" + Guid.NewGuid().ToString("N");
        var admin = await User("Admin", "Sort operator");
        var owners = new[] { await User("User", tag + "C"), await User("User", tag + "A"), await User("User", tag + "B") };
        var slot = Now.AddDays(150).AddSeconds(RandomNumberGenerator.GetInt32(1, 10000));
        var ids = new[] {
            await Add(owners[0].Id, AppointmentStatus.AwaitingInspection, slot, Now.AddMinutes(-1)),
            await Add(owners[1].Id, AppointmentStatus.AwaitingInspection, slot.AddMinutes(2), Now.AddMinutes(-3)),
            await Add(owners[2].Id, AppointmentStatus.AwaitingInspection, slot.AddMinutes(1), Now.AddMinutes(-2)) };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var inspected = await db.Appointments.SingleAsync(a => a.Id == ids[1]);
            inspected.RecordInspection(DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Now, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime), admin.Id, Now);
            await db.SaveChangesAsync();
        }
        using var actor = await Login(admin.Phone);
        foreach (var (sort, order) in new[] { ("inspection", new[] { ids[0], ids[2], ids[1] }), ("created", new[] { ids[1], ids[2], ids[0] }), ("customer", new[] { ids[1], ids[2], ids[0] }) })
        foreach (var descending in new[] { false, true })
        {
            var actual = new List<Guid>();
            for (var page = 1; page <= 2; page++)
            {
                var data = await Read(await actor.GetAsync($"/api/admin/appointments?status=AwaitingInspection&search={tag}&sort={sort}&direction={(descending ? "desc" : "asc")}&pageSize=2&page={page}"));
                Assert.Equal(3, data.GetProperty("total").GetInt32());
                actual.AddRange(data.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
            }
            Assert.Equal(descending ? order.Reverse() : order, actual);
            Assert.Equal(3, actual.Distinct().Count());
        }
    }

    [PostgresFact]
    public async Task TerminalColumnsSortByLatestStatusChangeAcrossPages()
    {
        var name = "TerminalOrder" + Guid.NewGuid().ToString("N");
        var owner = await User("User", name); var admin = await User("Admin", "Terminal Admin");
        using var actor = await Login(admin.Phone);
        var slot = Now.AddDays(200).AddSeconds(RandomNumberGenerator.GetInt32(1, 100_000));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        foreach (var status in new[] { AppointmentStatus.Completed, AppointmentStatus.Cancelled })
        {
            var ids = new List<Guid>();
            for (var i = 0; i < 5; i++)
                ids.Add(await Add(owner.Id, status, slot.AddMinutes(i), Now.AddDays(-10 + i), admin.Id));
            var from = status == AppointmentStatus.Completed ? AppointmentStatus.AwaitingPayment : AppointmentStatus.Scheduled;
            var reason = status == AppointmentStatus.Cancelled ? "reason" : null;
            db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(ids[0], from, status, admin.Id, Now.AddHours(-5), reason));
            db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(ids[0], from, status, admin.Id, Now.AddHours(4), reason));
            db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(ids[1], from, status, admin.Id, Now.AddHours(3), reason));
            db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(ids[2], from, status, admin.Id, Now.AddHours(3), reason));
            db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(ids[3], from, status, admin.Id, Now.AddHours(2), reason));
            await db.SaveChangesAsync();
            var expected = new[] { ids[0] }.Concat(new[] { ids[1], ids[2] }.OrderBy(id => id.ToString(), StringComparer.Ordinal)).Concat(new[] { ids[3], ids[4] }).ToArray();
            var actual = new List<Guid>();
            for (var page = 1; page <= 3; page++)
            {
                var data = await Read(await actor.GetAsync($"/api/admin/appointments?status={status}&search={name}&sort=lateststatus&direction=desc&pageSize=2&page={page}"));
                Assert.Equal(5, data.GetProperty("total").GetInt32());
                actual.AddRange(data.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
            }
            Assert.Equal(expected, actual);
            Assert.Equal(5, actual.Distinct().Count());
            slot = slot.AddDays(1);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.GetAsync("/api/admin/appointments?status=InProgress&sort=lateststatus&direction=desc")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.GetAsync("/api/admin/appointments?status=Completed&sort=lateststatus&direction=asc")).StatusCode);
    }

    [PostgresFact]
    public async Task CombinedWorkingPagesSortAndFilterBothStatusesWithoutDuplicates()
    {
        var name = "MixedBoard" + Guid.NewGuid().ToString("N");
        var owner = await User("User", name); var admin = await User("Admin", "Board Admin");
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone); using var anonymous = Client();
        var slot = Now.AddDays(180).AddSeconds(RandomNumberGenerator.GetInt32(1, 100_000));
        var ids = new List<Guid>();
        for (var i = 0; i < 23; i++)
            ids.Add(await Add(owner.Id, i % 2 == 0 ? AppointmentStatus.InProgress : AppointmentStatus.Paused,
                slot.AddMinutes(i), Now.AddMinutes(i / 3), admin.Id));
        var search = Uri.EscapeDataString(name);
        var path = $"/api/admin/appointments?status=InProgress&includePaused=true&search={search}";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.GetAsync($"/api/admin/appointments?status=Paused&includePaused=true&search={search}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.GetAsync($"/api/admin/appointments?includePaused=true&search={search}")).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        foreach (var sort in new[] { "inspection", "created", "customer" })
        foreach (var descending in new[] { false, true })
        {
            var query = db.Appointments.AsNoTracking().Where(a => a.UserId == owner.Id);
            var ordered = (sort, descending) switch
            {
                ("inspection", false) => query.OrderBy(a => a.InspectionStartUtc).ThenBy(a => a.Id),
                ("inspection", true) => query.OrderByDescending(a => a.InspectionStartUtc).ThenBy(a => a.Id),
                ("created", false) => query.OrderBy(a => a.CreatedAtUtc).ThenBy(a => a.Id),
                ("created", true) => query.OrderByDescending(a => a.CreatedAtUtc).ThenBy(a => a.Id),
                _ => query.OrderBy(a => a.Id)
            };
            var expected = await ordered.Select(a => a.Id).ToListAsync();
            var actual = new List<Guid>();
            for (var page = 1; page <= 5; page++)
            {
                var data = await Read(await actor.GetAsync(path + $"&sort={sort}&direction={(descending ? "desc" : "asc")}&page={page}&pageSize=5"));
                Assert.Equal(23, data.GetProperty("total").GetInt32());
                actual.AddRange(data.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
            }
            Assert.Equal(expected, actual); Assert.Equal(23, actual.Distinct().Count());
        }
        foreach (var (status, count) in new[] { ("InProgress", 12), ("Paused", 11) })
        {
            var page = await Read(await actor.GetAsync($"/api/admin/appointments?status={status}&search={search}&pageSize=100"));
            Assert.Equal(count, page.GetProperty("total").GetInt32());
            Assert.All(page.GetProperty("items").EnumerateArray(), item => Assert.Equal(status, item.GetProperty("status").GetString()));
        }
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(slot, zone).DateTime);
        var expectedDate = Enumerable.Range(0, ids.Count).Where(i => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(slot.AddMinutes(i), zone).DateTime) == date).Select(i => ids[i]).ToArray();
        var filtered = await Read(await actor.GetAsync(path + $"&from={date:yyyy-MM-dd}&to={date:yyyy-MM-dd}&pageSize=100"));
        Assert.Equal(expectedDate.Length, filtered.GetProperty("total").GetInt32());
        Assert.Equal(expectedDate.Order(), filtered.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Order());
        var seeded = await db.Appointments.Where(a => a.UserId == owner.Id).ToListAsync();
        foreach (var appointment in seeded) { if (appointment.Status == AppointmentStatus.Paused) appointment.ResumeRepair(); appointment.FinishRepair(); }
        var pauses = await db.RepairPauses.Where(p => ids.Contains(p.AppointmentId) && p.EndedAtUtc == null).ToListAsync();
        foreach (var pause in pauses) pause.End(admin.Id, Now.AddDays(1));
        await db.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task DashboardPagesExposeAllEventsAndContactReasonsBeyondPreviewLimits()
    {
        var owner = await User("User", "Pagination Customer"); var admin = await User("Admin", "Pagination Admin");
        var supervisor = await User("SuperAdmin", "Pagination Supervisor");
        using var actor = await Login(admin.Phone); using var super = await Login(supervisor.Phone);
        using var customer = await Login(owner.Phone); using var anonymous = Client();
        var slot = Now.AddDays(90).AddMinutes(RandomNumberGenerator.GetInt32(1, 1000)).AddSeconds(17);
        var awaiting = new List<Guid>(); var scheduled = new List<Guid>(); var guests = new List<Guid>();
        var cancelled = Guid.Empty;
        try
        {
            for (var i = 0; i < 24; i++)
            {
                awaiting.Add(await Add(owner.Id, AppointmentStatus.AwaitingInspection, slot.AddMinutes(i), Now.AddMinutes(-30 - i)));
                scheduled.Add(await Add(owner.Id, AppointmentStatus.Scheduled, slot.AddDays(1).AddMinutes(i), Now.AddMinutes(-70 - i), admin.Id));
            }
            cancelled = await Add(owner.Id, AppointmentStatus.Cancelled, slot.AddDays(2), Now.AddHours(-3), admin.Id);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                for (var i = 0; i < 24; i++)
                {
                    var id = Guid.NewGuid(); guests.Add(id);
                    var guest = Appointment.ForGuest(id, admin.Id, "Guest", "+380000000001", slot.AddDays(3).AddMinutes(i), null, "Guest", "Car", "Issue", Now.AddHours(-2));
                    guest.Schedule(new RepairPlan(id, 100m, slot.AddDays(3), slot.AddDays(4), Now.AddHours(-1)), true);
                    if (i > 0) guest.StartRepair();
                    db.Appointments.Add(guest);
                    db.Notifications.Add(new AutoBodyService.Infrastructure.Notifications.Notification {
                        Id = Guid.NewGuid(), RecipientId = admin.Id, AppointmentId = id, Type = "AdminContactPlanChanged",
                        Audience = AutoBodyService.Infrastructure.Notifications.NotificationAudience.Administrator,
                        Title = "Test", Message = "Test", CreatedAtUtc = Now.AddMinutes(-1), EventKey = $"pagination-test:{id}" });
                }
                for (var i = 0; i < 14; i++)
                    db.AppointmentStatusEvents.Add(AppointmentStatusEvent.ForTransition(cancelled, AppointmentStatus.Scheduled, AppointmentStatus.Cancelled, admin.Id, Now.AddMinutes(-10).AddSeconds(-i), "test"));
                await db.SaveChangesAsync();
            }
            foreach (var url in new[] { "/api/admin/dashboard/items/upcoming", "/api/admin/dashboard/items/new", "/api/admin/dashboard/items/cancellations", "/api/admin/dashboard/contacts" })
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync(url)).StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, (await actor.GetAsync(url + "?offset=-1")).StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, (await actor.GetAsync(url + "?limit=0")).StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, (await actor.GetAsync(url + "?limit=51")).StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, (await actor.GetAsync(url + "?offset=2147483647")).StatusCode);
            }
            Assert.Equal(HttpStatusCode.BadRequest, (await actor.GetAsync("/api/admin/dashboard/items/unknown")).StatusCode);

            async Task<List<JsonElement>> AllPages(HttpClient client, string url)
            {
                var result = new List<JsonElement>(); var offset = 0;
                for (var n = 0; n < 30; n++)
                {
                    var page = await Read(await client.GetAsync(url + $"?offset={offset}&limit=20"));
                    Assert.Equal(offset, page.GetProperty("offset").GetInt32());
                    var items = page.GetProperty("items").EnumerateArray().ToArray();
                    Assert.InRange(items.Length, 0, 20); result.AddRange(items);
                    if (!page.GetProperty("hasMore").GetBoolean()) return result;
                    Assert.Equal(20, items.Length); offset += 20;
                }
                throw new InvalidOperationException("Pagination did not terminate.");
            }

            var first = await Read(await actor.GetAsync("/api/admin/dashboard"));
            Assert.True(first.GetProperty("contactTasks").GetArrayLength() <= 20);
            Assert.Equal(new[] { "NewAppointment", "ScheduleConflictOrReschedule", "Agreement" },
                first.GetProperty("contactTasks").EnumerateArray().Take(3).Select(x => x.GetProperty("reason").GetString()));
            foreach (var (category, property) in new[] { ("upcoming", "upcomingInspections"), ("new", "newAppointments"), ("cancellations", "cancellations") })
            {
                var page = await Read(await actor.GetAsync($"/api/admin/dashboard/items/{category}?offset=0&limit=3"));
                Assert.Equal(first.GetProperty(property).EnumerateArray().Take(3).Select(x => x.GetRawText()), page.GetProperty("items").EnumerateArray().Select(x => x.GetRawText()));
            }
            var firstContacts = await Read(await actor.GetAsync("/api/admin/dashboard/contacts?offset=0&limit=3"));
            Assert.Equal(first.GetProperty("contactTasks").EnumerateArray().Take(3).Select(x => x.GetRawText()), firstContacts.GetProperty("items").EnumerateArray().Select(x => x.GetRawText()));
            foreach (var list in new[] { "upcoming", "new" })
            {
                var items = await AllPages(actor, "/api/admin/dashboard/items/" + list);
                var ids = items.Select(x => x.GetProperty("id").GetGuid()).ToArray();
                Assert.Equal(ids.Length, ids.Distinct().Count());
                Assert.All(awaiting, id => Assert.Contains(id, ids));
            }
            var events = await AllPages(super, "/api/admin/dashboard/items/cancellations");
            var sameAppointment = events.Where(x => x.GetProperty("id").GetGuid() == cancelled).ToArray();
            Assert.Equal(15, sameAppointment.Length);
            Assert.Equal(15, sameAppointment.Select(x => x.GetProperty("eventId").GetGuid()).Distinct().Count());
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/dashboard/navigation-counts")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/admin/dashboard/navigation-counts")).StatusCode);
            var tasks = await AllPages(actor, "/api/admin/dashboard/contacts");
            var navigation = await Read(await actor.GetAsync("/api/admin/dashboard/navigation-counts"));
            var planning = await Read(await actor.GetAsync("/api/admin/repair-planning"));
            var attention = planning.GetProperty("overdue").GetArrayLength() + planning.GetProperty("earlyOpportunities").GetArrayLength()
                + planning.GetProperty("pauseOffers").EnumerateArray().Count(o => o.GetProperty("candidate").ValueKind != JsonValueKind.Null);
            Assert.Equal(tasks.Count + attention, navigation.GetProperty("workspace").GetInt32());
            await using (var countScope = factory.Services.CreateAsyncScope())
            {
                var schedule = await countScope.ServiceProvider.GetRequiredService<IInspectionCalendarService>().GetCurrentConflictsAsync(default);
                var repairIds = planning.GetProperty("conflicts").EnumerateArray().Select(c => c.GetProperty("id").GetGuid());
                var overdueIds = planning.GetProperty("overdue").EnumerateArray().Select(c => c.GetProperty("id").GetGuid());
                Assert.Equal(repairIds.Union(schedule.Select(c => c.Id)).Union(overdueIds).Count(), navigation.GetProperty("orders").GetInt32());
            }
            var keys = tasks.Select(x => (x.GetProperty("appointmentId").GetGuid(), x.GetProperty("reason").GetString())).ToArray();
            Assert.Equal(keys.Length, keys.Distinct().Count());
            Assert.All(awaiting, id => Assert.Contains((id, "NewAppointment"), keys));
            Assert.All(scheduled, id => Assert.Contains((id, "Agreement"), keys));
            Assert.All(guests, id => Assert.Contains((id, "Agreement"), keys));
            var beyond = await Read(await actor.GetAsync("/api/admin/dashboard/contacts?offset=10000&limit=3"));
            Assert.Empty(beyond.GetProperty("items").EnumerateArray()); Assert.False(beyond.GetProperty("hasMore").GetBoolean());
            Assert.Equal(HttpStatusCode.NoContent, (await Contact(actor, awaiting[^1], "NewAppointment")).StatusCode);
            var after = await AllPages(actor, "/api/admin/dashboard/contacts");
            var updatedNavigation = await Read(await actor.GetAsync("/api/admin/dashboard/navigation-counts"));
            Assert.Equal(navigation.GetProperty("workspace").GetInt32() - 1, updatedNavigation.GetProperty("workspace").GetInt32());
            Assert.DoesNotContain(after, x => x.GetProperty("appointmentId").GetGuid() == awaiting[^1] && x.GetProperty("reason").GetString() == "NewAppointment");
        }
        finally
        {
            // The fixture is shared with other tests; remove only this test's synthetic data.
            var ids = awaiting.Concat(scheduled).Concat(guests).Append(cancelled).ToArray();
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.ManualContactEvents.Where(x => ids.Contains(x.AppointmentId)).ExecuteDeleteAsync();
            await db.Notifications.Where(x => x.AppointmentId.HasValue && ids.Contains(x.AppointmentId.Value)).ExecuteDeleteAsync();
            await db.AppointmentStatusEvents.Where(x => ids.Contains(x.AppointmentId)).ExecuteDeleteAsync();
            await db.Set<RepairPlan>().Where(x => ids.Contains(x.AppointmentId)).ExecuteDeleteAsync();
            await db.Appointments.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync();
        }
    }

    [PostgresFact]
    public async Task ContactRejectsPhoneChangedAfterDialogOpened()
    {
        var owner = await User("User", "Customer"); var admin = await User("Admin", "Operator");
        var id = await Add(owner.Id, AppointmentStatus.AwaitingInspection, Now.AddDays(1).AddSeconds(7654), Now.AddMinutes(-1));
        using var actor = await Login(admin.Phone);
        var snapshot = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        var oldVersion = snapshot.GetProperty("version").GetUInt32();
        var oldPhone = snapshot.GetProperty("customerPhone").GetString();
        var newPhone = "+380" + RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var customer = await db.Users.SingleAsync(u => u.Id == owner.Id);
        customer.PhoneNormalized = newPhone; customer.PhoneNumber = newPhone; customer.UserName = newPhone; customer.NormalizedUserName = newPhone;
        await db.SaveChangesAsync();
        var stale = await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/manual-contact", new { reason = "NewAppointment", version = oldVersion, customerPhone = oldPhone, customerName = "Customer" });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Empty(await db.ManualContactEvents.AsNoTracking().Where(e => e.AppointmentId == id).ToListAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await Contact(actor, id, "NewAppointment")).StatusCode);
        Assert.Single(await db.ManualContactEvents.AsNoTracking().Where(e => e.AppointmentId == id).ToListAsync());
        var fresh = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        customer.Name = "Updated customer"; await db.SaveChangesAsync();
        var renamed = await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/manual-contact", new
        { reason = "NewAppointment", version = fresh.GetProperty("version").GetUInt32(), customerPhone = newPhone, customerName = "Customer" });
        Assert.Equal(HttpStatusCode.Conflict, renamed.StatusCode);
        Assert.Single(await db.ManualContactEvents.AsNoTracking().Where(e => e.AppointmentId == id).ToListAsync());
    }

    [PostgresFact]
    public async Task ListSearchesRegistrationNumbersWithOptionalSeparatorsAndLiteralWildcards()
    {
        var owner = await User("User", "Search customer"); var admin = await User("Admin", "Search admin");
        var tag = Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
        var firstId = Guid.NewGuid(); var guestId = Guid.NewGuid(); var specialId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var first = new Appointment(firstId, owner.Id, Now.AddDays(30), null, "Test", "Car", "Issue", Now);
            first.SetRegistrationNumber($"QA {tag}-42");
            var guest = Appointment.ForGuest(guestId, admin.Id, "Guest", "+380000000001", Now.AddDays(31), null, "Test", "Car", "Issue", Now);
            guest.SetRegistrationNumber($"QA-{tag} 42");
            var special = new Appointment(specialId, owner.Id, Now.AddDays(32), null, "Test", "Car", "Issue", Now);
            special.SetRegistrationNumber($"{tag}%42");
            db.Appointments.AddRange(first, guest, special);
            await db.SaveChangesAsync();
        }
        using var actor = await Login(admin.Phone);
        foreach (var term in new[] { $"QA {tag}-42", $"qa{tag.ToLowerInvariant()}42", $"{tag}-42" })
        {
            var page = await Read(await actor.GetAsync("/api/admin/appointments?status=AwaitingInspection&search=" + Uri.EscapeDataString(term)));
            Assert.Equal(2, page.GetProperty("total").GetInt32());
            Assert.Equal(new[] { firstId, guestId }.Order(), page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Order());
        }
        var literal = await Read(await actor.GetAsync("/api/admin/appointments?search=" + Uri.EscapeDataString(tag + "%42")));
        Assert.Equal(specialId, Assert.Single(literal.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var wildcard = await Read(await actor.GetAsync("/api/admin/appointments?search=" + Uri.EscapeDataString(tag + "_42")));
        Assert.Equal(0, wildcard.GetProperty("total").GetInt32());
        var otherStatus = await Read(await actor.GetAsync("/api/admin/appointments?status=Scheduled&search=" + Uri.EscapeDataString(tag)));
        Assert.Equal(0, otherStatus.GetProperty("total").GetInt32());
    }

    [PostgresFact]
    public async Task ListEnforcesRolesFiltersStablePagingSortingAndKyivTime()
    {
        var tag = "Search" + Guid.NewGuid().ToString("N")[..12]; var owner = await User("User", tag); var admin = await User("Admin", "Admin"); var super = await User("SuperAdmin", "Super");
        var all = Enum.GetValues<AppointmentStatus>(); var ids = new List<Guid>();
        var salt = RandomNumberGenerator.GetInt32(1, 1000);
        foreach (var status in all) ids.Add(await Add(owner.Id, status, Now.AddDays((int)status + 2).AddSeconds(salt), Now.AddMinutes(-(int)status - 1), admin.Id));
        using var anonymous = Client(); using var user = await Login(owner.Phone); using var actor = await Login(admin.Phone); using var supervisor = await Login(super.Phone);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/appointments")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/admin/appointments")).StatusCode);
        var query = "?search=" + tag + "&pageSize=2&sort=inspection";
        var first = await Read(await actor.GetAsync("/api/admin/appointments" + query + "&page=1"));
        var second = await Read(await actor.GetAsync("/api/admin/appointments" + query + "&page=2"));
        Assert.Equal(all.Length, first.GetProperty("total").GetInt32()); Assert.Equal(2, first.GetProperty("items").GetArrayLength());
        Assert.Equal(ids[0], first.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(ids[2], second.GetProperty("items")[0].GetProperty("id").GetGuid());
        var reversed = await Read(await supervisor.GetAsync("/api/admin/appointments" + query + "&direction=desc"));
        Assert.Equal(ids[^1], reversed.GetProperty("items")[0].GetProperty("id").GetGuid());
        var byCreated = await Read(await actor.GetAsync("/api/admin/appointments?search=" + tag + "&sort=created&direction=asc"));
        Assert.Equal(ids[^1], byCreated.GetProperty("items")[0].GetProperty("id").GetGuid());
        var byCustomer = await Read(await actor.GetAsync("/api/admin/appointments?search=" + tag + "&sort=customer"));
        Assert.Equal(ids.Select(id => id.ToString()).Order(StringComparer.Ordinal), byCustomer.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid().ToString()));
        var byPhone = await Read(await actor.GetAsync("/api/admin/appointments?search=" + Uri.EscapeDataString(owner.Phone)));
        Assert.Equal(all.Length, byPhone.GetProperty("total").GetInt32());
        var local = first.GetProperty("items")[0].GetProperty("inspectionStartLocal").GetDateTimeOffset();
        Assert.Equal(TimeSpan.FromHours(2), local.Offset);
        Assert.Equal(first.GetProperty("items")[0].GetProperty("inspectionStartUtc").GetDateTimeOffset(), local);
        Assert.False(first.GetProperty("items")[0].TryGetProperty("passwordHash", out _));
        foreach (var status in all)
        {
            var result = await Read(await actor.GetAsync("/api/admin/appointments?search=" + tag + "&status=" + status));
            Assert.Equal(1, result.GetProperty("total").GetInt32());
            var item = Assert.Single(result.GetProperty("items").EnumerateArray());
            Assert.Equal(status.ToString(), item.GetProperty("status").GetString());
            if (status == AppointmentStatus.AwaitingInspection) Assert.Equal(JsonValueKind.Null, item.GetProperty("repairPlan").ValueKind);
            else Assert.Equal(777m, item.GetProperty("repairPlan").GetProperty("agreedPrice").GetDecimal());
        }
        var wildcard = await Read(await actor.GetAsync("/api/admin/appointments?search=" + tag + "%25"));
        Assert.Equal(0, wildcard.GetProperty("total").GetInt32());
        var exactDay = DateOnly.FromDateTime(first.GetProperty("items")[0].GetProperty("inspectionStartLocal").GetDateTimeOffset().DateTime).ToString("yyyy-MM-dd");
        var day = await Read(await actor.GetAsync($"/api/admin/appointments?search={tag}&from={exactDay}&to={exactDay}"));
        Assert.Equal(1, day.GetProperty("total").GetInt32());
        var summerA = new DateTimeOffset(2099, 7, 1, 20, 30, 0, TimeSpan.Zero).AddSeconds(salt);
        var summerB = new DateTimeOffset(2099, 7, 1, 21, 30, 0, TimeSpan.Zero).AddSeconds(salt);
        await Add(owner.Id, AppointmentStatus.AwaitingInspection, summerA, Now.AddDays(-2));
        var afterMidnight = await Add(owner.Id, AppointmentStatus.AwaitingInspection, summerB, Now.AddDays(-2));
        var summerDay = await Read(await actor.GetAsync($"/api/admin/appointments?search={tag}&from=2099-07-02&to=2099-07-02"));
        var summerItem = Assert.Single(summerDay.GetProperty("items").EnumerateArray());
        Assert.Equal(afterMidnight, summerItem.GetProperty("id").GetGuid());
        Assert.Equal(TimeSpan.FromHours(3), summerItem.GetProperty("inspectionStartLocal").GetDateTimeOffset().Offset);
        foreach (var invalid in new[] { "?page=0", "?pageSize=101", "?sort=unknown", "?status=99", "?from=2099-02-01&to=2099-01-01" })
            Assert.Equal(HttpStatusCode.BadRequest, (await actor.GetAsync("/api/admin/appointments" + invalid)).StatusCode);
    }

    [PostgresFact]
    public async Task DashboardCountsAndManualTasksUseRealHistoryWithoutFinancialData()
    {
        var owner = await User("User", "Dashboard User"); var admin = await User("Admin", "Contact Actor");
        var id = await Add(owner.Id, AppointmentStatus.AwaitingInspection, Now.AddDays(1).AddHours(5).AddMinutes(7).AddSeconds(13), Now.AddMinutes(-5));
        var cancelled = await Add(owner.Id, AppointmentStatus.Cancelled, Now.AddDays(2).AddHours(10).AddSeconds(1), Now.AddMinutes(-4), admin.Id);
        var agreed = await Add(owner.Id, AppointmentStatus.Scheduled, Now.AddDays(3).AddHours(11).AddSeconds(2), Now.AddMinutes(-3), admin.Id);
        var ready = await Add(owner.Id, AppointmentStatus.AwaitingPayment, Now.AddDays(4).AddHours(12).AddSeconds(3), Now.AddMinutes(-2), admin.Id);
        using var actor = await Login(admin.Phone); using var user = await Login(owner.Phone); using var anonymous = Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/admin/dashboard")).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>().GetDashboardAsync(default);
        var dashboard = await Read(await actor.GetAsync("/api/admin/dashboard"));
        var counts = dashboard.GetProperty("counts");
        foreach (var (name, status) in new[] { ("awaitingInspection", AppointmentStatus.AwaitingInspection), ("scheduled", AppointmentStatus.Scheduled), ("inProgress", AppointmentStatus.InProgress), ("awaitingPayment", AppointmentStatus.AwaitingPayment) })
            Assert.Equal(await db.Appointments.CountAsync(a => a.Status == status && (status != AppointmentStatus.AwaitingInspection || !a.InspectionPerformed)), counts.GetProperty(name).GetInt32());
        Assert.Contains(dashboard.GetProperty("upcomingInspections").EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        Assert.Contains(dashboard.GetProperty("newAppointments").EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        Assert.Contains(dashboard.GetProperty("cancellations").EnumerateArray(), x => x.GetProperty("id").GetGuid() == cancelled);
        var tasks = dashboard.GetProperty("contactTasks").EnumerateArray().Where(x => x.GetProperty("appointmentId").GetGuid() == id).ToArray();
        Assert.Contains(tasks, x => x.GetProperty("reason").GetString() == "NewAppointment");
        var allTasks = await scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>().GetContactTasksAsync(0, 10000, default);
        Assert.Contains(allTasks.Items, x => x.AppointmentId == id && x.Reason == ManualContactReason.ScheduleConflictOrReschedule);
        Assert.Contains(dashboard.GetProperty("contactTasks").EnumerateArray(), x => x.GetProperty("appointmentId").GetGuid() == agreed && x.GetProperty("reason").GetString() == "Agreement");
        Assert.Contains(dashboard.GetProperty("contactTasks").EnumerateArray(), x => x.GetProperty("appointmentId").GetGuid() == ready && x.GetProperty("reason").GetString() == "ReadyForPayment");
        var raw = dashboard.GetRawText();
        foreach (var forbidden in new[] { "agreedPrice", "revenue", "expenses", "password", "customerPhone", "Private issue" })
            Assert.DoesNotContain(forbidden, raw, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.NoContent, (await Contact(actor, id, "NewAppointment")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Contact(actor, id, "ScheduleConflictOrReschedule")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Contact(actor, agreed, "Agreement")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Contact(actor, ready, "ReadyForPayment")).StatusCode);
        dashboard = await Read(await actor.GetAsync("/api/admin/dashboard"));
        Assert.DoesNotContain(dashboard.GetProperty("contactTasks").EnumerateArray(), x => x.GetProperty("appointmentId").GetGuid() == id && x.GetProperty("reason").GetString() == "NewAppointment");
        allTasks = await scope.ServiceProvider.GetRequiredService<IAdminOverviewQueries>().GetContactTasksAsync(0, 10000, default);
        Assert.Contains(allTasks.Items, x => x.AppointmentId == id && x.Reason == ManualContactReason.ScheduleConflictOrReschedule);
        Assert.DoesNotContain(dashboard.GetProperty("contactTasks").EnumerateArray(), x => x.GetProperty("appointmentId").GetGuid() == agreed && x.GetProperty("reason").GetString() == "Agreement");
        Assert.DoesNotContain(dashboard.GetProperty("contactTasks").EnumerateArray(), x => x.GetProperty("appointmentId").GetGuid() == ready && x.GetProperty("reason").GetString() == "ReadyForPayment");
        var details = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        Assert.Equal(owner.Phone, details.GetProperty("customerPhone").GetString());
        Assert.Equal("1HGCM82633A123456", details.GetProperty("vin").GetString());
        Assert.Equal("Private issue", details.GetProperty("problemDescription").GetString());
        var contacts = details.GetProperty("manualContacts").EnumerateArray().ToArray(); Assert.Equal(2, contacts.Length);
        Assert.All(contacts, c => { Assert.Equal("Contact Actor", c.GetProperty("actorName").GetString()); Assert.Equal(Now, c.GetProperty("recordedAtUtc").GetDateTimeOffset()); });
        Assert.Empty(details.GetProperty("assignments").EnumerateArray());
        var own = await Read(await user.GetAsync($"/api/appointments/{id}"));
        Assert.False(own.TryGetProperty("manualContacts", out _)); Assert.False(own.TryGetProperty("customerPhone", out _));
        var audit = await db.AdminAuditEvents.AsNoTracking().Where(e => e.ObjectId == id.ToString() && e.Action == "ManualContactRecorded").ToListAsync();
        Assert.Equal(2, audit.Count); Assert.All(audit, e => Assert.Equal(admin.Id, e.ActorId));
        Assert.Equal(2, await db.ManualContactEvents.CountAsync(e => e.AppointmentId == id));

        // A subsequent real schedule change can make a conflict require contact again.
        var weekly = scope.ServiceProvider.GetRequiredService<IInspectionScheduleService>();
        var exceptions = scope.ServiceProvider.GetRequiredService<IInspectionExceptionsService>();
        var laterClock = new FixedClock(Now.AddMinutes(1));
        var calendar = new InspectionCalendarService(db, weekly, exceptions, new AdminAuditWriter(db, laterClock), laterClock);
        var current = await weekly.GetAsync(default);
        WeeklyInterval[] next = [new(DayOfWeek.Monday, new TimeOnly(1, 0), new TimeOnly(1, 30))];
        if (current.Intervals.SequenceEqual(next)) next = [new(DayOfWeek.Tuesday, new TimeOnly(1, 0), new TimeOnly(1, 30))];
        var preview = await calendar.ChangeWeeklyAsync(admin.Id, current.Version, next, true, null, default);
        db.ChangeTracker.Clear();
        var update = await calendar.ChangeWeeklyAsync(admin.Id, current.Version, next, false, preview.Preview!.ConfirmationToken, default);
        Assert.Equal(ScheduleUpdateResult.Success, update.Status);
        dashboard = await Read(await actor.GetAsync("/api/admin/dashboard"));
        Assert.Contains(dashboard.GetProperty("contactTasks").EnumerateArray(), x => x.GetProperty("appointmentId").GetGuid() == id && x.GetProperty("reason").GetString() == "ScheduleConflictOrReschedule");
    }

    [PostgresFact]
    public async Task ManualContactValidatesRolesReasonsCsrfAndRollsBackWhenAuditFails()
    {
        var owner = await User("User", "User"); var admin = await User("Admin", "Admin"); var super = await User("SuperAdmin", "Super");
        var id = await Add(owner.Id, AppointmentStatus.AwaitingInspection, Now.AddDays(5).AddSeconds(RandomNumberGenerator.GetInt32(1, 20000)), Now.AddMinutes(-1));
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone); using var supervisor = await Login(super.Phone); using var anonymous = Client();
        var url = $"/api/admin/appointments/{id}/manual-contact";
        var body = new { reason = "Agreement", version = 1, customerPhone = owner.Phone, customerName = "User" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(url, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostAsJsonAsync(url, body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await actor.PostAsJsonAsync($"/api/admin/appointments/{Guid.NewGuid()}/manual-contact", body)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(url, new { reason = 99, version = 1, customerPhone = owner.Phone, customerName = "User" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(url, new { reason = "Agreement", version = 1, customerPhone = owner.Phone, customerName = "User", actorId = owner.Id })).StatusCode);
        actor.DefaultRequestHeaders.Remove("RequestVerificationToken");
        Assert.Equal(HttpStatusCode.BadRequest, (await actor.PostAsJsonAsync(url, body)).StatusCode);
        await Token(actor);
        var details = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        var currentVersion = details.GetProperty("version").GetUInt32();
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(url, new { reason = "Agreement", version = currentVersion, customerPhone = "+380000000000", customerName = "User" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await actor.PostAsJsonAsync(url, new { reason = "Agreement", version = unchecked(currentVersion + 1), customerPhone = owner.Phone, customerName = "User" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Contact(supervisor, id, "ReadyForPayment")).StatusCode);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_manual_contact_audit_test() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN IF NEW."Action" = 'ManualContactRecorded' THEN RAISE EXCEPTION 'simulated audit failure'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER reject_manual_contact_audit_test BEFORE INSERT ON "AdminAuditEvents" FOR EACH ROW EXECUTE FUNCTION reject_manual_contact_audit_test();
            """);
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, (await Contact(actor, id, "Agreement")).StatusCode);
            var events = await db.ManualContactEvents.Where(e => e.AppointmentId == id).ToListAsync();
            var existing = Assert.Single(events); Assert.Equal(ManualContactReason.ReadyForPayment, existing.Reason); Assert.Equal(super.Id, existing.ActorId);
            Assert.Single(await db.AdminAuditEvents.Where(e => e.ObjectId == id.ToString() && e.Action == "ManualContactRecorded").ToListAsync());
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_manual_contact_audit_test ON \"AdminAuditEvents\"; DROP FUNCTION reject_manual_contact_audit_test();"); }
    }

    [PostgresFact]
    public async Task TerminalOrdersRejectContactWithoutChangingHistoryAndStayVisibleInCalendar()
    {
        var owner = await User("User", "Owner"); var admin = await User("Admin", "Operator");
        var firstSlot = Now.AddDays(300).AddSeconds(37);
        var completed = await Add(owner.Id, AppointmentStatus.Completed, firstSlot, Now.AddDays(-1), admin.Id);
        var cancelled = await Add(owner.Id, AppointmentStatus.Cancelled, firstSlot.AddSeconds(1), Now.AddDays(-1), admin.Id);
        using var actor = await Login(admin.Phone);
        await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        foreach (var id in new[] { completed, cancelled })
            db.ManualContactEvents.Add(new ManualContactEvent(id, ManualContactReason.Agreement, admin.Id, Now.AddHours(-1)));
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var before = new Dictionary<Guid, JsonElement>();
        foreach (var id in new[] { completed, cancelled }) before[id] = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        var conflictRows = await scope.ServiceProvider.GetRequiredService<IInspectionCalendarService>().GetCurrentConflictsAsync(default);
        Assert.DoesNotContain(conflictRows, item => item.Id == completed);
        var dashboard = await Read(await actor.GetAsync("/api/admin/dashboard"));
        Assert.DoesNotContain(dashboard.GetProperty("contactTasks").EnumerateArray(), task => task.GetProperty("appointmentId").GetGuid() == completed || task.GetProperty("appointmentId").GetGuid() == cancelled);
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(firstSlot, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv")).DateTime);
        var day = await Read(await actor.GetAsync($"/api/admin/inspection-calendar?date={date:yyyy-MM-dd}"));
        Assert.Contains(day.EnumerateArray(), item => item.GetProperty("id").GetGuid() == completed);
        Assert.Contains(day.EnumerateArray(), item => item.GetProperty("id").GetGuid() == cancelled);
        foreach (var id in new[] { completed, cancelled })
        {
            using var response = await actor.PostAsJsonAsync($"/api/admin/appointments/{id}/manual-contact", new { reason = "ScheduleConflictOrReschedule", version = before[id].GetProperty("version").GetUInt32(), customerPhone = owner.Phone, customerName = "Owner" });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(409, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetInt32());
            var after = await Read(await actor.GetAsync($"/api/appointments/{id}"));
            Assert.Equal(before[id].GetProperty("status").GetString(), after.GetProperty("status").GetString());
            Assert.Equal(before[id].GetProperty("version").GetUInt32(), after.GetProperty("version").GetUInt32());
            Assert.Equal(before[id].GetProperty("history").GetArrayLength(), after.GetProperty("history").GetArrayLength());
            var contact = Assert.Single(after.GetProperty("manualContacts").EnumerateArray());
            Assert.Equal("Agreement", contact.GetProperty("reason").GetString());
            Assert.Equal("Operator", contact.GetProperty("actorName").GetString());
            Assert.Single(await db.ManualContactEvents.AsNoTracking().Where(e => e.AppointmentId == id).ToListAsync());
            Assert.Empty(await db.AdminAuditEvents.AsNoTracking().Where(e => e.ObjectId == id.ToString() && e.Action == "ManualContactRecorded").ToListAsync());
        }
    }

    [PostgresFact]
    public async Task ContactAndTerminalCommandsSerializeInBothOrders()
    {
        var owner = await User("User", "Owner"); var admin = await User("Admin", "Operator");
        using var actor = await Login(admin.Phone); using var other = await Login(admin.Phone);
        var cases = new[] { (AppointmentStatus.AwaitingPayment, "Completed"), (AppointmentStatus.Scheduled, "Cancelled") };
        var index = 0;
        foreach (var (initial, terminal) in cases)
        foreach (var contactFirst in new[] { false, true })
        {
            var id = await Add(owner.Id, initial, Now.AddDays(320 + index++).AddSeconds(37), Now.AddDays(-1), admin.Id);
            var version = (await Read(await actor.GetAsync($"/api/appointments/{id}"))).GetProperty("version").GetUInt32();
            await using var scope = factory.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await using var gate = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Appointments\" WHERE \"Id\" = {id} FOR UPDATE");
            Task<HttpResponseMessage> Contact() => other.PostAsJsonAsync($"/api/admin/appointments/{id}/manual-contact", new { reason = "Agreement", version, customerPhone = owner.Phone, customerName = "Owner" });
            Task<HttpResponseMessage> Finish() => terminal == "Completed"
                ? actor.PostAsJsonAsync($"/api/admin/appointments/{id}/transition", new { version, target = terminal, paymentReceived = true, vehicleHandedOver = true })
                : actor.PostAsJsonAsync($"/api/admin/appointments/{id}/cancel", new { version, confirmed = true, reason = "test", workplaceReleased = true });
            var first = contactFirst ? Contact() : Finish();
            await WaitForAppointmentLockWaiters(db, first, 1);
            var second = contactFirst ? Finish() : Contact();
            await WaitForAppointmentLockWaiters(db, second, 2);
            await gate.CommitAsync();
            using var firstResult = await first; using var secondResult = await second;
            Assert.Equal(HttpStatusCode.NoContent, firstResult.StatusCode);
            Assert.Equal(contactFirst ? HttpStatusCode.NoContent : HttpStatusCode.Conflict, secondResult.StatusCode);
            db.ChangeTracker.Clear();
            var terminalStatus = Enum.Parse<AppointmentStatus>(terminal);
            Assert.Equal(terminalStatus, (await db.Appointments.AsNoTracking().SingleAsync(a => a.Id == id)).Status);
            Assert.Equal(contactFirst ? 1 : 0, await db.ManualContactEvents.CountAsync(e => e.AppointmentId == id));
            Assert.Equal(contactFirst ? 1 : 0, await db.AdminAuditEvents.CountAsync(e => e.ObjectId == id.ToString() && e.Action == "ManualContactRecorded"));
            Assert.Single(await db.AppointmentStatusEvents.Where(e => e.AppointmentId == id && e.ToStatus == terminalStatus).ToListAsync());
        }
    }

    private static async Task WaitForAppointmentLockWaiters(ApplicationDbContext db, Task request, int expected)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            Assert.False(request.IsCompleted, "The request completed before the appointment lock was released.");
            // PostgreSQL caches statistics within a transaction; refresh while the gate lock is held.
            await db.Database.ExecuteSqlRawAsync("SELECT pg_stat_clear_snapshot()");
            var waiting = await db.Database.SqlQueryRaw<int>("""
                SELECT count(*)::int AS "Value" FROM pg_stat_activity
                WHERE datname = current_database() AND wait_event_type = 'Lock'
                  AND query ILIKE '%FROM "Appointments"%FOR UPDATE%'
                """).SingleAsync();
            if (waiting >= expected) return;
            await Task.Delay(25);
        }
        var states = await db.Database.SqlQueryRaw<string>("""
            SELECT concat(coalesce(state, '-'), '/', coalesce(wait_event_type, '-'), '/', coalesce(wait_event, '-'), '/', left(query, 50)) AS "Value"
            FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()
            """).ToListAsync();
        throw new TimeoutException($"Expected {expected} appointment lock waiters: {string.Join("; ", states)}");
    }

    [PostgresFact]
    public async Task AdminDetailsExposePaymentConfirmationButOwnerDoesNot()
    {
        var owner = await User("User", "Owner"); var admin = await User("Admin", "Auditor");
        var id = await Add(owner.Id, AppointmentStatus.Completed, Now.AddDays(7).AddSeconds(RandomNumberGenerator.GetInt32(1, 20000)), Now.AddDays(-2), admin.Id);
        using var actor = await Login(admin.Phone); using var customer = await Login(owner.Phone);
        var details = await Read(await actor.GetAsync($"/api/appointments/{id}"));
        var payment = details.GetProperty("paymentConfirmation");
        Assert.Equal("Auditor", payment.GetProperty("actorName").GetString());
        Assert.Equal(Now.AddHours(-1), payment.GetProperty("paidAtUtc").GetDateTimeOffset());
        Assert.Equal(Now.AddHours(-1), payment.GetProperty("handedOverAtUtc").GetDateTimeOffset());
        var own = await Read(await customer.GetAsync($"/api/appointments/{id}"));
        Assert.False(own.TryGetProperty("paymentConfirmation", out _));
    }
}
