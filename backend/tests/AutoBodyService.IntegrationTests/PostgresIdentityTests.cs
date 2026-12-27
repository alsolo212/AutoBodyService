using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace AutoBodyService.IntegrationTests;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AUTOBODY_IDENTITY_POSTGRES")))
            Skip = "Run scripts/test-identity-postgres.sh to start a disposable PostgreSQL container.";
    }
}

[CollectionDefinition("PostgresIdentity", DisableParallelization = true)]
public sealed class PostgresIdentityCollection : ICollectionFixture<PostgresIdentityFixture>;

public sealed class PostgresIdentityFixture : IAsyncLifetime
{
    private string? originalConnection;
    private bool configured;
    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public async Task InitializeAsync()
    {
        var connection = Environment.GetEnvironmentVariable("AUTOBODY_IDENTITY_POSTGRES");
        if (string.IsNullOrEmpty(connection)) return;
        var container = Environment.GetEnvironmentVariable("AUTOBODY_IDENTITY_CONTAINER") ?? "";
        var settings = new NpgsqlConnectionStringBuilder(connection);
        if (!container.StartsWith("autobody-identity-test-", StringComparison.Ordinal) || settings.Host != "127.0.0.1" ||
            settings.Database != "autobody_identity_test" || settings.Username != "autobody_identity_test")
            throw new InvalidOperationException("Integration tests require the disposable database created by the test script.");
        var label = await Docker("inspect", "--format", "{{index .Config.Labels \"autobody.identity.disposable\"}}", container);
        var port = await Docker("port", container, "5432/tcp");
        if (label.Trim() != "true" || port.Trim() != $"127.0.0.1:{settings.Port}")
            throw new InvalidOperationException("The disposable test container could not be verified.");
        originalConnection = Environment.GetEnvironmentVariable("ConnectionStrings__AutoBodyService");
        Environment.SetEnvironmentVariable("ConnectionStrings__AutoBodyService", connection);
        configured = true;
        Factory = new WebApplicationFactory<Program>();
        await using var scope = Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.MigrateAsync();
        // Existing lifecycle fixtures exercise status and audit independently of capacity.
        (await db.RepairCapacity.SingleAsync()).Workplaces = 10000;
        await db.SaveChangesAsync();
    }
    public async Task DisposeAsync()
    {
        if (Factory is not null) await Factory.DisposeAsync();
        if (configured) Environment.SetEnvironmentVariable("ConnectionStrings__AutoBodyService", originalConnection);
    }
    private static async Task<string> Docker(params string[] args)
    {
        var info = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Docker is required.");
        var output = await process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException("Unable to verify disposable database: " + error);
        return output;
    }
}

