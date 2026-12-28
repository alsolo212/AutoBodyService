import { describe, expect, it } from 'vitest';
import type { AdminAppointment } from '../appointment-details/admin-appointment-api';
import { contactMessage, defaultContactReason } from './contact-message';

const order: AdminAppointment = {
  id: 'order', vin: null, make: 'BMW', model: 'X5', problemDescription: 'Огляд',
  customerName: 'Клієнт', customerPhone: '+380000000000', status: 'AwaitingInspection',
  inspectionStartUtc: '2027-01-14T08:30:00Z', version: 1, history: [], manualContacts: [],
  repairPlan: null, participants: null, assignments: null, paymentConfirmation: null,
};
const plan = { agreedPriceExact: '21000', currency: 'UAH', plannedStartUtc: '2027-01-15', estimatedFinishUtc: '2027-01-20' };
const change = { oldPriceExact: '18000', newPriceExact: '21000', reason: 'Внутрішня примітка', changedAtUtc: '2027-01-15T10:00:00Z' };
const forecast = { previousFinishUtc: '2027-01-20', newFinishUtc: '2027-01-22', previousReturn: null, newReturn: null, actorName: 'Оператор', changedAtUtc: '2027-01-16T10:00:00Z' };
const now = Date.parse('2027-01-10T00:00:00Z');

