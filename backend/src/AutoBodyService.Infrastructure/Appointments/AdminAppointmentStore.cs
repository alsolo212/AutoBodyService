using AutoBodyService.Application.Appointments;
using AutoBodyService.Domain.Appointments;
using AutoBodyService.Application.Audit;
using AutoBodyService.Infrastructure.Persistence;
using AutoBodyService.Infrastructure.Notifications;
using AutoBodyService.Application.Notifications;
using Microsoft.EntityFrameworkCore;
using AutoBodyService.Application.InspectionSchedule;
using Npgsql;

namespace AutoBodyService.Infrastructure.Appointments;

public sealed class AdminAppointmentStore(ApplicationDbContext db, IAdminAuditWriter audit, TimeProvider clock, INotificationRealtimePublisher? publisher = null, IRepairPlanning? planning = null, IInspectionSlotsService? slots = null) : IAdminAppointmentStore
{
    public async Task<AdminAppointmentResult> ExecuteAsync(Guid id, uint version, string actorId,
        Func<Domain.Appointments.Appointment, DateTimeOffset, AdminAppointmentMutation> mutate, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        // Serialize capacity changes with all administrative status and plan writes.
        await RepairCapacityStore.LockAsync(db, cancellationToken);
        // The inspection schedule lock is also used by booking and calendar edits.
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM \"InspectionSchedules\" WHERE \"Id\" = 1 FOR UPDATE", cancellationToken);
        // Customer cancellation uses the same row lock; xmin also rejects other stale writers.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM \"Appointments\" WHERE \"Id\" = {id} FOR UPDATE", cancellationToken);
        var appointment = await db.Appointments.Include(a => a.RepairPlan).SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (appointment is null) return AdminAppointmentResult.NotFound;
        if (db.Entry(appointment).Property<uint>("Version").CurrentValue != version) return AdminAppointmentResult.Conflict;
        var oldStatus = appointment.Status;
        var oldInspectionDate = appointment.InspectionPerformedOn;
        var oldInspectionActor = appointment.InspectionRecordedById;
        var oldInspectionRecordedAt = appointment.InspectionRecordedAtUtc;
        var oldRegistrationNumber = appointment.RegistrationNumber;
        var oldStart = appointment.RepairPlan?.PlannedStartUtc;
        var oldFinish = appointment.RepairPlan?.EstimatedFinishUtc;
        var oldCalendarDatesOnly = appointment.RepairPlan?.CalendarDatesOnly;
        var oldForecast = appointment.RepairPlan is { } initialPlan ? initialPlan.ForecastFinishUtc ?? initialPlan.EstimatedFinishUtc : (DateTimeOffset?)null;
        var activePause = oldStatus is AppointmentStatus.Paused or AppointmentStatus.InProgress
            ? await db.RepairPauses.SingleOrDefaultAsync(p => p.AppointmentId == id && p.EndedAtUtc == null, cancellationToken) : null;
        if (oldStatus == AppointmentStatus.Paused && activePause is null) return AdminAppointmentResult.Conflict;
        var previouslyHeld = oldStatus == AppointmentStatus.InProgress || oldStatus == AppointmentStatus.Paused && activePause is { WorkplaceReleased: false };
        var mutation = mutate(appointment, clock.GetUtcNow());
        if (mutation.Result != AdminAppointmentResult.Success) return mutation.Result;
        if (mutation.Pause is not null && activePause is not null) return AdminAppointmentResult.Conflict;
        if (mutation.ActivateScheduledPause)
        {
            if (activePause is not { IsScheduled: true } || activePause.StartedOn > RepairCapacityStore.LocalDate(clock.GetUtcNow())) return AdminAppointmentResult.Conflict;
            activePause.Activate();
        }
        if (mutation.CancelScheduledPause)
        {
            if (activePause is not { IsScheduled: true } || activePause.StartedOn <= RepairCapacityStore.LocalDate(clock.GetUtcNow()) || appointment.RepairPlan is null) return AdminAppointmentResult.Conflict;
            if (appointment.RepairPlan.ForecastFinishUtc is { } currentForecast)
            {
                var current = RepairCapacityStore.LocalDate(currentForecast);
                var delta = RepairCapacityStore.LocalDate(activePause.ForecastAfterSchedulingUtc!.Value).DayNumber - RepairCapacityStore.LocalDate(activePause.ForecastBeforeSchedulingUtc!.Value).DayNumber;
                var restored = (long)current.DayNumber - delta;
                if (restored < new DateOnly(2, 1, 1).DayNumber || restored > new DateOnly(9998, 12, 31).DayNumber) return AdminAppointmentResult.Invalid;
                appointment.RepairPlan.SetForecast(RepairCapacityStore.MidnightUtc(DateOnly.FromDayNumber((int)restored)));
            }
            activePause.End(actorId, clock.GetUtcNow());
        }
        if (mutation.ReleasePauseWorkplace)
        {
            if (activePause is null || activePause.IsScheduled || activePause.WorkplaceReleased) return AdminAppointmentResult.Conflict;
            activePause.ReleaseWorkplace();
            audit.RecordPauseWorkplaceReleased(actorId, id, activePause.Id);
            db.Entry(appointment).Property(a => a.Status).IsModified = true;
        }
        if (mutation.StatusEvent is { } factEvent)
            appointment.ApplyRepairStatusFacts(factEvent, RepairCapacityStore.LocalDate(factEvent.ChangedAtUtc));
        if (mutation.RepairRescheduleStart is { } repairStart)
        {
            var preview = planning is null ? null : await planning.PreviewRescheduleAsync(id, repairStart, cancellationToken);
            if (preview is null || preview.Version != version || !preview.Fits || preview.SelectedFinish is not { } repairFinish)
                return AdminAppointmentResult.Conflict;
            var plan = appointment.RepairPlan!;
            appointment.ReviseCalendarRepairPlan(plan.AgreedPrice, RepairCapacityStore.MidnightUtc(repairStart), RepairCapacityStore.MidnightUtc(repairFinish), clock.GetUtcNow());
            mutation = mutation with { DatesChanged = true };
        }
        if (mutation.Reschedule is { } move)
        {
            var today = RepairCapacityStore.LocalDate(move.ChangedAtUtc);
            var date = RepairCapacityStore.LocalDate(move.NewStartUtc);
            var limit = new DateOnly(today.Year, today.Month, 1).AddMonths(2);
            if (slots is null || date < today || date >= limit || move.NewStartUtc <= move.ChangedAtUtc ||
                !(await slots.GetAvailableAsync(date, cancellationToken)).Any(s => s.StartUtc == move.NewStartUtc))
                return AdminAppointmentResult.Conflict;
        }
        RepairPause? restoredPause = null;
        if (mutation.StatusEvent is { IsCorrection: true } correction)
        {
            var visited = await db.AppointmentStatusEvents.AsNoTracking().AnyAsync(e => e.AppointmentId == id &&
                (e.FromStatus == appointment.Status || e.ToStatus == appointment.Status), cancellationToken);
            if (!visited) return AdminAppointmentResult.Conflict;
            if (oldStatus == AppointmentStatus.Cancelled)
            {
                var prior = await db.AppointmentStatusEvents.AsNoTracking().Where(e => e.AppointmentId == id && e.ToStatus == AppointmentStatus.Cancelled)
                    .OrderByDescending(e => e.ChangedAtUtc).ThenByDescending(e => e.Id).Select(e => e.FromStatus).FirstOrDefaultAsync(cancellationToken);
                if (prior != appointment.Status) return AdminAppointmentResult.Conflict;
                var now = clock.GetUtcNow(); var today = RepairCapacityStore.LocalDate(now);
                if (!appointment.InspectionPerformed)
                {
                    var date = RepairCapacityStore.LocalDate(appointment.InspectionStartUtc);
                    var limit = new DateOnly(today.Year, today.Month, 1).AddMonths(2);
                    if (slots is null || date < today || date >= limit || appointment.InspectionStartUtc <= now ||
                        !(await slots.GetAvailableAsync(date, cancellationToken)).Any(s => s.StartUtc == appointment.InspectionStartUtc))
                        return AdminAppointmentResult.Conflict;
                }
                else if (appointment.Status is AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused)
                {
                    var plan = appointment.RepairPlan!;
                    var start = RepairCapacityStore.LocalDate(plan.PlannedStartUtc);
                    if (RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc) < today ||
                        (appointment.Status == AppointmentStatus.Scheduled && (start < today || start > RepairPeriod.LatestStart(today))))
                        return AdminAppointmentResult.Conflict;
                }
            }
            if (appointment.Status == AppointmentStatus.Paused)
            {
                var previousPause = await db.RepairPauses.AsNoTracking().Where(p => p.AppointmentId == id)
                    .OrderByDescending(p => p.StartedAtUtc).FirstOrDefaultAsync(cancellationToken);
                if (previousPause is null) return AdminAppointmentResult.Conflict;
                restoredPause = new RepairPause(id, previousPause.Reason, previousPause.DurationDays, previousPause.WorkplaceReleased,
                    previousPause.StartedOn, actorId, clock.GetUtcNow());
            }
            if (appointment.Status is AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused)
            {
                var plan = appointment.RepairPlan!; var today = RepairCapacityStore.LocalDate(clock.GetUtcNow());
                var period = RepairLoadPlanner.EffectivePeriod(appointment.Status,
                    new(RepairCapacityStore.LocalDate(plan.PlannedStartUtc), RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc)),
                    today, restoredPause?.ExpectedReturn, restoredPause?.WorkplaceReleased ?? false);
                var capacity = await db.RepairCapacity.SingleAsync(cancellationToken);
                var places = capacity.Workplaces;
                var reservations = await RepairCapacityStore.ReservationsAsync(db, id, today, cancellationToken);
                if (places is null || !RepairAvailability.Fits(period, reservations, places.Value)) return AdminAppointmentResult.Conflict;
                if (appointment.Status == AppointmentStatus.Paused && restoredPause is { WorkplaceReleased: false })
                {
                    var actual = await RepairCapacityStore.ActualCountAsync(db, cancellationToken);
                    if (oldStatus == AppointmentStatus.InProgress) actual--;
                    if (actual >= (long)places.Value + capacity.AdditionalOrders) return AdminAppointmentResult.Conflict;
                }
            }
        }
        if (oldStatus == AppointmentStatus.Cancelled && (mutation.DatesChanged || mutation.PriceChanged))
        {
            var prior = await db.AppointmentStatusEvents.AsNoTracking().Where(e => e.AppointmentId == id && e.ToStatus == AppointmentStatus.Cancelled)
                .OrderByDescending(e => e.ChangedAtUtc).ThenByDescending(e => e.Id).Select(e => e.FromStatus).FirstOrDefaultAsync(cancellationToken);
            if (!appointment.InspectionPerformed || prior is not (AppointmentStatus.Scheduled or AppointmentStatus.InProgress or AppointmentStatus.Paused))
                return AdminAppointmentResult.Conflict;
            var plan = appointment.RepairPlan!; var today = RepairCapacityStore.LocalDate(clock.GetUtcNow());
            if (RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc) < today ||
                (oldStart != plan.PlannedStartUtc && RepairCapacityStore.LocalDate(plan.PlannedStartUtc) < today) ||
                (prior == AppointmentStatus.Scheduled && RepairCapacityStore.LocalDate(plan.PlannedStartUtc) < today))
                return AdminAppointmentResult.Conflict;
        }
        if (mutation.DelayToken is { } delayToken)
        {
            var finish = mutation.ForecastFinish!.Value;
            if (planning is null || !await planning.VerifyDelayAsync(id, finish, delayToken, cancellationToken)) return AdminAppointmentResult.Conflict;
        }
        var currentPlan = appointment.RepairPlan;
        var todayForForecast = RepairCapacityStore.LocalDate(clock.GetUtcNow());
        if (mutation.DatesChanged && activePause is { IsScheduled: true, RemainingWorkDays: { } scheduledDays } && currentPlan is not null)
        {
            var finishDay = (long)activePause.ExpectedReturn.DayNumber + scheduledDays - 1;
            if (finishDay > new DateOnly(9998, 12, 31).DayNumber) return AdminAppointmentResult.Invalid;
            var scheduledForecast = RepairCapacityStore.MidnightUtc(DateOnly.FromDayNumber((int)finishDay));
            activePause.UpdateScheduledForecast(currentPlan.ForecastFinishUtc ?? currentPlan.EstimatedFinishUtc, scheduledForecast);
            currentPlan.SetForecast(scheduledForecast);
        }
        DateOnly? oldReturn = null;
        DateOnly? newReturn = null;
        Guid? forecastPauseId = null;
        // Derive the active remainder from the stored dates: pre-change pauses stored an offset,
        // while new pauses store an inclusive count. This preserves both without rewriting history.
        var activeRemaining = activePause is { IsScheduled: false } && currentPlan is not null
            ? Math.Max(1, RepairCapacityStore.LocalDate(currentPlan.ForecastFinishUtc ?? currentPlan.EstimatedFinishUtc).DayNumber - activePause.ExpectedReturn.DayNumber + 1)
            : 0;
        if (mutation.Pause is { } newPause && currentPlan is not null)
        {
            var finish = RepairCapacityStore.LocalDate(currentPlan.ForecastFinishUtc ?? currentPlan.EstimatedFinishUtc);
            var remaining = mutation.RemainingWorkDays ?? (finish >= newPause.StartedOn ? finish.DayNumber - newPause.StartedOn.DayNumber + 1 : -1);
            if (remaining < 1 || newPause.ExpectedReturn.Year is < 2 or > 9998 ||
                (long)newPause.ExpectedReturn.DayNumber + remaining - 1 > new DateOnly(9998, 12, 31).DayNumber) return AdminAppointmentResult.Invalid;
            newPause.SetRemainingWorkDays(remaining);
            var newForecast = RepairCapacityStore.MidnightUtc(newPause.ExpectedReturn.AddDays(remaining - 1));
            if (newPause.StartedOn > todayForForecast) newPause.Schedule(currentPlan.ForecastFinishUtc ?? currentPlan.EstimatedFinishUtc, newForecast);
            currentPlan.SetForecast(newForecast);
            forecastPauseId = newPause.Id;
            newReturn = newPause.ExpectedReturn;
        }
        if (mutation.PauseReturn is { } returnDate && activePause is not null && currentPlan is not null)
        {
            var remaining = activeRemaining;
            if (returnDate.Year is < 2 or > 9998 || returnDate <= activePause.StartedOn || returnDate < todayForForecast ||
                (long)returnDate.DayNumber + remaining - 1 > new DateOnly(9998, 12, 31).DayNumber) return AdminAppointmentResult.Invalid;
            oldReturn = activePause.ExpectedReturn; newReturn = returnDate; forecastPauseId = activePause.Id;
            db.Entry(appointment).Property(a => a.Status).IsModified = true;
            activePause.SetRemainingWorkDays(remaining);
            activePause.ChangeExpectedReturn(returnDate);
            currentPlan.SetForecast(RepairCapacityStore.MidnightUtc(returnDate.AddDays(remaining - 1)));
        }
        if (mutation.ForecastFinish is { } proposed && currentPlan is not null)
        {
            if (proposed.Year is < 2 or > 9998) return AdminAppointmentResult.Invalid;
            if (mutation.Resume && activePause is not null && (long)todayForForecast.DayNumber + activeRemaining - 1 > proposed.DayNumber) return AdminAppointmentResult.Invalid;
            if (activePause is { IsScheduled: false } && !mutation.Resume)
            {
                var remaining = activeRemaining;
                if ((long)activePause.ExpectedReturn.DayNumber + remaining - 1 > proposed.DayNumber) return AdminAppointmentResult.Invalid;
                activePause.SetRemainingWorkDays(proposed.DayNumber - activePause.ExpectedReturn.DayNumber + 1);
                forecastPauseId = activePause.Id;
            }
            currentPlan.SetForecast(RepairCapacityStore.MidnightUtc(proposed));
        }
        if (mutation.Resume && activePause is not null && currentPlan is not null)
        {
            var remaining = activeRemaining;
            var minimumFinishDay = (long)todayForForecast.DayNumber + remaining - 1;
            if (minimumFinishDay > new DateOnly(9998, 12, 31).DayNumber) return AdminAppointmentResult.Invalid;
            if (mutation.ForecastFinish is null && todayForForecast < activePause.ExpectedReturn)
                currentPlan.SetForecast(RepairCapacityStore.MidnightUtc(todayForForecast.AddDays(remaining - 1)));
            else if (minimumFinishDay > RepairCapacityStore.LocalDate(currentPlan.ForecastFinishUtc ?? currentPlan.EstimatedFinishUtc).DayNumber)
                return AdminAppointmentResult.Conflict;
            forecastPauseId = activePause.Id;
        }
        if (currentPlan is not null && oldForecast is { } previousForecast)
        {
            var revisedForecast = currentPlan.ForecastFinishUtc ?? currentPlan.EstimatedFinishUtc;
            if (previousForecast != revisedForecast || oldReturn != newReturn && oldReturn is not null)
                db.RepairForecastChanges.Add(new RepairForecastChange(id, forecastPauseId, previousForecast, revisedForecast, oldReturn, newReturn, actorId, clock.GetUtcNow()));
        }
        if (mutation.OfferStart is { } offerStart)
        {
            RepairPlanningOrder? offer;
            if (mutation.OfferPauseId is { } offerPause)
            {
                var pauseOffer = planning is null ? null : await planning.PauseOfferAsync(offerPause, cancellationToken);
                if (pauseOffer is null || pauseOffer.BufferDays != mutation.OfferBufferDays || pauseOffer.ExpectedReturn != mutation.OfferPauseReturn) return AdminAppointmentResult.Conflict;
                offer = pauseOffer.Candidate;
            }
            else offer = planning is null ? null : (await planning.OverviewAsync(cancellationToken)).EarlyOpportunities.SingleOrDefault(o => o.Id == id);
            if (offer?.Id != id || offer.Version != version || offer.AlternativeStart != offerStart) return AdminAppointmentResult.Conflict;
            var plan = appointment.RepairPlan!;
            var duration = RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc).DayNumber - RepairCapacityStore.LocalDate(plan.PlannedStartUtc).DayNumber;
            appointment.ReviseCalendarRepairPlan(plan.AgreedPrice, RepairCapacityStore.MidnightUtc(offerStart),
                RepairCapacityStore.MidnightUtc(offerStart.AddDays(duration)), clock.GetUtcNow());
            mutation = mutation with { DatesChanged = true };
        }
        if (mutation.DatesChanged && appointment.RepairPlan is { } revised && oldStart != revised.PlannedStartUtc &&
            RepairCapacityStore.LocalDate(revised.PlannedStartUtc) > RepairPeriod.LatestStart(RepairCapacityStore.LocalDate(clock.GetUtcNow())))
            return AdminAppointmentResult.Invalid;
        if (appointment.Status == AppointmentStatus.InProgress && oldStatus != AppointmentStatus.InProgress)
        {
            var capacity = await db.RepairCapacity.SingleAsync(cancellationToken);
            var places = capacity.Workplaces;
            var actual = await RepairCapacityStore.ActualCountAsync(db, cancellationToken);
            if (oldStatus != AppointmentStatus.Paused || activePause is not { WorkplaceReleased: false })
                if (places is null || actual >= (long)places.Value + capacity.AdditionalOrders) return AdminAppointmentResult.Conflict;
        }
        if (appointment.Status == AppointmentStatus.Paused && mutation.DatesChanged && mutation.DelayToken is null)
            return AdminAppointmentResult.Conflict;
        if (appointment.Status is AppointmentStatus.Scheduled or AppointmentStatus.InProgress &&
            (oldStatus == AppointmentStatus.AwaitingInspection || mutation.DatesChanged) && mutation.DelayToken is null && mutation.RepairRescheduleStart is null)
        {
            var plan = appointment.RepairPlan!;
            var start = RepairCapacityStore.LocalDate(plan.PlannedStartUtc);
            var end = RepairCapacityStore.LocalDate(plan.EstimatedFinishUtc);
            var today = RepairCapacityStore.LocalDate(clock.GetUtcNow());
            if (oldStart != plan.PlannedStartUtc && (start < today || start > RepairPeriod.LatestStart(today))) return AdminAppointmentResult.Invalid;
            var places = (await db.RepairCapacity.SingleAsync(cancellationToken)).Workplaces;
            var reservations = await RepairCapacityStore.ReservationsAsync(db, id, today, cancellationToken);
            if (places is null || !RepairAvailability.Fits(new(start, end), reservations, places.Value)) return AdminAppointmentResult.Conflict;
        }
        if (mutation.StatusEvent is null && mutation.Confirmation is null && !mutation.PriceChanged && !mutation.DatesChanged && !mutation.RegistrationNumberChanged && !mutation.DetailsChanged && !mutation.InspectionRecorded && !mutation.InspectionCleared && mutation.Reschedule is null && mutation.PauseReturn is null && mutation.ForecastFinish is null && mutation.Pause is null && !mutation.CancelScheduledPause && !mutation.ReleasePauseWorkplace)
            return AdminAppointmentResult.Success;
        if (mutation.Pause is { IsScheduled: true } scheduledPause) { db.RepairPauses.Add(scheduledPause); db.Entry(appointment).Property(a => a.Status).IsModified = true; }
        if (mutation.CancelScheduledPause) db.Entry(appointment).Property(a => a.Status).IsModified = true;
        if (mutation.Reschedule is { } reschedule)
        {
            db.InspectionRescheduleEvents.Add(reschedule);
            audit.RecordInspectionRescheduled(actorId, id, reschedule.PreviousStartUtc, reschedule.NewStartUtc);
            await db.ScheduledReminders.Where(r => r.AppointmentId == id && r.ProcessedAtUtc == null)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.ProcessedAtUtc, reschedule.ChangedAtUtc).SetProperty(r => r.Outcome, "SkippedRescheduled"), cancellationToken);
            foreach (var (type, lead) in new[] { ("Client24Hours", TimeSpan.FromHours(24)), ("Client2Hours", TimeSpan.FromHours(2)), ("Admin30Minutes", TimeSpan.FromMinutes(30)) })
            {
                var due = reschedule.NewStartUtc - lead;
                if (due <= reschedule.ChangedAtUtc || (type != "Admin30Minutes" && appointment.UserId is null)) continue;
                db.ScheduledReminders.Add(new ScheduledReminder { Id = Guid.NewGuid(), AppointmentId = id,
                    RecipientId = type == "Admin30Minutes" ? null : appointment.UserId, Type = type, DueAtUtc = due,
                    EventKey = $"reschedule:{reschedule.Id}:reminder:{type}" });
            }
            if (appointment.UserId is { } owner)
            {
                var local = TimeZoneInfo.ConvertTime(reschedule.NewStartUtc, TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv"));
                NotificationEvents.Add(db, owner, id, NotificationAudience.Personal, "InspectionRescheduled", new NotificationText("Огляд перенесено", "Осмотр перенесён"),
                    new NotificationText($"Новий час огляду: {local:dd.MM.yyyy HH:mm} (Київ, UTC{local:zzz}).", $"Новое время осмотра: {local:dd.MM.yyyy HH:mm} (Киев, UTC{local:zzz})."), reschedule.ChangedAtUtc, $"reschedule:{reschedule.Id}:customer:{owner}");
            }
            await NotificationEvents.AddForAdministratorsAsync(db, id, "AdminInspectionRescheduled", new NotificationText("Огляд перенесено", "Осмотр перенесён"),
                new NotificationText("Час огляду змінено. Перегляньте замовлення.", "Время осмотра изменено. Просмотрите заказ."), reschedule.ChangedAtUtc, $"reschedule:{reschedule.Id}", cancellationToken);
        }
        if (mutation.InspectionRecorded)
        {
            var recordedAt = appointment.InspectionRecordedAtUtc!.Value;
            audit.RecordInspection(actorId, id, appointment.InspectionPerformedOn!.Value);
            await db.ScheduledReminders.Where(r => r.AppointmentId == id && r.ProcessedAtUtc == null)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.ProcessedAtUtc, recordedAt).SetProperty(r => r.Outcome, "SkippedInspectionPerformed"), cancellationToken);
            if (oldStatus == AppointmentStatus.AwaitingInspection && appointment.Status == AppointmentStatus.AwaitingInspection)
            {
                var eventId = $"inspection:{id}:{recordedAt.UtcTicks}";
                if (appointment.UserId is { } owner)
                    NotificationEvents.Add(db, owner, id, NotificationAudience.Personal, "InspectionPerformed", new NotificationText("Огляд проведено", "Осмотр проведён"),
                        new NotificationText("Огляд проведено. Ремонт ще не заплановано.", "Осмотр проведён. Ремонт ещё не запланирован."), recordedAt, $"{eventId}:customer:{owner}");
                await NotificationEvents.AddForAdministratorsAsync(db, id, "AdminAwaitingAgreement", new NotificationText("Очікує погодження", "Ожидает согласования"),
                    new NotificationText("Огляд проведено. Узгодьте ремонт із клієнтом.", "Осмотр проведён. Согласуйте ремонт с клиентом."), recordedAt, eventId, cancellationToken);
            }
        }
        if (mutation.InspectionCleared)
        {
            var now = clock.GetUtcNow();
            audit.RecordInspectionCleared(actorId, id, oldInspectionDate, oldInspectionActor, oldInspectionRecordedAt);
            var eventId = $"inspection-clear:{id}:{Guid.NewGuid()}";
            foreach (var (type, lead) in new[] { ("Client24Hours", TimeSpan.FromHours(24)), ("Client2Hours", TimeSpan.FromHours(2)), ("Admin30Minutes", TimeSpan.FromMinutes(30)) })
            {
                var due = appointment.InspectionStartUtc - lead;
                if (due <= now || (type != "Admin30Minutes" && appointment.UserId is null)) continue;
                var sent = await db.ScheduledReminders.AnyAsync(r => r.AppointmentId == id && r.Type == type && r.DueAtUtc == due && r.Outcome == "Sent", cancellationToken);
                if (sent) continue;
                db.ScheduledReminders.Add(new ScheduledReminder { Id = Guid.NewGuid(), AppointmentId = id,
                    RecipientId = type == "Admin30Minutes" ? null : appointment.UserId, Type = type, DueAtUtc = due,
                    EventKey = $"{eventId}:reminder:{type}" });
            }
            if (appointment.UserId is { } owner)
                NotificationEvents.Add(db, owner, id, NotificationAudience.Personal, "InspectionCleared", new NotificationText("Дані огляду уточнено", "Данные осмотра уточнены"),
                    new NotificationText("Позначку про проведення огляду скасовано. Перегляньте запис.", "Отметка о проведении осмотра снята. Просмотрите запись."), now, $"{eventId}:customer:{owner}");
        }
        if (mutation.DetailsChanged) audit.RecordAppointmentDetailsChange(actorId, id);
        if (oldRegistrationNumber != appointment.RegistrationNumber) audit.RecordRegistrationNumberChange(actorId, id);
        if (mutation.StatusEvent is { } statusEvent)
        {
            if (mutation.Pause is { IsScheduled: false } pause) db.RepairPauses.Add(pause);
            if (restoredPause is not null) db.RepairPauses.Add(restoredPause);
            if (statusEvent.FromStatus == AppointmentStatus.Paused && activePause is not null) activePause.End(actorId, statusEvent.ChangedAtUtc);
            if (statusEvent.FromStatus == AppointmentStatus.InProgress && statusEvent.ToStatus != AppointmentStatus.Paused && activePause is { IsScheduled: true }) activePause.End(actorId, statusEvent.ChangedAtUtc);
            if (statusEvent.FromStatus is AppointmentStatus.InProgress or AppointmentStatus.Paused &&
                statusEvent.ToStatus is not (AppointmentStatus.InProgress or AppointmentStatus.Paused))
            {
                var activeAssignments = await db.EmployeeAssignments.Where(a => a.AppointmentId == id && a.ReleasedAtUtc == null).ToListAsync(cancellationToken);
                foreach (var assignment in activeAssignments)
                {
                    assignment.Release(actorId, statusEvent.ChangedAtUtc);
                    audit.RecordAssignmentChange(actorId, assignment.Id, id, assignment.EmployeeId, true, true);
                }
            }
            db.AppointmentStatusEvents.Add(statusEvent);
            if (statusEvent.ToStatus == AppointmentStatus.Cancelled)
                await db.ScheduledReminders.Where(r => r.AppointmentId == id && r.ProcessedAtUtc == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(r => r.ProcessedAtUtc, statusEvent.ChangedAtUtc).SetProperty(r => r.Outcome, "SkippedCancelled"), cancellationToken);
            if (statusEvent.IsCorrection && statusEvent.FromStatus == AppointmentStatus.Cancelled && statusEvent.ToStatus == AppointmentStatus.AwaitingInspection && !appointment.InspectionPerformed)
            {
                foreach (var (type, lead) in new[] { ("Client24Hours", TimeSpan.FromHours(24)), ("Client2Hours", TimeSpan.FromHours(2)), ("Admin30Minutes", TimeSpan.FromMinutes(30)) })
                {
                    var due = appointment.InspectionStartUtc - lead;
                    if (due <= statusEvent.ChangedAtUtc || (type != "Admin30Minutes" && appointment.UserId is null)) continue;
                    db.ScheduledReminders.Add(new ScheduledReminder { Id = Guid.NewGuid(), AppointmentId = id,
                        RecipientId = type == "Admin30Minutes" ? null : appointment.UserId, Type = type, DueAtUtc = due,
                        EventKey = $"status:{statusEvent.Id}:reminder:{type}" });
                }
            }
            var (title, message) = statusEvent.IsCorrection ? (new NotificationText("Статус замовлення виправлено", "Статус заказа исправлен"), new NotificationText("Перегляньте актуальний стан замовлення.", "Проверьте текущее состояние заказа.")) : statusEvent.ToStatus switch
            {
                AppointmentStatus.Scheduled => (new NotificationText("Ремонт заплановано", "Ремонт запланирован"), new NotificationText("Умови ремонту погоджено. Перегляньте план замовлення.", "Условия ремонта согласованы. Просмотрите план заказа.")),
                AppointmentStatus.InProgress when statusEvent.FromStatus == AppointmentStatus.Paused => (new NotificationText("Роботу відновлено", "Работы возобновлены"), new NotificationText("Роботу над вашим автомобілем продовжено. Перегляньте актуальний прогноз готовності.", "Работы над вашим автомобилем возобновлены. Проверьте актуальный прогноз готовности.")),
                AppointmentStatus.InProgress => (new NotificationText("Ремонт розпочато", "Ремонт начат"), new NotificationText("Ваш автомобіль передано в роботу.", "Ваш автомобиль передан в работу.")),
                AppointmentStatus.Paused => (new NotificationText("Ремонт призупинено", "Ремонт приостановлен"), new NotificationText("Ремонт тимчасово призупинено. Зв’яжіться з майстернею для уточнень.", "Ремонт временно приостановлен. Свяжитесь с мастерской, чтобы уточнить детали.")),
                AppointmentStatus.AwaitingPayment when mutation.Terminated => (new NotificationText("Ремонт припинено", "Ремонт прекращён"), new NotificationText("Ремонт припинено за домовленістю. Оплатіть виконані роботи та отримайте автомобіль.", "Ремонт прекращён по договорённости. Оплатите выполненные работы и заберите автомобиль.")),
                AppointmentStatus.AwaitingPayment => (new NotificationText("Автомобіль готовий", "Автомобиль готов"), new NotificationText("Ремонт завершено. Зв’яжіться з нами щодо оплати та отримання автомобіля.", "Ремонт завершён. Свяжитесь с нами по поводу оплаты и получения автомобиля.")),
                AppointmentStatus.Completed => (new NotificationText("Замовлення завершено", "Заказ завершён"), new NotificationText("Оплату та видачу автомобіля підтверджено.", "Оплата и выдача автомобиля подтверждены.")),
                AppointmentStatus.Cancelled => (new NotificationText("Запис скасовано", "Запись отменена"), new NotificationText("Ваш запис скасовано оператором.", "Ваша запись отменена оператором.")),
                _ => throw new InvalidOperationException("Unexpected transition.")
            };
            var eventId = $"status:{statusEvent.Id}";
            if (appointment.UserId is { } owner) NotificationEvents.Add(db, owner, id, NotificationAudience.Personal, $"Appointment{statusEvent.ToStatus}", title, message,
                statusEvent.ChangedAtUtc, $"{eventId}:customer:{appointment.UserId}");
            if (statusEvent.ToStatus == AppointmentStatus.AwaitingPayment)
                await NotificationEvents.AddForAdministratorsAsync(db, id, "AdminReadyForPayment", new NotificationText("Автомобіль готовий до видачі", "Автомобиль готов к выдаче"),
                    new NotificationText("Ремонт завершено. Потрібно зв’язатися з клієнтом щодо оплати та видачі.", "Ремонт завершён. Свяжитесь с клиентом по поводу оплаты и выдачи."), statusEvent.ChangedAtUtc, eventId, cancellationToken);
            if (statusEvent.ToStatus == AppointmentStatus.Scheduled)
                await NotificationEvents.AddForAdministratorsAsync(db, id, "AdminContactAgreement", new NotificationText("Завдання зв’язатися з клієнтом", "Задача связаться с клиентом"),
                    new NotificationText("Умови ремонту погоджено. За потреби зв’яжіться з клієнтом.", "Условия ремонта согласованы. При необходимости свяжитесь с клиентом."), statusEvent.ChangedAtUtc, eventId, cancellationToken);
            audit.RecordAppointmentStatusChange(actorId, id, statusEvent.FromStatus!.Value, statusEvent.ToStatus, statusEvent.Id);
        }
        if ((mutation.Pause is { IsScheduled: true } || mutation.CancelScheduledPause) && appointment.UserId is { } scheduledOwner)
        {
            var now = clock.GetUtcNow();
            NotificationEvents.Add(db, scheduledOwner, id, NotificationAudience.Personal, "RepairPauseScheduleChanged", new NotificationText("Прогноз ремонту змінено", "Прогноз ремонта изменён"),
                new NotificationText("Перегляньте актуальний прогноз готовності замовлення.", "Проверьте актуальный прогноз готовности заказа."), now, $"pause-schedule:{id}:{Guid.NewGuid()}:customer:{scheduledOwner}");
        }
        if (oldReturn is { } previousReturn && newReturn is { } changedReturn && previousReturn != changedReturn && appointment.UserId is { } pauseOwner)
        {
            var eventId = $"pause-return:{id}:{Guid.NewGuid()}";
            NotificationEvents.Add(db, pauseOwner, id, NotificationAudience.Personal, "RepairPauseReturnChanged", new NotificationText("Дату відновлення змінено", "Дата возобновления изменена"),
                new NotificationText("Орієнтовну дату відновлення та прогноз готовності змінено. Перегляньте замовлення.", "Ориентировочная дата возобновления и прогноз готовности изменены. Просмотрите заказ."), clock.GetUtcNow(), $"{eventId}:customer:{pauseOwner}");
        }
        if (appointment.UserId is null && (mutation.Pause is not null || mutation.Resume || oldReturn is not null && oldReturn != newReturn))
        {
            var eventId = $"pause-contact:{id}:{Guid.NewGuid()}";
            await NotificationEvents.AddForAdministratorsAsync(db, id, "AdminContactPlanChanged", new NotificationText("Завдання зв’язатися з клієнтом", "Задача связаться с клиентом"),
                new NotificationText("Стан паузи або дата відновлення змінилися. За потреби зв’яжіться з клієнтом.", "Состояние паузы или дата возобновления изменились. При необходимости свяжитесь с клиентом."), clock.GetUtcNow(), eventId, cancellationToken);
        }
        if (mutation.DatesChanged && oldStart is { } previousStart && oldFinish is { } previousFinish && appointment.RepairPlan is { } changedPlan &&
            (previousStart != changedPlan.PlannedStartUtc || previousFinish != changedPlan.EstimatedFinishUtc))
            db.RepairRescheduleEvents.Add(new RepairRescheduleEvent(id, actorId, previousStart, previousFinish, oldCalendarDatesOnly ?? false,
                changedPlan.PlannedStartUtc, changedPlan.EstimatedFinishUtc, changedPlan.CalendarDatesOnly, clock.GetUtcNow()));
        if (mutation.Confirmation is not null) db.PaymentHandoverConfirmations.Add(mutation.Confirmation);
        if (mutation.PriceChange is not null) db.RepairPriceChanges.Add(mutation.PriceChange);
        if (mutation.PriceChanged || mutation.DatesChanged || mutation.DelayToken is not null)
        {
            audit.RecordRepairPlanChange(actorId, id, mutation.PriceChanged, mutation.DatesChanged || mutation.DelayToken is not null);
            var now = clock.GetUtcNow();
            var eventId = $"plan:{id}:{Guid.NewGuid()}";
            var title = mutation.RepairRescheduleStart is null ? new NotificationText("План ремонту змінено", "План ремонта изменён") : new NotificationText("Дату ремонту змінено", "Дата ремонта изменена");
            var message = mutation.RepairRescheduleStart is { } agreedStart
                ? new NotificationText($"Нову дату початку ремонту погоджено: {agreedStart:dd.MM.yyyy}.", $"Новая дата начала ремонта согласована: {agreedStart:dd.MM.yyyy}.")
                : new NotificationText("Вартість або терміни ремонту змінено. Перегляньте актуальний план замовлення.", "Стоимость или сроки ремонта изменены. Проверьте актуальный план заказа.");
            if (!mutation.Terminated && appointment.UserId is { } owner) NotificationEvents.Add(db, owner, id, NotificationAudience.Personal, "RepairPlanChanged", title,
                message, now, $"{eventId}:customer:{appointment.UserId}");
            if (mutation.RepairRescheduleStart is null && oldStatus != AppointmentStatus.AwaitingInspection &&
                (appointment.Status == AppointmentStatus.Scheduled || (appointment.UserId is null && (mutation.DatesChanged || mutation.DelayToken is not null))))
                await NotificationEvents.AddForAdministratorsAsync(db, id, "AdminContactPlanChanged", new NotificationText("Завдання зв’язатися з клієнтом", "Задача связаться с клиентом"),
                    new NotificationText("План ремонту змінено. За потреби зв’яжіться з клієнтом.", "План ремонта изменён. При необходимости свяжитесь с клиентом."), now, eventId, cancellationToken);
        }
        var nextPause = restoredPause ?? mutation.Pause ?? activePause;
        var nowHeld = appointment.Status == AppointmentStatus.InProgress ||
            appointment.Status == AppointmentStatus.Paused && nextPause is { WorkplaceReleased: false };
        if (nowHeld != previouslyHeld) appointment.SetWorkplaceOccupiedAt(nowHeld ? clock.GetUtcNow() : null);
        var recipients = NotificationDispatch.PendingRecipients(db);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            await NotificationDispatch.AfterCommitAsync(publisher, recipients);
            return AdminAppointmentResult.Success;
        }
        catch (DbUpdateConcurrencyException) { return AdminAppointmentResult.Conflict; }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_Appointments_InspectionStartUtc" }) { return AdminAppointmentResult.Conflict; }
    }
}
