using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AutoBodyService.Application.Appointments;
using AutoBodyService.Application.Audit;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AutoBodyService.Infrastructure.Appointments;

public sealed class RepairPlanning(ApplicationDbContext db, IAdminAuditWriter audit, TimeProvider clock) : IRepairPlanning
{
    private sealed record Row(Guid Id, AppointmentStatus Status, uint Version, DateTimeOffset CreatedAt, string Name, string Phone,
        string Make, string Model, DateOnly Start, DateOnly Finish, RepairPeriod Effective, bool WorkplaceHeld);
    private sealed record State(DateOnly Today, int? Capacity, int BufferDays, IReadOnlyList<Row> Rows, IReadOnlyList<RepairPause> Pauses);

    private async Task<State> LoadAsync(CancellationToken ct)
    {
        var today = RepairCapacityStore.LocalDate(clock.GetUtcNow());
        var settings = await db.RepairCapacity.AsNoTracking().SingleAsync(ct);
        var capacity = settings.Workplaces;
        var pauses = await db.RepairPauses.AsNoTracking().Where(p => p.EndedAtUtc == null).ToListAsync(ct);
        var pauseByOrder = pauses.ToDictionary(p => p.AppointmentId);
        var records = await (from a in db.Appointments.AsNoTracking()
                             join u in db.Users.AsNoTracking() on a.UserId equals u.Id into users
                             from u in users.DefaultIfEmpty()
                             where (a.Status == AppointmentStatus.Scheduled || a.Status == AppointmentStatus.InProgress || a.Status == AppointmentStatus.Paused) && a.RepairPlan != null
                             select new { a.Id, a.Status, Version = EF.Property<uint>(a, "Version"), a.CreatedAtUtc,
                                 Name = u != null ? u.Name : a.CustomerName!, Phone = u != null ? u.PhoneNormalized : a.CustomerPhone!,
                                 a.Make, a.Model, a.RepairPlan!.PlannedStartUtc, a.RepairPlan.EstimatedFinishUtc, a.RepairPlan.ForecastFinishUtc }).ToListAsync(ct);
        var rows = records.Select(r =>
        {
            var start = RepairCapacityStore.LocalDate(r.PlannedStartUtc);
            var forecast = RepairCapacityStore.LocalDate(r.ForecastFinishUtc ?? r.EstimatedFinishUtc);
            var finish = r.Status == AppointmentStatus.Scheduled ? RepairCapacityStore.LocalDate(r.EstimatedFinishUtc) : forecast;
            pauseByOrder.TryGetValue(r.Id, out var pause);
            var effective = RepairLoadPlanner.EffectivePeriod(r.Status, new(start, finish), today, pause?.ExpectedReturn, pause?.WorkplaceReleased ?? false);
            return new Row(r.Id, r.Status, r.Version, r.CreatedAtUtc, r.Name, r.Phone, r.Make, r.Model, start, finish, effective, pause is { WorkplaceReleased: false });
        }).ToArray();
        return new(today, capacity, settings.PauseBufferDays, rows, pauses);
    }

    private static RepairLoad ToLoad(Row row) => new(row.Id, row.Status, row.Effective, row.CreatedAt, row.WorkplaceHeld);
    private static RepairPlanningOrder Map(Row row, DateOnly? alternative = null, DateOnly? conflictDate = null) =>
        new(row.Id, row.Name, row.Phone, row.Make, row.Model, row.Start, row.Finish, alternative, row.Version, row.Status, conflictDate);

    private static RepairPeriod[] Reservations(State state, IEnumerable<Row> rows)
    {
        var selected = rows.ToArray();
        var overdueHeld = selected.Where(r => r.Effective.Finish < state.Today &&
            (r.Status == AppointmentStatus.InProgress || r.Status == AppointmentStatus.Paused &&
                state.Pauses.Any(p => p.AppointmentId == r.Id && !p.WorkplaceReleased)))
            .Select(_ => new RepairPeriod(state.Today, state.Today));
        return selected.Select(r => r.Effective).Concat(overdueHeld).ToArray();
    }

    private static IReadOnlyList<RepairPlanningOrder> Conflicts(State state)
    {
        if (state.Capacity is not int capacity) return [];
        var loads = state.Rows.Select(ToLoad).ToArray();
        var conflictDates = RepairLoadPlanner.ConflictDates(loads, capacity);
        var conflictIds = conflictDates.Keys.ToHashSet();
        return state.Rows.Where(r => conflictIds.Contains(r.Id)).Select(r =>
        {
            var duration = new RepairPeriod(r.Start, r.Finish).Days;
            var earliest = r.Start > state.Today ? r.Start : state.Today;
            var others = Reservations(state, state.Rows.Where(x => x.Id != r.Id && (x.Status != AppointmentStatus.Scheduled || !conflictIds.Contains(x.Id))));
            var alternative = RepairAvailability.Nearest(earliest, RepairPeriod.LatestStart(state.Today), duration, others, capacity, RepairPeriod.LastSupportedDate);
            return Map(r, alternative, conflictDates[r.Id]);
        }).ToArray();
    }

