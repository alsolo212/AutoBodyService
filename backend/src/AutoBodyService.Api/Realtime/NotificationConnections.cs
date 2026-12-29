using System.Collections.Concurrent;
using System.Security.Claims;
using System.Threading.RateLimiting;

namespace AutoBodyService.Api.Realtime;

internal sealed record NotificationConnection(string UserId, ClaimsPrincipal Principal, DateTimeOffset ExpiresUtc, Action Abort);

public sealed class NotificationConnections : IDisposable
{
    private readonly PartitionedRateLimiter<string> userLimits = PartitionedRateLimiter.Create<string, string>(userId =>
        RateLimitPartition.GetConcurrencyLimiter(userId, _ => new ConcurrencyLimiterOptions { PermitLimit = 12, QueueLimit = 0 }));
    private readonly ConcurrentDictionary<string, NotificationConnection> connections = new();

    internal RateLimitLease Reserve(string userId) => userLimits.AttemptAcquire(userId);
    internal void Add(string connectionId, NotificationConnection connection) => connections[connectionId] = connection;
    internal void Remove(string connectionId) => connections.TryRemove(connectionId, out _);

    internal KeyValuePair<string, NotificationConnection>[] ForRecipients(IReadOnlyCollection<string> recipients)
    {
        var ids = recipients.ToHashSet(StringComparer.Ordinal);
        return connections.Where(pair => ids.Contains(pair.Value.UserId)).ToArray();
    }

    public void Dispose() => userLimits.Dispose();
}