describe('contact messages', () => {
  it('uses Kyiv time and the selected message language for an available appointment', () => {
    expect(contactMessage(order, 'NewAppointment', 'uk', null, now))
      .toContain('Підтверджуємо запис на огляд автомобіля BMW X5. Чекаємо на вас 14 січня 2027 о 10:30.');
    expect(contactMessage(order, 'NewAppointment', 'ru', null, now))
      .toContain('Подтверждаем запись на осмотр автомобиля BMW X5. Ждём вас 14 января 2027 в 10:30.');
    const repeated = contactMessage({ ...order, inspectionStartUtc: '2027-10-31T01:30:00Z' }, 'NewAppointment', 'uk', null, now);
    expect(repeated).toContain('03:30 (UTC+02:00)');
  });

  it('proposes a new time for conflicts and checks whether a new slot is needed after the old one passed', () => {
    expect(contactMessage({ ...order, needsReschedule: true }, 'NewAppointment', 'uk', null, now)).toContain('потрібно перенести');
    const past = contactMessage(order, 'NewAppointment', 'uk', null, Date.parse('2027-01-15'));
    expect(past).toContain('чи потрібно підібрати новий час');
    expect(past).not.toContain('Підтверджуємо');
    const chosen = contactMessage(order, 'ScheduleConflictOrReschedule', 'uk', null, now);
    expect(chosen).toContain('Пропонуємо обговорити інший час');
    const rescheduled = { ...order, inspectionReschedules: [{
      previousStartUtc: '2027-01-13T08:30:00Z', newStartUtc: order.inspectionStartUtc,
      changedAtUtc: '2027-01-11T10:00:00Z', actorName: 'Оператор',
    }] };
    expect(defaultContactReason(rescheduled)).toBe('ScheduleConflictOrReschedule');
    expect(contactMessage(rescheduled, 'ScheduleConflictOrReschedule', 'uk', null, now)).toContain('Підтверджуємо новий час');
  });

  it('uses a direct proposal with no repair price or dates before an agreement', () => {
    const inspected = { ...order, inspectionPerformed: true };
    expect(defaultContactReason(inspected)).toBe('AwaitingAgreement');
    expect(contactMessage(inspected, 'AwaitingAgreement', 'uk')).toContain('Пропонуємо обговорити ремонт');
    expect(contactMessage(inspected, 'AwaitingAgreement', 'ru')).not.toContain('₴');
  });

  it('mentions only what changed and combines pending price and forecast updates', () => {
    const scheduled: AdminAppointment = { ...order, status: 'Scheduled', repairPlan: plan, priceChanges: [change] };
    const priceOnly = contactMessage(scheduled, 'Agreement', 'uk');
    expect(priceOnly).toContain('Нова вартість — 21\u00a0000,00 ₴.');
    expect(priceOnly).not.toMatch(/18\u00a0000|Внутрішня|січня/);
    const active: AdminAppointment = {
      ...scheduled, status: 'InProgress', repairPlan: { ...plan, forecastFinishUtc: forecast.newFinishUtc }, forecastHistory: [forecast],
    };
    const both = contactMessage(active, 'Agreement', 'uk');
    expect(both).toContain('Орієнтовне завершення — 22 січня 2027.');
    expect(both).toContain('Нова вартість');
    const datesOnly = contactMessage({
      ...active, manualContacts: [{ reason: 'Agreement', actorName: 'Оператор', recordedAtUtc: '2027-01-15T11:00:00Z' }],
    }, 'Agreement', 'uk');
    expect(datesOnly).toContain('22 січня');
    expect(datesOnly).not.toMatch(/₴|20 січня/);
  });

  it('uses current conditions when the price returned to its starting value', () => {
    const text = contactMessage({
      ...order, status: 'Scheduled', repairPlan: { ...plan, agreedPriceExact: change.oldPriceExact },
      priceChanges: [{ ...change, oldPriceExact: change.newPriceExact, newPriceExact: change.oldPriceExact, changedAtUtc: '2027-01-16T10:00:00Z' }, change],
    }, 'Agreement', 'ru');
    expect(text).toContain('Подтверждаем согласованные условия');
    expect(text).not.toContain('Новая стоимость');
    expect(text).not.toContain('21\u00a0000');
  });

  it('shows the confirmed new dates once when a reschedule also updated the forecast', () => {
    const date = '2027-01-17';
    const item: AdminAppointment = {
      ...order, status: 'Scheduled', repairPlan: { ...plan, plannedStartUtc: date, estimatedFinishUtc: forecast.newFinishUtc },
      forecastHistory: [forecast], repairReschedules: [{
        previousStartUtc: plan.plannedStartUtc, previousFinishUtc: plan.estimatedFinishUtc, previousCalendarDatesOnly: true,
        newStartUtc: date, newFinishUtc: forecast.newFinishUtc, newCalendarDatesOnly: true,
        actorName: 'Оператор', changedAtUtc: forecast.changedAtUtc,
      }],
    };
    const text = contactMessage(item, 'Agreement', 'uk');
    expect(text).toContain('Нова дата початку — 17 січня');
    expect(text.match(/22 січня/g)).toHaveLength(1);
    expect(text).not.toMatch(/15 січня|20 січня|₴/);
  });

  it('offers available dates or asks for suitable dates if the repair conflict has no alternative', () => {
    const conflict: AdminAppointment = { ...order, status: 'Scheduled', dateConflict: true, repairPlan: plan };
    const alternative = contactMessage({ ...conflict, alternativeStart: '2027-01-22' }, 'RepairDateConflict', 'uk');
    expect(alternative).toContain('із 22 січня 2027 до 27 січня 2027');
    expect(contactMessage(conflict, 'RepairDateConflict', 'uk')).toContain('які дні вам підійдуть');
    expect(contactMessage({ ...conflict, dateConflict: false }, 'RepairDateConflict', 'uk')).not.toContain('Потрібно');
    const earlier = contactMessage({ ...conflict, dateConflict: false }, 'Agreement', 'ru', { alternativeStart: '2027-01-14', alternativeFinish: null });
    expect(earlier).toContain('Можем начать ремонт');
    expect(earlier).not.toMatch(/согласованные условия|завершение/);
  });

  it('omits missing terms and amounts in messages about pickup', () => {
    const unknown = contactMessage({ ...order, status: 'Scheduled', repairPlan: { ...plan, agreedPriceExact: '', estimatedFinishUtc: '' } }, 'Agreement', 'uk');
    expect(unknown).toContain('Початок — 15 січня');
    expect(unknown).not.toMatch(/вартість|₴|завершення|невідомо/i);
    const ready = { ...order, status: 'AwaitingPayment' as const, repairPlan: plan };
    expect(contactMessage(ready, 'ReadyForPayment', 'uk')).toContain('готовий до видачі');
    const partial = contactMessage({ ...ready, repairTerminated: true }, 'ReadyForPayment', 'uk');
    expect(partial).toContain('Оплата виконаних робіт — під час видачі.');
    expect(contactMessage(ready, 'ReadyForPayment', 'ru')).not.toMatch(/₴|21\s000/);
    expect(partial).not.toMatch(/₴|21\s000|готовий/);
  });
});