    public async Task<RepairReschedulePreview?> PreviewRescheduleAsync(Guid id, DateOnly? start, CancellationToken cancellationToken)
    {
        var state = await LoadAsync(cancellationToken);
        if (state.Capacity is not int capacity) return null;
        var row = state.Rows.SingleOrDefault(r => r.Id == id && r.Status == AppointmentStatus.Scheduled);
        if (row is null) return null;
        var conflictIds = RepairLoadPlanner.Conflicts(state.Rows.Select(ToLoad).ToArray(), capacity);
        if (!conflictIds.Contains(id)) return null;
        var duration = new RepairPeriod(row.Start, row.Finish).Days;
        if (duration <= 0) return null;
        var reservations = Reservations(state, state.Rows.Where(r => r.Id != id && (r.Status != AppointmentStatus.Scheduled || !conflictIds.Contains(r.Id))));
        var latest = RepairPeriod.LatestStart(state.Today);
        var earliest = row.Start > state.Today ? row.Start : state.Today;
        var nearest = RepairAvailability.Nearest(earliest, latest, duration, reservations, capacity, RepairPeriod.LastSupportedDate);
        DateOnly? finish = null;
        if (start is { } proposed && proposed.Year is >= 2 and <= 9998 && proposed >= state.Today && proposed <= latest &&
            RepairPeriod.TryCreate(proposed, duration, out var proposedPeriod) && proposedPeriod.Finish.Year <= 9998)
            finish = proposedPeriod.Finish;
        var fits = start is { } selected && finish is { } end && RepairAvailability.Fits(new(selected, end), reservations, capacity);
        return new(id, row.Version, row.Start, row.Finish, duration, nearest, start, finish, fits);
    }

