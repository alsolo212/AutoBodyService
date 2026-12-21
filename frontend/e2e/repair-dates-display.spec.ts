import { expect, Page, test } from '@playwright/test';

async function setup(page: Page) {
  const plan = { agreedPriceExact: '5000', currency: 'UAH', plannedStartUtc: '2026-12-20T22:00:00Z', estimatedFinishUtc: '2026-12-24T22:00:00Z', calendarDatesOnly: true, forecastFinishUtc: '2026-12-29T22:00:00Z', forecastCalendarDatesOnly: true };
  const history = [{ fromStatus: 'InProgress', toStatus: 'AwaitingPayment', changedAtUtc: '2026-12-24T10:00:00Z', actorName: 'INTERNAL ACTOR', reason: 'INTERNAL REASON' }];
  const base = { make: 'Тестовий', model: 'Автомобіль', customerName: 'Тест', customerPhone: '+380000000000', inspectionStartUtc: '2026-12-17T10:00:00Z', inspectionStartLocal: '2026-12-17T12:00:00+02:00', vin: null, registrationNumber: 'TEST-42', problemDescription: 'Опис', version: 1, repairPlan: plan, history, participants: [], manualContacts: [], assignments: [], paymentConfirmation: null };
  const rows = [
    { ...base, id: 'scheduled', status: 'Scheduled', dateConflict: true, alternativeStart: '2026-12-31' },
    { ...base, id: 'working', status: 'InProgress', actualRepairStartedOn: '2026-12-19', isOverdue: true },
    { ...base, id: 'paused', status: 'Paused', actualRepairStartedOn: null, pauseExpectedReturn: '2026-12-30' },
    { ...base, id: 'ready', status: 'AwaitingPayment', actualRepairStartedOn: '2026-12-19', actualRepairFinishedOn: '2026-12-24', repairTerminated: true },
    { ...base, id: 'completed', status: 'Completed', actualRepairStartedOn: null, actualRepairFinishedOn: null },
    { ...base, id: 'cancelled', status: 'Cancelled', registrationNumber: null, actualRepairStartedOn: '2026-12-19', actualRepairFinishedOn: '2026-12-24' },
  ];
  const changes = [{ previousFinishUtc: '2026-12-24T22:00:00Z', newFinishUtc: '2026-12-29T22:00:00Z', previousReturn: null, newReturn: null, changedAtUtc: '2026-12-20T10:00:00Z', actorName: 'INTERNAL ACTOR' }];
  const moves = [{ previousStartUtc: '2026-12-20T22:00:00Z', previousFinishUtc: '2026-12-24T22:00:00Z', previousCalendarDatesOnly: true, newStartUtc: '2026-12-21T22:00:00Z', newFinishUtc: '2026-12-25T22:00:00Z', newCalendarDatesOnly: true, changedAtUtc: '2026-12-19T10:00:00Z', actorName: 'INTERNAL ACTOR' }];
  await page.route('**/api/**', route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false } });
    if (url.pathname === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
    if (url.pathname === '/api/admin/appointments') {
      const selected = url.searchParams.get('status');
      const items = rows.filter(r => r.status === selected || selected === 'InProgress' && r.status === 'Paused' && url.searchParams.get('includePaused') === 'true');
      return route.fulfill({ json: { items, total: items.length, page: 1, pageSize: 10 } });
    }
    if (url.pathname === '/api/appointments/my') return route.fulfill({ json: rows });
    const match = url.pathname.match(/^\/api\/appointments\/(?:my\/)?([^/]+)$/);
    if (match) {
      const row = rows.find(r => r.id === match[1]);
      return row ? route.fulfill({ json: { ...row, forecastHistory: changes, repairReschedules: moves } }) : route.fulfill({ status: 404 });
    }
    return route.fulfill({ json: [] });
  });
}

for (const width of [320, 1440]) {
  test(`repair dates, history and keyboard controls at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 }); await setup(page);
    await page.goto('/admin/appointments');
    const card = (id: string) => page.locator(`[data-card-id="${id}"]`);
    await expect(card('scheduled')).toContainText('21.12.2026 — 30.12.2026');
    await expect(card('working')).toContainText('19.12.2026 — 30.12.2026');
    await expect(card('working')).toContainText('Прострочено');
    await expect(card('paused')).toContainText('Дата невідома — 30.12.2026');
    await expect(card('paused').locator('.paused-label')).toHaveAttribute('title', 'Призупинено до 30.12.2026');
    await expect(card('paused').locator('.paused-label .visually-hidden')).toHaveText('30.12.2026');
    await expect(card('ready')).toContainText('19.12.2026 — 24.12.2026');
    await expect(card('ready')).toContainText('Ремонт припинено'); await expect(card('ready')).not.toContainText('30.12.2026');
    await expect(card('completed')).toContainText('Дата невідома — Дата невідома');
    await expect(card('cancelled')).not.toContainText('₴'); await expect(card('cancelled')).not.toContainText('2026');
    await expect(card('cancelled').locator('.vehicle-plate')).toHaveCount(0);
    const menu = card('cancelled').locator('summary'); await menu.focus(); await page.keyboard.press('Enter');
    await expect(card('cancelled').getByRole('link', { name: 'Перегляд' })).toBeVisible();
    await page.keyboard.press('Escape'); await expect(menu).toBeFocused();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);

    await page.goto('/account/appointments');
    const ownerCards = page.locator('article.card'); await expect(ownerCards).toHaveCount(6);
    await expect(ownerCards.nth(1)).toContainText('19.12.2026'); await expect(ownerCards.nth(1)).toContainText('30.12.2026');
    await expect(ownerCards.nth(4)).toContainText('Дата невідома'); await expect(ownerCards.nth(4)).not.toContainText('30.12.2026');
    await expect(ownerCards.nth(5)).not.toContainText('2026');
    const title = ownerCards.nth(3).getByRole('heading').getByRole('link');
    await expect(title).toHaveAttribute('href', '/account/appointments/ready'); await title.focus(); await page.keyboard.press('Enter');
    await expect(page).toHaveURL(/\/account\/appointments\/ready$/);
    const detail = page.locator('[aria-labelledby="customer-plan-heading"]');
    await expect(detail).toContainText('Попередній прогноз готовності'); await expect(detail).toContainText('24.12.2026');
    await expect(detail).not.toContainText('Орієнтовне завершення'); await expect(page.getByText('Ремонт припинено').first()).toBeVisible();
    await page.getByText('Історія прогнозу готовності').click();
    await expect(page.locator('details.customer-history').filter({ hasText: 'Історія прогнозу' })).toContainText('25.12.2026 → 30.12.2026');
    await page.getByText('Історія погоджених дат ремонту').click();
    await expect(page.locator('details.customer-history').filter({ hasText: 'Історія погоджених' })).toContainText('21.12.2026');
    await expect(page.locator('main')).not.toContainText('INTERNAL ACTOR'); await expect(page.locator('main')).not.toContainText('INTERNAL REASON');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);

    await page.goto('/admin/appointments/ready');
    const admin = page.locator('[aria-labelledby="plan-heading"]');
    await expect(admin).toContainText('Попередній прогноз готовності'); await expect(admin).toContainText('24.12.2026');
    await page.getByRole('tab', { name: 'Історія' }).focus(); await page.keyboard.press('Enter');
    await expect(page.locator('#detail-panel-history')).toContainText('25.12.2026 → 30.12.2026');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  });
}