[Collection("PostgresIdentity")]
public sealed class PostgresIdentityTests(PostgresIdentityFixture fixture) : IDisposable
{
    private readonly WebApplicationFactory<Program> factory = fixture.Factory is not null
        ? new WebApplicationFactory<Program>() : throw new InvalidOperationException("Database fixture is unavailable.");
    public void Dispose() => factory.Dispose();
    private const string Password = "Example-password-123!";
    private const string NewPassword = "Another-password-123!";
    private HttpClient Client(bool cookies = true) => factory.CreateClient(new()
        { BaseAddress = new Uri("https://localhost"), HandleCookies = cookies, AllowAutoRedirect = false });
    private static string Phone() => "+380" + RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000);
    private static async Task Token(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/antiforgery");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), s => s.StartsWith("XSRF-TOKEN="));
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        client.DefaultRequestHeaders.Add("RequestVerificationToken", Uri.UnescapeDataString(cookie.Split(';')[0]["XSRF-TOKEN=".Length..]));
    }
    private static async Task<string> Login(HttpClient client, string phone)
    {
        await Token(client);
        using var response = await client.PostAsJsonAsync("/api/auth/login", new { phone, password = Password });
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        return Assert.Single(response.Headers.GetValues("Set-Cookie"), s => s.StartsWith(".AspNetCore.Identity.Application="));
    }
    private async Task<ApplicationUser> CreateUser(string phone, bool temporary = false)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { Name = "Test", UserName = phone, PhoneNumber = phone, PhoneNormalized = phone, MustChangePassword = temporary };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, ApplicationRoles.User)).Succeeded);
        return user;
    }

    [PostgresFact]
    public async Task RegistrationNormalizesPhoneAssignsOnlyUserAndRejectsElevation()
    {
        var phone = Phone();
        using var client = Client();
        await Token(client);
        using var response = await client.PostAsJsonAsync("/api/auth/register", new { name = "Test", phone = "0" + phone[4..], password = Password, role = "SuperAdmin", roles = new[] { "Admin" } });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByNameAsync(phone);
        Assert.NotNull(user);
        Assert.Equal(phone, user.PhoneNormalized);
        Assert.Equal(phone, user.PhoneNumber);
        Assert.Equal(new[] { ApplicationRoles.User }, await users.GetRolesAsync(user));
        Assert.True(await users.CheckPasswordAsync(user, Password));
        Assert.NotEqual(Password, user.PasswordHash);
    }

    [PostgresFact]
    public async Task ConcurrentRegistrationKeepsPhoneUniqueAndResponsesIndistinguishable()
    {
        var phone = Phone();
        using var a = Client(); using var b = Client();
        await Token(a); await Token(b);
        var requests = await Task.WhenAll(
            a.PostAsJsonAsync("/api/auth/register", new { name = "First", phone, password = Password }),
            b.PostAsJsonAsync("/api/auth/register", new { name = "Second", phone = phone[1..], password = Password }));
        using var first = requests[0]; using var second = requests[1];
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.Equal(1, await db.Users.CountAsync(user => user.PhoneNormalized == phone));
    }

    [PostgresFact]
    public async Task PauseBufferMigrationNormalizesZeroAndEnforcesBounds()
    {
        var connection = Environment.GetEnvironmentVariable("AUTOBODY_IDENTITY_POSTGRES")!;
        var schema = "pause_buffer_migration_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(connection); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema };
            var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(settings.ConnectionString).Options;
            await using var db = new ApplicationDbContext(options); var migrator = db.GetService<IMigrator>();
            const string previous = "20261220203657_RepairActualDates";
            await migrator.MigrateAsync(previous);
            await db.Database.ExecuteSqlRawAsync("UPDATE \"RepairCapacity\" SET \"PauseBufferDays\" = 0");
            await migrator.MigrateAsync();
            Assert.Equal(1, (await db.RepairCapacity.AsNoTracking().SingleAsync()).PauseBufferDays);
            foreach (var invalid in new[] { 0, 16 })
                Assert.Equal(PostgresErrorCodes.CheckViolation, (await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"RepairCapacity\" SET \"PauseBufferDays\" = {invalid}"))).SqlState);
            await db.Database.ExecuteSqlRawAsync("UPDATE \"RepairCapacity\" SET \"PauseBufferDays\" = DEFAULT");
            Assert.Equal(2, (await db.RepairCapacity.AsNoTracking().SingleAsync()).PauseBufferDays);
            await migrator.MigrateAsync(previous);
            await db.Database.ExecuteSqlRawAsync("UPDATE \"RepairCapacity\" SET \"PauseBufferDays\" = 15");
            await migrator.MigrateAsync();
            Assert.Equal(15, (await db.RepairCapacity.AsNoTracking().SingleAsync()).PauseBufferDays);
        }
        finally { await using var drop = new NpgsqlCommand($"DROP SCHEMA \"{schema}\" CASCADE", admin); await drop.ExecuteNonQueryAsync(); }
    }

    [PostgresFact]
    public async Task ActualRepairDateMigrationLeavesLegacyFactsUnknownAndProtectsNewDatesOnRollback()
    {
        var connection = Environment.GetEnvironmentVariable("AUTOBODY_IDENTITY_POSTGRES")!;
        var schema = "actual_repair_migration_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(connection); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema };
            var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(settings.ConnectionString).Options;
            await using var db = new ApplicationDbContext(options); var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261220135203_RepairTermination");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "AspNetUsers" ("Id", "Name", "PhoneNormalized", "MustChangePassword", "IsBlocked", "UserName", "NormalizedUserName", "EmailConfirmed", "PhoneNumber", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
                VALUES ('actual-user', 'Test', '+380000000000', false, false, '+380000000000', '+380000000000', false, '+380000000000', false, false, false, 0);
                INSERT INTO "Appointments" ("Id", "UserId", "CreatedById", "InspectionStartUtc", "Make", "Model", "ProblemDescription", "Status", "CreatedAtUtc")
                VALUES ('00000000-0000-0000-0000-000000000081', 'actual-user', 'actual-user', '2030-01-01T00:00:00Z', 'Test', 'Active', 'Issue', 2, '2029-01-01T00:00:00Z'),
                       ('00000000-0000-0000-0000-000000000082', 'actual-user', 'actual-user', '2030-01-02T00:00:00Z', 'Test', 'Completed', 'Issue', 4, '2029-01-01T00:00:00Z');
                INSERT INTO "AppointmentStatusEvents" ("Id", "AppointmentId", "FromStatus", "ToStatus", "ActorId", "ChangedAtUtc", "IsCorrection")
                VALUES ('00000000-0000-0000-0000-000000000083', '00000000-0000-0000-0000-000000000081', 1, 2, 'actual-user', '2029-12-01T00:00:00Z', false);
                """);
            await migrator.MigrateAsync();
            var orders = await db.Appointments.AsNoTracking().ToListAsync();
            Assert.Equal(2, orders.Count); Assert.All(orders, o => { Assert.Null(o.ActualRepairStartedOn); Assert.Null(o.ActualRepairFinishedOn); });
            Assert.Equal(1, await db.AppointmentStatusEvents.CountAsync());
            await db.Database.ExecuteSqlRawAsync("UPDATE \"Appointments\" SET \"ActualRepairStartedOn\" = DATE '2030-01-01' WHERE \"Model\" = 'Active'");
            var rollback = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync("20261220135203_RepairTermination"));
            Assert.Contains("actual repair dates exist", rollback.MessageText);
            // Later migrations can already have rolled back before the guarded migration refuses.
            await migrator.MigrateAsync();
            Assert.Equal(new DateOnly(2030, 1, 1), (await db.Appointments.AsNoTracking().SingleAsync(o => o.Model == "Active")).ActualRepairStartedOn);
        }
        finally { await using var drop = new NpgsqlCommand($"DROP SCHEMA \"{schema}\" CASCADE", admin); await drop.ExecuteNonQueryAsync(); }
    }

    [PostgresFact]
    public async Task InspectionFactMigrationUsesHistoryWithoutInventingDatesOrReusingChangedSlots()
    {
        var connection = Environment.GetEnvironmentVariable("AUTOBODY_IDENTITY_POSTGRES")!;
        var schema = "inspection_migration_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(connection); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema };
            var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(settings.ConnectionString).Options;
            await using var db = new ApplicationDbContext(options); var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261212085513_AuditActorRoles");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "AspNetUsers" ("Id", "Name", "PhoneNormalized", "MustChangePassword", "IsBlocked", "UserName", "NormalizedUserName", "EmailConfirmed", "PhoneNumber", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
                VALUES ('inspection-user', 'Test', '+380000000000', false, false, '+380000000000', '+380000000000', false, '+380000000000', false, false, false, 0);
                INSERT INTO "Appointments" ("Id", "UserId", "CreatedById", "InspectionStartUtc", "Make", "Model", "ProblemDescription", "Status", "CreatedAtUtc")
                VALUES ('00000000-0000-0000-0000-000000000011', 'inspection-user', 'inspection-user', '2030-01-01T00:00:00Z', 'Test', 'Known', 'Issue', 1, '2029-01-01T00:00:00Z'),
                       ('00000000-0000-0000-0000-000000000012', 'inspection-user', 'inspection-user', '2030-01-02T00:00:00Z', 'Test', 'Changed', 'Issue', 0, '2029-01-01T00:00:00Z'),
                       ('00000000-0000-0000-0000-000000000013', 'inspection-user', 'inspection-user', '2030-01-03T00:00:00Z', 'Test', 'Unknown', 'Issue', 0, '2029-01-01T00:00:00Z');
                INSERT INTO "AppointmentStatusEvents" ("Id", "AppointmentId", "FromStatus", "ToStatus", "ActorId", "ChangedAtUtc", "IsCorrection", "PreviousInspectionStartUtc", "NewInspectionStartUtc")
                VALUES ('00000000-0000-0000-0000-000000000021', '00000000-0000-0000-0000-000000000011', 0, 1, 'inspection-user', '2029-02-01T00:00:00Z', false, NULL, NULL),
                       ('00000000-0000-0000-0000-000000000022', '00000000-0000-0000-0000-000000000012', 0, 1, 'inspection-user', '2029-02-01T00:00:00Z', false, NULL, NULL),
                       ('00000000-0000-0000-0000-000000000023', '00000000-0000-0000-0000-000000000012', 5, 0, 'inspection-user', '2029-03-01T00:00:00Z', true, '2030-01-01T00:00:00Z', '2030-01-02T00:00:00Z');
                """);
            await migrator.MigrateAsync();
            var orders = await db.Appointments.AsNoTracking().OrderBy(x => x.Model).ToListAsync();
            var known = Assert.Single(orders, x => x.Model == "Known");
            Assert.True(known.InspectionPerformed); Assert.Null(known.InspectionPerformedOn);
            Assert.Null(known.InspectionRecordedAtUtc); Assert.Null(known.InspectionRecordedById);
            Assert.Equal(known.InspectionStartUtc, known.InspectedBookingStartUtc);
            Assert.False(Assert.Single(orders, x => x.Model == "Changed").InspectionPerformed);
            Assert.False(Assert.Single(orders, x => x.Model == "Unknown").InspectionPerformed);
            var rollback = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync("20261212085513_AuditActorRoles"));
            Assert.Contains("inspection facts", rollback.MessageText);
        }
        finally { await using var drop = new NpgsqlCommand($"DROP SCHEMA \"{schema}\" CASCADE", admin); await drop.ExecuteNonQueryAsync(); }
    }

    [PostgresFact]
    public async Task RegistrationMigrationPreservesExistingOrdersWithoutInventingNumbers()
    {
        // The fixture verifies this is the disposable PostgreSQL container; use an isolated schema within it.
        var connection = Environment.GetEnvironmentVariable("AUTOBODY_IDENTITY_POSTGRES")!;
        var schema = "plate_migration_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(connection); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema };
            var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(settings.ConnectionString).Options;
            await using var db = new ApplicationDbContext(options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261121082427_StatusCorrectionAndPriceHistory");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "AspNetUsers" ("Id", "Name", "PhoneNormalized", "MustChangePassword", "IsBlocked", "UserName", "NormalizedUserName", "EmailConfirmed", "PhoneNumber", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
                VALUES ('migration-user', 'Test', '+380000000000', false, false, '+380000000000', '+380000000000', false, '+380000000000', false, false, false, 0);
                INSERT INTO "Appointments" ("Id", "UserId", "CreatedById", "InspectionStartUtc", "Vin", "Make", "Model", "ProblemDescription", "Status", "CreatedAtUtc")
                VALUES ('00000000-0000-0000-0000-000000000001', 'migration-user', 'migration-user', '2030-01-01T00:00:00Z', '1HGCM82633A123456', 'Test', 'First', 'Issue', 2, '2029-01-01T00:00:00Z'),
                       ('00000000-0000-0000-0000-000000000002', 'migration-user', 'migration-user', '2030-01-02T00:00:00Z', NULL, 'Test', 'Second', 'Issue', 4, '2029-01-01T00:00:00Z');
                """);
            await migrator.MigrateAsync();
            var orders = await db.Appointments.AsNoTracking().OrderBy(x => x.Model).ToListAsync();
            Assert.Equal(2, orders.Count);
            Assert.All(orders, order => Assert.Null(order.RegistrationNumber));
            Assert.Equal("1HGCM82633A123456", orders[0].Vin); Assert.Equal(AutoBodyService.Domain.Appointments.AppointmentStatus.InProgress, orders[0].Status);
            Assert.Null(orders[1].Vin); Assert.Equal(AutoBodyService.Domain.Appointments.AppointmentStatus.Completed, orders[1].Status);
            Assert.All(orders, order => Assert.Equal("migration-user", order.UserId));
            await db.Database.ExecuteSqlRawAsync("UPDATE \"Appointments\" SET \"RegistrationNumber\" = 'TEST-42' WHERE \"Model\" = 'First'");
            var rollback = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync("20261121082427_StatusCorrectionAndPriceHistory"));
            Assert.Contains("vehicle registration numbers exist", rollback.MessageText);
            Assert.Equal("TEST-42", await db.Appointments.AsNoTracking().Where(order => order.Model == "First").Select(order => order.RegistrationNumber).SingleAsync());
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA \"{schema}\" CASCADE", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgresFact]
    public async Task AuditRoleMigrationPreservesLegacyEventsAndPreventsLossOnRollback()
    {
        var connection = Environment.GetEnvironmentVariable("AUTOBODY_IDENTITY_POSTGRES")!;
        var schema = "audit_migration_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(connection); await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var settings = new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema };
            var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(settings.ConnectionString).Options;
            await using var db = new ApplicationDbContext(options);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("20261211151836_AppointmentRegistrationNumber");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "AspNetUsers" ("Id", "Name", "PhoneNormalized", "MustChangePassword", "IsBlocked", "UserName", "NormalizedUserName", "EmailConfirmed", "PhoneNumber", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
                VALUES ('audit-user', 'Test', '+380000000000', false, false, '+380000000000', '+380000000000', false, '+380000000000', false, false, false, 0);
                INSERT INTO "AdminAuditEvents" ("Id", "ActorId", "Action", "ObjectType", "ObjectId", "OccurredAtUtc", "Details")
                VALUES ('00000000-0000-0000-0000-000000000001', 'audit-user', 'WorkshopPhoneChanged', 'WorkshopContacts', '1', '2030-01-01T00:00:00Z', '{{}}');
                """);
            await migrator.MigrateAsync();
            var legacy = await db.AdminAuditEvents.AsNoTracking().SingleAsync();
            Assert.Null(legacy.ActorRoles);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT INTO "AspNetUserRoles" ("UserId", "RoleId") SELECT 'audit-user', "Id" FROM "AspNetRoles" WHERE "Name" IN ('Admin', 'User');
                INSERT INTO "AdminAuditEvents" ("Id", "ActorId", "Action", "ObjectType", "ObjectId", "OccurredAtUtc", "Details")
                VALUES ('00000000-0000-0000-0000-000000000002', 'audit-user', 'WorkshopPhoneChanged', 'WorkshopContacts', '1', '2030-01-02T00:00:00Z', '{{}}');
                """);
            var latest = await db.AdminAuditEvents.AsNoTracking().SingleAsync(e => e.Id != legacy.Id);
            Assert.Equal(new[] { "Admin", "User" }, latest.ActorRoles);
            var error = await Assert.ThrowsAsync<PostgresException>(() => migrator.MigrateAsync("20261211151836_AppointmentRegistrationNumber"));
            Assert.Contains("audit role snapshots exist", error.MessageText);
            Assert.Null((await db.AdminAuditEvents.AsNoTracking().SingleAsync(e => e.Id == legacy.Id)).ActorRoles);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA \"{schema}\" CASCADE", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgresFact]
    public async Task ConcurrentPhoneChangesToSameNumberHaveOneWinner()
    {
        var firstUser = await CreateUser(Phone()); var secondUser = await CreateUser(Phone());
        var target = Phone();
        using var firstClient = Client(); using var secondClient = Client();
        await Login(firstClient, firstUser.PhoneNormalized); await Login(secondClient, secondUser.PhoneNormalized);
        await Token(firstClient); await Token(secondClient);
        var responses = await Task.WhenAll(
            firstClient.PostAsJsonAsync("/api/auth/change-phone", new { expectedPhone = firstUser.PhoneNormalized, newPhone = target, currentPassword = Password }),
            secondClient.PostAsJsonAsync("/api/auth/change-phone", new { expectedPhone = secondUser.PhoneNormalized, newPhone = target, currentPassword = Password }));
        using var first = responses[0]; using var second = responses[1];
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Conflict);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var accounts = await db.Users.Where(user => user.Id == firstUser.Id || user.Id == secondUser.Id).ToListAsync();
        Assert.Equal(2, accounts.Count);
        Assert.Single(accounts, user => user.PhoneNormalized == target);
        Assert.All(accounts, user => { Assert.Equal(user.PhoneNormalized, user.UserName); Assert.Equal(user.PhoneNormalized, user.NormalizedUserName); Assert.Equal(user.PhoneNormalized, user.PhoneNumber); });
    }

    [PostgresFact]
    public async Task PostgreSqlConstraintsRejectInvalidAndDuplicatePhones()
    {
        var phone = Phone();
        await CreateUser(phone);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var index = await db.Database.SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'IX_AspNetUsers_PhoneNormalized'").SingleAsync();
        Assert.Contains("UNIQUE INDEX", index, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PhoneNormalized", index, StringComparison.Ordinal);
        db.Users.Add(new ApplicationUser { Name = "Test", PhoneNormalized = phone, PhoneNumber = phone, UserName = phone, NormalizedUserName = phone });
        var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(duplicate.InnerException).SqlState);
        db.ChangeTracker.Clear();
        db.Users.Add(new ApplicationUser { Name = "Test", PhoneNormalized = "invalid", PhoneNumber = "invalid", UserName = "invalid" });
        var invalid = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var error = Assert.IsType<PostgresException>(invalid.InnerException);
        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal("CK_Users_PhoneNormalized", error.ConstraintName);
    }

    [PostgresFact]
    public async Task PasswordVerificationAndProtectedPersistentCookie()
    {
        var phone = Phone(); await CreateUser(phone);
        using var client = Client(); await Token(client);
        using var wrong = await client.PostAsJsonAsync("/api/auth/login", new { phone, password = "Incorrect-password-123!" });
        using var unknown = await client.PostAsJsonAsync("/api/auth/login", new { phone = Phone(), password = "Incorrect-password-123!" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        var a = await wrong.Content.ReadFromJsonAsync<JsonElement>(); var b = await unknown.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(a.GetProperty("title").GetString(), b.GetProperty("title").GetString());
        var beforeLogin = DateTimeOffset.UtcNow;
        var cookie = await Login(client, phone);
        var expiresText = Assert.Single(cookie.Split(';'), part => part.TrimStart().StartsWith("expires=", StringComparison.OrdinalIgnoreCase)).Trim()["expires=".Length..];
        var expires = DateTimeOffset.Parse(expiresText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        Assert.InRange(expires - beforeLogin, TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1), TimeSpan.FromDays(7) + TimeSpan.FromMinutes(1));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        using var session = await client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        var body = await session.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "language", "mustChangePassword", "name", "phone", "roles" }, body.EnumerateObject().Select(p => p.Name).OrderBy(n => n).ToArray());
        Assert.Equal(phone, body.GetProperty("phone").GetString());
    }

    [PostgresFact]
    public async Task AntiforgeryAndAnonymousRestrictionsProtectMutations()
    {
        var phone = Phone(); await CreateUser(phone);
        using var client = Client();
        using var anonymous = await client.GetAsync("/api/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        await Token(client);
        using var noCookieLogin = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, noCookieLogin.StatusCode);
        await Login(client, phone);
        client.DefaultRequestHeaders.Remove("RequestVerificationToken");
        using var missing = await client.PatchAsJsonAsync("/api/profile", new { name = "Changed" });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        client.DefaultRequestHeaders.Add("RequestVerificationToken", "invalid");
        using var bad = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        using var profile = await client.GetAsync("/api/profile");
        Assert.Equal("Test", (await profile.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("name").GetString());
    }

    [PostgresFact]
    public async Task ProfileOwnershipIgnoresForeignQueryAndRejectsForeignMutation()
    {
        var mine = await CreateUser(Phone()); var theirs = await CreateUser(Phone());
        using var client = Client(); await Login(client, mine.PhoneNormalized); await Token(client);
        using var get = await client.GetAsync("/api/profile?userId=" + theirs.Id);
        var body = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(mine.PhoneNormalized, body.GetProperty("phone").GetString());
        using var otherRoute = await client.GetAsync("/api/profile/" + theirs.Id);
        Assert.Equal(HttpStatusCode.NotFound, otherRoute.StatusCode);
        using var patch = await client.PatchAsJsonAsync("/api/profile", new { name = "Intrusion", userId = theirs.Id, phone = theirs.PhoneNormalized });
        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.Equal("Test", (await users.FindByIdAsync(theirs.Id))!.Name);
    }

    [PostgresFact]
    public async Task TemporaryPasswordRestrictsProfileUntilSuccessfulChange()
    {
        var user = await CreateUser(Phone(), temporary: true);
        using var client = Client(); var oldCookie = await Login(client, user.PhoneNormalized); await Token(client);
        using var before = await client.GetAsync("/api/profile"); Assert.Equal(HttpStatusCode.Forbidden, before.StatusCode);
        using var bad = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = "Incorrect-password-123!", newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        using var still = await client.GetAsync("/api/auth/session");
        Assert.True((await still.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChangePassword").GetBoolean());
        using var change = await client.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = Password, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        using var after = await client.GetAsync("/api/profile"); Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        using var session = await client.GetAsync("/api/auth/session");
        Assert.False((await session.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChangePassword").GetBoolean());
        using var replay = Client(false); replay.DefaultRequestHeaders.Add("Cookie", oldCookie.Split(';')[0]);
        using var rejected = await replay.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }

    [PostgresFact]
    public async Task LogoutRevokesOnlyCurrentCookieEvenWhenReplayed()
    {
        var user = await CreateUser(Phone());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.RevokedSessions.Add(new RevokedSession { IdHash = new string('A', 64), UserId = user.Id, ExpiresUtc = DateTimeOffset.UtcNow.AddDays(-1) });
            await db.SaveChangesAsync();
        }
        using var first = Client(); using var second = Client();
        var cookie = await Login(first, user.PhoneNormalized); await Login(second, user.PhoneNormalized); await Token(first);
        using var logout = await first.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        using var replica = new WebApplicationFactory<Program>();
        using var replay = replica.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        replay.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        using var revoked = await replay.GetAsync("/api/auth/session");
        using var retained = await second.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retained.StatusCode);
        await using var verifyScope = factory.Services.CreateAsyncScope();
        var dbAfter = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var row = Assert.Single(await dbAfter.RevokedSessions.Where(row => row.UserId == user.Id).ToListAsync());
        Assert.Matches("^[A-F0-9]{64}$", row.IdHash);
        Assert.NotEqual(new string('A', 64), row.IdHash);
        Assert.True(row.ExpiresUtc > DateTimeOffset.UtcNow.AddDays(7));
        Assert.True(row.ExpiresUtc < DateTimeOffset.UtcNow.AddDays(15));
    }

    [PostgresFact]
    public async Task ResetPasswordAndBlockedAccountRevokeExistingSessions()
    {
        var user = await CreateUser(Phone());
        using var client = Client(); await Login(client, user.PhoneNormalized);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var current = (await users.FindByIdAsync(user.Id))!;
            var token = await users.GeneratePasswordResetTokenAsync(current);
            Assert.True((await users.ResetPasswordAsync(current, token, NewPassword)).Succeeded);
        }
        using var rejected = await client.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var current = (await users.FindByIdAsync(user.Id))!;
            current.IsBlocked = true;
            Assert.True((await users.UpdateAsync(current)).Succeeded);
        }
        await Token(client);
        using var blocked = await client.PostAsJsonAsync("/api/auth/login", new { phone = user.PhoneNormalized, password = NewPassword });
        Assert.Equal(HttpStatusCode.Unauthorized, blocked.StatusCode);
    }
    [PostgresFact]
    public async Task RoleChangesAndBlockUnblockRevokePreviouslyIssuedCookies()
    {
        var roleUser = await CreateUser(Phone());
        var blockedUser = await CreateUser(Phone());
        using var roleClient = Client(); using var blockedClient = Client();
        await Login(roleClient, roleUser.PhoneNormalized); await Login(blockedClient, blockedUser.PhoneNormalized);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = (await users.FindByIdAsync(roleUser.Id))!;
            Assert.True((await users.AddToRoleAsync(account, ApplicationRoles.Admin)).Succeeded);
            Assert.True((await users.RemoveFromRoleAsync(account, ApplicationRoles.Admin)).Succeeded);
            var blocked = (await users.FindByIdAsync(blockedUser.Id))!;
            blocked.IsBlocked = true;
            Assert.True((await users.UpdateAsync(blocked)).Succeeded);
            blocked.IsBlocked = false;
            Assert.True((await users.UpdateAsync(blocked)).Succeeded);
        }
        using var roleResponse = await roleClient.GetAsync("/api/auth/session");
        using var blockedResponse = await blockedClient.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, roleResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, blockedResponse.StatusCode);
    }

    [PostgresFact]
    public async Task ConcurrentLogoutsDoNotRestoreTheSameSession()
    {
        var user = await CreateUser(Phone());
        using var client = Client();
        var cookie = await Login(client, user.PhoneNormalized);
        await Token(client);
        var results = await Task.WhenAll(client.PostAsync("/api/auth/logout", null), client.PostAsync("/api/auth/logout", null));
        using var first = results[0]; using var second = results[1];
        Assert.Contains(results, response => response.StatusCode == HttpStatusCode.NoContent);
        Assert.All(results, response => Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NoContent, HttpStatusCode.Unauthorized }));
        using var replay = Client(false);
        replay.DefaultRequestHeaders.Add("Cookie", cookie.Split(';')[0]);
        using var denied = await replay.GetAsync("/api/auth/session");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

}