    public async Task<bool> SetPauseBufferAsync(int days, string actorId, CancellationToken cancellationToken)
    {
        if (days is < 1 or > 15) return false;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RepairCapacityStore.LockAsync(db, cancellationToken);
        var settings = await db.RepairCapacity.SingleAsync(cancellationToken);
        if (settings.PauseBufferDays != days)
        {
            audit.RecordPauseBufferChange(actorId, settings.PauseBufferDays, days);
            settings.PauseBufferDays = days;
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private sealed record Offers(IReadOnlyList<RepairPlanningOrder> Early, IReadOnlyList<RepairPauseOffer> Pauses);

    private static Offers CalculateOffers(State state, IReadOnlySet<(Guid Pause, Guid Appointment)> declines, IReadOnlyList<RepairOfferDismissal> dismissals)
    {
        var pauses = state.Pauses.Where(p => p.WorkplaceReleased &&
            state.Rows.Any(r => r.Id == p.AppointmentId && r.Status == AppointmentStatus.Paused))
            .OrderBy(p => p.ExpectedReturn).ThenBy(p => p.StartedAtUtc).ThenBy(p => p.Id).ToArray();
        if (state.Capacity is not int capacity) return new([], pauses.Select(p => new RepairPauseOffer(p.Id, p.ExpectedReturn, null, state.BufferDays)).ToArray());
        var scheduled = state.Rows.Where(r => r.Status == AppointmentStatus.Scheduled && r.Start > state.Today)
            .OrderBy(r => r.Start).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).ToArray();
        // An overdue vehicle still occupies its actual place today, without extending its forecast.
        var actualToday = state.Rows.Where(r => (r.Status == AppointmentStatus.InProgress ||
            r.Status == AppointmentStatus.Paused && state.Pauses.Any(p => p.AppointmentId == r.Id && !p.WorkplaceReleased)) && r.Effective.Finish < state.Today)
            .Select(_ => new RepairPeriod(state.Today, state.Today)).ToArray();
        var pauseWindows = pauses.Where(p => p.ExpectedReturn > state.Today)
            .Select(p => new RepairPeriod(state.Today, p.ExpectedReturn.AddDays(-1))).ToArray();
        RepairPeriod[] Reservations(Row row, bool ordinary) => state.Rows.Where(r => r.Id != row.Id).Select(r => r.Effective)
            .Concat(actualToday).Concat(ordinary ? pauseWindows : []).ToArray();
        DateOnly? Find(Row row, bool ordinary, DateOnly latest)
        {
            var duration = new RepairPeriod(row.Start, row.Finish).Days;
            if (duration <= 0 || latest < state.Today) return null;
            return RepairAvailability.Nearest(state.Today, latest, duration, Reservations(row, ordinary), capacity, RepairPeriod.LastSupportedDate);
        }
        bool Dismissed(RepairPlanningOrder candidate, RepairPause? pause) => dismissals.Any(d =>
            d.AppointmentId == candidate.Id && d.PauseId == pause?.Id && d.AgreedStart == candidate.Start &&
            d.AgreedFinish == candidate.Finish && d.ProposedStart == candidate.AlternativeStart &&
            d.ProposedFinish == candidate.AlternativeFinish && d.PauseReturn == pause?.ExpectedReturn &&
            d.PauseBufferDays == (pause is null ? null : state.BufferDays));
        var early = new List<RepairPlanningOrder>();
        foreach (var row in scheduled)
        {
            var latest = row.Start.AddDays(-1) < RepairPeriod.LatestStart(state.Today) ? row.Start.AddDays(-1) : RepairPeriod.LatestStart(state.Today);
            var start = Find(row, true, latest);
            if (start is null) continue;
            var candidate = Map(row, start);
            if (!Dismissed(candidate, null)) early.Add(candidate);
        }
        var used = early.Select(e => e.Id).ToHashSet();
        var offers = new List<RepairPauseOffer>();
        foreach (var pause in pauses)
        {
            RepairPlanningOrder? selected = null;
            foreach (var row in scheduled)
            {
                if (used.Contains(row.Id) || declines.Contains((pause.Id, row.Id))) continue;
                var duration = new RepairPeriod(row.Start, row.Finish).Days;
                var latestNumber = Math.Min(RepairPeriod.LatestStart(state.Today).DayNumber, Math.Min(row.Start.DayNumber - 1, pause.ExpectedReturn.DayNumber - state.BufferDays - duration + 1));
                if (duration <= 0 || latestNumber < state.Today.DayNumber) continue;
                var start = Find(row, false, DateOnly.FromDayNumber(latestNumber));
                if (start is null) continue;
                var period = new RepairPeriod(start.Value, start.Value.AddDays(duration - 1));
                // A temporary offer must actually need a released pause place at this date.
                if (RepairAvailability.Fits(period, Reservations(row, true), capacity)) continue;
                var candidate = Map(row, start);
                if (Dismissed(candidate, pause)) continue;
                selected = candidate; used.Add(row.Id); break;
            }
            offers.Add(new(pause.Id, pause.ExpectedReturn, selected, state.BufferDays));
        }
        return new(early, offers);
    }

    private async Task<(State State, Offers Offers)> LoadOffersAsync(CancellationToken cancellationToken)
    {
        var state = await LoadAsync(cancellationToken);
        var pauseIds = state.Pauses.Select(p => p.Id).ToArray();
        var declines = (await db.RepairOfferDeclines.AsNoTracking().Where(d => pauseIds.Contains(d.PauseId)).Select(d => new { d.PauseId, d.AppointmentId }).ToListAsync(cancellationToken))
            .Select(d => (d.PauseId, d.AppointmentId)).ToHashSet();
        var candidateIds = state.Rows.Where(r => r.Status == AppointmentStatus.Scheduled).Select(r => r.Id).ToArray();
        var dismissals = await db.RepairOfferDismissals.AsNoTracking().Where(d => candidateIds.Contains(d.AppointmentId)).ToListAsync(cancellationToken);
        return (state, CalculateOffers(state, declines, dismissals));
    }

    public async Task<RepairPlanningOverview> OverviewAsync(CancellationToken cancellationToken)
    {
        var (state, offers) = await LoadOffersAsync(cancellationToken);
        var overdue = state.Rows.Where(r => r.Status == AppointmentStatus.InProgress && r.Finish < state.Today)
            .OrderBy(r => r.Finish).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id).Select(r => Map(r)).ToArray();
        return new(Conflicts(state), offers.Early, offers.Pauses, overdue, state.BufferDays);
    }

    public async Task<RepairPauseOffer?> PauseOfferAsync(Guid pauseId, CancellationToken cancellationToken)
    {
        var (_, offers) = await LoadOffersAsync(cancellationToken);
        return offers.Pauses.SingleOrDefault(p => p.PauseId == pauseId);
    }

