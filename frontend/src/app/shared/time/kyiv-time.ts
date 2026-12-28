import { displayLocale } from '../../core/i18n/locale';
const zone = 'Europe/Kyiv';
const keyFormatter = new Intl.DateTimeFormat('en-CA', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
const offsetFormatter = new Intl.DateTimeFormat('en-US', { timeZone: zone, timeZoneName: 'longOffset' });

/** Calendar-only repair plans have no agreed time of day. */
export function kyivDate(value: string, locale = displayLocale()): string {
  return new Intl.DateTimeFormat(locale, { timeZone: zone, day: 'numeric', month: 'long', year: 'numeric' }).format(new Date(value));
}

/** Add the offset when Kyiv's local time occurs twice during the autumn transition. */
export function kyivTime(value: string, withDate = false, locale = displayLocale()): string {
  const instant = new Date(value);
  const formatted = new Intl.DateTimeFormat(locale, {
    timeZone: zone, ...(withDate ? { day: 'numeric', month: 'long', year: 'numeric', hour: '2-digit', minute: '2-digit' } : { hour: '2-digit', minute: '2-digit' }),
  }).format(instant);
  const time = instant.getTime();
  const key = keyFormatter.format(instant);
  const ambiguous = [-3600000, 3600000].some(delta => keyFormatter.format(new Date(time + delta)) === key);
  if (!ambiguous) return formatted;
  const offset = offsetFormatter.formatToParts(instant).find(part => part.type === 'timeZoneName')?.value.replace('GMT', 'UTC');
  return `${formatted} (${offset})`;
}

/** ISO calendar date in Kyiv, independent of the browser's time zone. */
export function kyivDateKey(value: string | Date): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(value));
}

/** Add whole calendar days without crossing a local DST boundary. */
export function addCalendarDays(value: string, days: number): string | null {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value) || !Number.isSafeInteger(days) || days < 0) return null;
  const date = new Date(`${value}T00:00:00Z`);
  if (Number.isNaN(date.getTime()) || date.toISOString().slice(0, 10) !== value) return null;
  date.setUTCDate(date.getUTCDate() + days);
  if (Number.isNaN(date.getTime()) || date.getUTCFullYear() < 2 || date.getUTCFullYear() > 9998) return null;
  return date.toISOString().slice(0, 10);
}

export function calendarDate(value: string): string {
  const [year, month, day] = value.split('-');
  return `${day}.${month}.${year}`;
}

/** Numeric Kyiv date, retaining time and ambiguous offset for recorded instants. */
export function kyivNumeric(value: string, withTime = false): string {
  const date = calendarDate(kyivDateKey(value));
  return withTime ? `${date} ${kyivTime(value)}` : date;
}
