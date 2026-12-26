import { formatCompactWeeklyHours, LandingHours } from './landing';

describe('compact weekly hours', () => {
  const interval = (dayOfWeek: number, start = '09:00', end = '16:00'): LandingHours => ({ dayOfWeek, start, end });

  it('groups consecutive identical weekdays, while retaining distinct weekends', () => {
    const hours = [1, 2, 3, 4, 5].map(day => interval(day));
    hours.push(interval(6, '10:00', '14:00'));
    expect(formatCompactWeeklyHours(hours)).toEqual([
      { label: 'Пн–Пт', accessibleLabel: 'Понеділок – П’ятниця', intervals: ['09:00–16:00'] },
      { label: 'Сб', accessibleLabel: 'Субота', intervals: ['10:00–14:00'] },
      { label: 'Нд', accessibleLabel: 'Неділя', intervals: [] },
    ]);
  });

  it('compares every interval in sorted order and keeps separated days apart', () => {
    const hours = [interval(1, '13:00', '17:00'), interval(1, '08:00', '12:00'),
      interval(2, '08:00', '12:00'), interval(2, '13:00', '17:00'),
      interval(4, '08:00', '12:00'), interval(4, '13:30', '17:00'), interval(6, '08:00', '12:00')];
    const groups = formatCompactWeeklyHours(hours);
    expect(groups.map(group => group.label)).toEqual(['Пн–Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Нд']);
    expect(groups[0].intervals).toEqual(['08:00–12:00', '13:00–17:00']);
    expect(groups[3].intervals).toEqual([]);
  });

  it('groups adjacent days off and an identical full week without crossing the week boundary', () => {
    expect(formatCompactWeeklyHours([interval(3)]).map(group => group.label)).toEqual(['Пн–Вт', 'Ср', 'Чт–Нд']);
    expect(formatCompactWeeklyHours([0, 1, 2, 3, 4, 5, 6].map(day => interval(day))).map(group => group.label)).toEqual(['Пн–Нд']);
    expect(formatCompactWeeklyHours([])).toEqual([]);
  });
});
