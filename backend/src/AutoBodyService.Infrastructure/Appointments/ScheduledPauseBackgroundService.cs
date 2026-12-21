using AutoBodyService.Application.Appointments;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AutoBodyService.Infrastructure.Appointments;

/// <summary>Activates due pauses after restart and safely retries concurrent updates.</summary>
public sealed class ScheduledPauseBackgroundService(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ScheduledPauseBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogWarning("Scheduled pause processing failed; it will be retried."); }
            try { await Task.Delay(TimeSpan.FromSeconds(10), clock, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public async Task ProcessDueAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var today = RepairCapacityStore.LocalDate(clock.GetUtcNow());
        var due = await (from p in db.RepairPauses.AsNoTracking()
            join a in db.Appointments.AsNoTracking() on p.AppointmentId equals a.Id
            where p.IsScheduled && p.EndedAtUtc == null && p.StartedOn <= today && a.Status == AppointmentStatus.InProgress
            orderby p.StartedOn, p.Id
            select new { a.Id, Version = EF.Property<uint>(a, "Version"), p.ActorId }).Take(100).ToListAsync(cancellationToken);
        foreach (var item in due)
        {
            await using var commandScope = scopes.CreateAsyncScope();
            await commandScope.ServiceProvider.GetRequiredService<IAdminAppointmentCommands>()
                .ActivateScheduledPauseAsync(item.Id, item.Version, item.ActorId, cancellationToken);
        }
    }
}
