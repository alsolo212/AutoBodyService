using AutoBodyService.Application.Notifications;
using AutoBodyService.Infrastructure.Identity;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AutoBodyService.Infrastructure.Notifications;

public sealed class NotificationHistory(ApplicationDbContext db, TimeProvider clock) : INotificationHistory
{
    // Evaluate role membership in the same database statement as each read/update,
    // so a role snapshot from the cookie cannot authorize a later mutation.
    private IQueryable<Notification> VisibleTo(string recipientId) => db.Notifications.Where(n =>
        n.RecipientId == recipientId &&
        (n.Audience == NotificationAudience.Personal ||
         (n.Audience == NotificationAudience.Administrator && db.UserRoles.Any(m => m.UserId == recipientId &&
             db.Roles.Any(r => r.Id == m.RoleId && (r.Name == ApplicationRoles.Admin || r.Name == ApplicationRoles.SuperAdmin)))) ||
         (n.Audience == NotificationAudience.SuperAdministrator && db.UserRoles.Any(m => m.UserId == recipientId &&
             db.Roles.Any(r => r.Id == m.RoleId && r.Name == ApplicationRoles.SuperAdmin)))));

    public async Task<IReadOnlyList<NotificationItem>> GetAsync(string recipientId, bool? unread, CancellationToken cancellationToken, int page = 1, int pageSize = 15)
    {
        var query = VisibleTo(recipientId).AsNoTracking();
        if (unread.HasValue) query = query.Where(n => unread.Value ? n.ReadAtUtc == null : n.ReadAtUtc != null);
        var items = await (from n in query
            join a in db.Appointments.AsNoTracking() on n.AppointmentId equals (Guid?)a.Id into appointments
            from a in appointments.DefaultIfEmpty()
            orderby n.CreatedAtUtc descending, n.Id descending
            select new { n.Id, n.Type, n.Audience, n.Title, n.Message, n.TitleRu, n.MessageRu, n.CreatedAtUtc, n.ReadAtUtc, n.AppointmentId,
                OwnerId = a == null ? null : a.UserId, Make = a == null ? null : a.Make, Model = a == null ? null : a.Model })
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);
        return items.Select(n =>
        {
            var allowed = n.AppointmentId is not null && n.Make is not null &&
                (n.Audience != NotificationAudience.Personal || n.OwnerId == recipientId);
            var link = !allowed ? null : n.Audience != NotificationAudience.Personal
                ? $"/admin/appointments/{n.AppointmentId}" : $"/account/appointments/{n.AppointmentId}";
            var label = allowed ? $"{n.Make} {n.Model} · №{n.AppointmentId!.Value.ToString("N")[..8]}" : null;
            return new NotificationItem(n.Id, n.Type, n.Title, n.Message, n.CreatedAtUtc, n.ReadAtUtc, link, label, n.TitleRu, n.MessageRu);
        }).ToArray();
    }

    public Task<int> CountAsync(string recipientId, bool? unread, CancellationToken cancellationToken)
    {
        var query = VisibleTo(recipientId);
        if (unread.HasValue) query = query.Where(n => unread.Value ? n.ReadAtUtc == null : n.ReadAtUtc != null);
        return query.CountAsync(cancellationToken);
    }

    public async Task<bool> MarkReadAsync(string recipientId, Guid id, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var visible = VisibleTo(recipientId).Where(n => n.Id == id);
        var count = await visible.Where(n => n.ReadAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAtUtc, now), cancellationToken);
        return count != 0 || await visible.AnyAsync(cancellationToken);
    }

    public async Task MarkAllReadAsync(string recipientId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await VisibleTo(recipientId).Where(n => n.ReadAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAtUtc, now), cancellationToken);
    }
}
