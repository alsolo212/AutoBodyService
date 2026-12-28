import type { Language } from '../../../core/i18n/locale';
import { decimalLiteral } from '../../../shared/money/money';
import { addCalendarDays, kyivDate, kyivDateKey, kyivTime } from '../../../shared/time/kyiv-time';
import { forecastFinish, price, type RepairPlan } from '../../appointments/appointments-api';
import type { AdminAppointment, ContactReason } from '../appointment-details/admin-appointment-api';
import type { PlanningOrder } from '../repair-planning-api';

export function defaultContactReason(item: AdminAppointment): ContactReason {
  switch (item.status) {
    case 'AwaitingInspection':
      if (item.inspectionPerformed) return 'AwaitingAgreement';
      return item.needsReschedule || inspectionWasRescheduled(item) ? 'ScheduleConflictOrReschedule' : 'NewAppointment';
    case 'Scheduled': return item.dateConflict ? 'RepairDateConflict' : 'Agreement';
    case 'InProgress': case 'Paused': return 'Agreement';
    case 'AwaitingPayment': return 'ReadyForPayment';
    default: return 'NewAppointment';
  }
}

function inspectionWasRescheduled(item: AdminAppointment): boolean {
  return item.inspectionReschedules?.some(event => Date.parse(event.newStartUtc) === Date.parse(item.inspectionStartUtc)) ?? false;
}

function dateKey(value: string | null | undefined): string | null {
  if (!value || !Number.isFinite(Date.parse(value))) return null;
  return /^\d{4}-\d{2}-\d{2}$/.test(value) ? addCalendarDays(value, 0) : kyivDateKey(value);
}

export function repairDuration(plan: RepairPlan | null): number | null {
  if (!plan) return null;
  const start = dateKey(plan.plannedStartUtc);
  const finish = dateKey(plan.estimatedFinishUtc);
  return start && finish && start <= finish ? (Date.parse(finish) - Date.parse(start)) / 86400000 + 1 : null;
}

function amount(value: string | null | undefined): string | null {
  return value == null ? null : decimalLiteral(value);
}

function changed<T extends { changedAtUtc: string }>(
  events: readonly T[] | undefined, since: number, current: string | null,
  before: (event: T) => string | null, after: (event: T) => string | null,
): boolean {
  if (current === null || !events?.length) return false;
  const relevant = events.filter(e => Date.parse(e.changedAtUtc) > since && before(e) !== after(e))
    .sort((a, b) => Date.parse(a.changedAtUtc) - Date.parse(b.changedAtUtc));
  if (!relevant.length) return false;
  const previous = before(relevant[0]);
  return previous !== current && after(relevant[relevant.length - 1]) === current;
}

function repairChanges(item: AdminAppointment, plan: RepairPlan) {
  // The last Agreement mark closes the pending updates for that order. A new
  // approval after inspection also starts a fresh set of agreed conditions.
  const since = Math.max(-Infinity,
    ...item.manualContacts.filter(e => e.reason === 'Agreement').map(e => Date.parse(e.recordedAtUtc)).filter(Number.isFinite),
    ...item.history.filter(e => e.fromStatus === 'AwaitingInspection' && e.toStatus === 'Scheduled')
      .map(e => Date.parse(e.changedAtUtc)).filter(Number.isFinite),
  );
  return {
    price: changed(item.priceChanges, since, amount(plan.agreedPriceExact), e => amount(e.oldPriceExact), e => amount(e.newPriceExact)),
    start: changed(item.repairReschedules, since, dateKey(plan.plannedStartUtc),
      e => dateKey(e.previousStartUtc), e => dateKey(e.newStartUtc)),
    finish: changed(item.repairReschedules, since, dateKey(plan.estimatedFinishUtc),
      e => dateKey(e.previousFinishUtc), e => dateKey(e.newFinishUtc)),
    forecast: changed(item.forecastHistory, since, dateKey(forecastFinish(plan)),
      e => dateKey(e.previousFinishUtc), e => dateKey(e.newFinishUtc)),
    resume: changed(item.forecastHistory, since, dateKey(item.activePause?.expectedReturn ?? item.pauseExpectedReturn),
      e => dateKey(e.previousReturn), e => dateKey(e.newReturn)),
  };
}