    public async Task<AdminAppointmentResult> DeclinePauseOfferAsync(Guid pauseId, Guid candidateId, string actorId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RepairCapacityStore.LockAsync(db, cancellationToken);
        var offer = await PauseOfferAsync(pauseId, cancellationToken);
        if (offer?.Candidate?.Id != candidateId) return AdminAppointmentResult.Conflict;
        db.RepairOfferDeclines.Add(new RepairOfferDecline(pauseId, candidateId, actorId, clock.GetUtcNow()));
        audit.RecordRepairOfferDeclined(actorId, pauseId, candidateId);
        await db.SaveChangesAsync(cancellationToken); await transaction.CommitAsync(cancellationToken);
        return AdminAppointmentResult.Success;
    }

    public async Task<AdminAppointmentResult> DismissOfferAsync(Guid candidateId, uint version, Guid? pauseId, DateOnly start,
        DateOnly? pauseReturn, int? pauseBufferDays, string actorId, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RepairCapacityStore.LockAsync(db, cancellationToken);
        var (state, offers) = await LoadOffersAsync(cancellationToken);
        var pause = pauseId is null ? null : offers.Pauses.SingleOrDefault(p => p.PauseId == pauseId);
        var candidate = pauseId is null ? offers.Early.SingleOrDefault(o => o.Id == candidateId) : pause?.Candidate;
        if (candidate?.Id != candidateId || candidate.Version != version || candidate.AlternativeStart != start ||
            candidate.AlternativeFinish is not { } finish || pauseId is not null &&
            (pause is null || pause.ExpectedReturn != pauseReturn || pause.BufferDays != pauseBufferDays))
        {
            var row = state.Rows.SingleOrDefault(r => r.Id == candidateId && r.Status == AppointmentStatus.Scheduled);
            var samePause = pauseId is null || state.Pauses.Any(p => p.Id == pauseId && p.ExpectedReturn == pauseReturn && state.BufferDays == pauseBufferDays);
            if (row is not null && row.Version == version && samePause &&
                await db.RepairOfferDismissals.AsNoTracking().AnyAsync(d => d.AppointmentId == candidateId && d.PauseId == pauseId &&
                    d.AgreedStart == row.Start && d.AgreedFinish == row.Finish && d.ProposedStart == start &&
                    d.PauseReturn == pauseReturn && d.PauseBufferDays == pauseBufferDays, cancellationToken))
                return AdminAppointmentResult.Success;
            return AdminAppointmentResult.Conflict;
        }
        db.RepairOfferDismissals.Add(new RepairOfferDismissal(candidateId, pauseId, candidate.Start, candidate.Finish,
            start, finish, pauseReturn, pauseBufferDays, actorId, clock.GetUtcNow()));
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return AdminAppointmentResult.Success;
    }

    public async Task<RepairDelayPreview?> PreviewDelayAsync(Guid id, DateOnly finish, CancellationToken cancellationToken)
    {
        var state = await LoadAsync(cancellationToken);
        var row = state.Rows.SingleOrDefault(r => r.Id == id);
        if (row is null || row.Status is not (AppointmentStatus.InProgress or AppointmentStatus.Paused) || finish.Year is < 2 or > 9998 || finish <= row.Finish) return null;
        var effectiveEnd = finish > row.Effective.Finish ? finish : row.Effective.Finish;
        var changed = state with { Rows = state.Rows.Select(r => r.Id == id ? r with { Finish = finish, Effective = new(r.Effective.Start, effectiveEnd) } : r).ToArray() };
        var before = Conflicts(state).Select(c => c.Id).ToHashSet();
        var affected = Conflicts(changed).Where(c => c.Id != id && (!before.Contains(c.Id) ||
            changed.Rows.Any(r => r.Id == c.Id && r.Effective.Start <= effectiveEnd && r.Effective.Finish > row.Effective.Finish))).ToArray();
        return new(id, finish, Token(state, id, finish), affected);
    }

    public async Task<bool> VerifyDelayAsync(Guid id, DateOnly finish, string token, CancellationToken cancellationToken)
    {
        var state = await LoadAsync(cancellationToken);
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Token(state, id, finish)), Encoding.ASCII.GetBytes(token));
    }

    private static string Token(State state, Guid id, DateOnly finish)
    {
        var text = new StringBuilder().Append(state.Today.ToString("O", CultureInfo.InvariantCulture)).Append('|').Append(state.Capacity).Append('|').Append(id).Append('|').Append(finish.ToString("O", CultureInfo.InvariantCulture));
        foreach (var row in state.Rows.OrderBy(r => r.Id)) text.Append('|').Append(row.Id).Append(':').Append(row.Version).Append(':').Append((int)row.Status).Append(':').Append(row.Effective.Start.DayNumber).Append(':').Append(row.Effective.Finish.DayNumber);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