export function contactMessage(
  item: AdminAppointment, reason: ContactReason, language: Language,
  offer?: Pick<PlanningOrder, 'alternativeStart' | 'alternativeFinish'> | null, now = Date.now(),
): string {
  const ru = language === 'ru';
  const locale = ru ? 'ru-UA' : 'uk-UA';
  const model = [item.make, item.model].filter(part => part?.trim()).join(' ');
  const vehicle = model ? `автомобіля ${model}` : 'вашого автомобіля';
  const vehicleRu = model ? `автомобиля ${model}` : 'вашего автомобиля';
  const subject = model ? `Ваш ${model}` : (ru ? 'Ваш автомобиль' : 'Ваш автомобіль');
  const say = (...sentences: (string | null)[]) =>
    [ru ? 'Здравствуйте!' : 'Добрий день!', ...sentences.filter(Boolean)].join(' ');
  const date = (value: string | null | undefined) => {
    const key = dateKey(value);
    return key ? kyivDate(`${key}T12:00:00Z`, locale).replace(/\s[рг]\.$/u, '') : null;
  };
  const inspection = item.inspectionStartUtc;
  const inspectionDay = date(inspection);
  const time = inspectionDay && /T\d{2}:\d{2}/.test(inspection) ? kyivTime(inspection, false, locale) : null;
  const inspectionSlot = inspectionDay && time
    ? (ru ? `${inspectionDay} в ${time}` : `${inspectionDay} о ${time}`)
    : inspectionDay;
  const discussRepair = () => say(ru ? `Предлагаем обсудить дальнейшие работы по ремонту ${vehicleRu}.`
    : `Пропонуємо обговорити подальші роботи з ремонту ${vehicle}.`);
  const discussInspection = () => say(ru ? `Подскажите, пожалуйста, нужно ли подобрать новое время для осмотра ${vehicleRu}?`
    : `Підкажіть, будь ласка, чи потрібно підібрати новий час для огляду ${vehicle}?`);
  const inspectionDone = () => say(ru ? `Осмотр ${vehicleRu} завершён. Предлагаем обсудить ремонт и согласовать дальнейшие шаги.`
    : `Огляд ${vehicle} завершено. Пропонуємо обговорити ремонт і погодити подальші кроки.`);
  const discussRepairDates = () => say(ru ? `Предлагаем обсудить даты ремонта ${vehicleRu}. Какие дни вам подойдут?`
    : `Пропонуємо обговорити дати ремонту ${vehicle}. Які дні вам підійдуть?`);
  const ready = () => item.repairTerminated
    ? say(ru ? `Работы по ремонту ${vehicleRu} прекращены. Автомобиль можно забрать в рабочие часы. Оплата выполненных работ — при выдаче.`
      : `Роботи з ремонту ${vehicle} припинено. Автомобіль можна забрати в робочі години. Оплата виконаних робіт — під час видачі.`)
    : say(ru ? `${subject} готов к выдаче. Его можно забрать в рабочие часы. Оплата — при выдаче.`
      : `${subject} готовий до видачі. Його можна забрати в робочі години. Оплата — під час видачі.`);

  switch (reason) {
    case 'NewAppointment':
    case 'ScheduleConflictOrReschedule': {
      if (item.status !== 'AwaitingInspection') return discussRepair();
      if (item.inspectionPerformed) return inspectionDone();
      if (item.needsReschedule) {
        const slot = inspectionSlot ? (ru ? `, запланированный на ${inspectionSlot},` : `, запланований на ${inspectionSlot},`) : '';
        return say(ru ? `Осмотр ${vehicleRu}${slot} нужно перенести. Подскажите, пожалуйста, какие день и время вам подойдут.`
          : `Огляд ${vehicle}${slot} потрібно перенести. Підкажіть, будь ласка, які день і час вам підійдуть.`);
      }
      if (!inspectionSlot || Date.parse(inspection) <= now) return discussInspection();
      const rescheduled = inspectionWasRescheduled(item);
      if (reason === 'ScheduleConflictOrReschedule' && !rescheduled) {
        return say(ru ? `Предлагаем обсудить другое время осмотра ${vehicleRu}. Какие день и время вам подойдут?`
          : `Пропонуємо обговорити інший час огляду ${vehicle}. Які день і час вам підійдуть?`);
      }
      const confirmation = rescheduled
        ? (ru ? `Подтверждаем новое время осмотра ${vehicleRu}.` : `Підтверджуємо новий час огляду ${vehicle}.`)
        : (ru ? `Подтверждаем запись на осмотр ${vehicleRu}.` : `Підтверджуємо запис на огляд ${vehicle}.`);
      return say(confirmation, ru ? `Ждём вас ${inspectionSlot}.` : `Чекаємо на вас ${inspectionSlot}.`);
    }
    case 'AwaitingAgreement':
      return item.status === 'AwaitingInspection' && item.inspectionPerformed ? inspectionDone() : discussRepair();
    case 'ReadyForPayment':
      return item.status === 'AwaitingPayment' ? ready() : discussRepair();
    case 'RepairDateConflict': {
      if (item.status !== 'Scheduled' || !item.dateConflict) return discussRepairDates();
      const start = date(item.alternativeStart);
      const duration = repairDuration(item.repairPlan);
      const finish = date(item.alternativeStart && duration ? addCalendarDays(item.alternativeStart, duration - 1) : null);
      const introduction = ru ? `Нужно согласовать новые даты ремонта ${vehicleRu}.` : `Потрібно узгодити нові дати ремонту ${vehicle}.`;
      if (!start) return say(introduction, ru ? 'Подскажите, пожалуйста, какие дни вам подойдут.' : 'Підкажіть, будь ласка, які дні вам підійдуть.');
      const period = finish && finish !== start
        ? (ru ? `Можем предложить период с ${start} по ${finish}.` : `Можемо запропонувати період із ${start} до ${finish}.`)
        : (ru ? `Можем предложить начало ${start}.` : `Можемо запропонувати початок ${start}.`);
      return say(introduction, period, ru ? 'Вам подходит этот вариант?' : 'Вам підходить цей варіант?');
    }
    case 'Agreement': {
      if (offer) {
        const start = date(offer.alternativeStart);
        const finish = date(offer.alternativeFinish);
        return start ? say(
          ru ? `Можем начать ремонт ${vehicleRu} раньше, ${start}.` : `Можемо розпочати ремонт ${vehicle} раніше, ${start}.`,
          finish ? (ru ? `Ориентировочное завершение — ${finish}.` : `Орієнтовне завершення — ${finish}.`) : null,
          ru ? 'Вам подходит этот вариант?' : 'Вам підходить цей варіант?',
        ) : discussRepairDates();
      }
      if (item.status === 'AwaitingPayment') return ready();
      const plan = item.repairPlan;
      if (!plan || !['Scheduled', 'InProgress', 'Paused'].includes(item.status)) return discussRepair();
      const start = item.status === 'Scheduled' ? date(plan.plannedStartUtc) : null;
      const finish = date(plan.estimatedFinishUtc);
      const forecast = date(forecastFinish(plan));
      const resume = date(item.activePause?.expectedReturn ?? item.pauseExpectedReturn);
      const exact = amount(plan.agreedPriceExact);
      const cost = exact !== null ? price(exact, plan.currency || 'UAH') : null;
      const changes = repairChanges(item, plan);
      const updated = [
        start && changes.start ? (ru ? `Новая дата начала — ${start}.` : `Нова дата початку — ${start}.`) : null,
        finish && changes.finish ? (ru ? `Согласованный срок окончания — ${finish}.` : `Погоджений строк завершення — ${finish}.`) : null,
        forecast && changes.forecast && !(changes.finish && forecast === finish)
          ? (ru ? `Ориентировочное завершение — ${forecast}.` : `Орієнтовне завершення — ${forecast}.`) : null,
        resume && changes.resume ? (ru ? `Ориентировочное возобновление работ — ${resume}.` : `Орієнтовне відновлення робіт — ${resume}.`) : null,
        cost && changes.price ? (ru ? `Новая стоимость — ${cost}.` : `Нова вартість — ${cost}.`) : null,
      ].filter(Boolean);
      if (updated.length) return say(ru ? `Обновили условия ремонта ${vehicleRu}.` : `Оновили умови ремонту ${vehicle}.`, ...updated);
      if (item.status === 'Scheduled' && item.dateConflict) return discussRepairDates();
      if (!start && !forecast && !resume && !cost) return discussRepair();
      return say(
        item.status === 'Scheduled'
          ? (ru ? `Подтверждаем согласованные условия ремонта ${vehicleRu}.` : `Підтверджуємо погоджені умови ремонту ${vehicle}.`)
          : (ru ? `Сообщаем актуальные условия ремонта ${vehicleRu}.` : `Повідомляємо актуальні умови ремонту ${vehicle}.`),
        start ? (ru ? `Начало — ${start}.` : `Початок — ${start}.`) : null,
        forecast ? (ru ? `Ориентировочное завершение — ${forecast}.` : `Орієнтовне завершення — ${forecast}.`) : null,
        resume ? (ru ? `Ориентировочное возобновление работ — ${resume}.` : `Орієнтовне відновлення робіт — ${resume}.`) : null,
        cost ? (ru ? `Стоимость — ${cost}.` : `Вартість — ${cost}.`) : null,
      );
    }
  }
}
