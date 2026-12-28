import { expect, Page, test } from '@playwright/test';

async function setup(page: Page, language = 'uk') {
  const makeItem = (i: number) => ({ id: `id-${i}`, customerName: `Клієнт ${i}`, make: 'Тест', model: `Авто ${i}`, status: 'AwaitingInspection', inspectionStartUtc: '2027-01-01T09:00:00Z', inspectionStartLocal: '2027-01-01T11:00:00+02:00', occurredAtUtc: '2026-12-01T08:00:00Z' });
  const upcoming = Array.from({ length: 13 }, (_, i) => makeItem(i));
  const recent = Array.from({ length: 13 }, (_, i) => makeItem(i));
  const cancellations = Array.from({ length: 13 }, (_, i) => ({ ...makeItem(i), id: 'same-order', eventId: `event-${i}` }));
  let tasks = Array.from({ length: 26 }, (_, i) => ({ appointmentId: `id-${i}`, customerName: `Клієнт ${i}`, make: 'Тест', model: `Авто ${i}`, reason: 'NewAppointment', triggeredAtUtc: '2026-12-01T08:00:00Z' }));
  let failPage = true;
  await page.route('**/api/**', route => {
    const url = new URL(route.request().url()); const path = url.pathname;
    if (path === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false, language } });
    if (path === '/api/auth/antiforgery') return route.fulfill({ status: 204 });
    if (path === '/api/admin/repair-capacity') return route.fulfill({ json: { workplaces: 2, inProgress: 0, days: [] } });
    if (path === '/api/admin/repair-planning') return route.fulfill({ json: { conflicts: [], earlyOpportunity: null } });
    if (path === '/api/admin/dashboard') return route.fulfill({ json: { counts: { awaitingInspection: 1, scheduled: 0, inProgress: 0, awaitingPayment: 0 }, upcomingInspections: upcoming.slice(0, 10), newAppointments: recent.slice(0, 10), cancellations: cancellations.slice(0, 10), contactTasks: tasks.slice(0, 20) } });
    if (path === '/api/admin/inspection-calendar') return route.fulfill({ json: upcoming });
    if (path === '/api/inspection-slots') return route.fulfill({ json: { slots: [] } });
    if (path.startsWith('/api/admin/dashboard/items/') || path === '/api/admin/dashboard/contacts') {
      const offset = Number(url.searchParams.get('offset')); const limit = Number(url.searchParams.get('limit'));
      if (path.endsWith('/new') && offset === 3 && failPage) { failPage = false; return route.fulfill({ status: 500 }); }
      const all = path.endsWith('/new') ? recent : path.endsWith('/upcoming') ? upcoming : path.endsWith('/cancellations') ? cancellations : tasks;
      return route.fulfill({ json: { items: all.slice(offset, offset + limit), offset, hasMore: offset + limit < all.length } });
    }
    const contact = path.match(/^\/api\/admin\/appointments\/(id-\d+)\/manual-contact$/);
    if (contact && route.request().method() === 'POST') { tasks = tasks.filter(task => task.appointmentId !== contact[1]); return route.fulfill({ status: 204 }); }
    const details = path.match(/^\/api\/appointments\/(id-(\d+))$/);
    if (details) return route.fulfill({ json: {
      ...makeItem(Number(details[2])), customerPhone: '+380000000000', version: 1, problemDescription: 'Тестовий огляд',
      history: [], manualContacts: [], repairPlan: null, assignments: null, participants: null, paymentConfirmation: null,
    } });
    if (path === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
    return route.fulfill({ json: [] });
  });
}

test('today inspections and paged overview lists retain retry and distinct cancellation events', async ({ page }) => {
  await setup(page); await page.goto('/admin');
  for (const id of ['contacts-title', 'new-title', 'cancel-title'])
    await expect(page.locator(`section[aria-labelledby="${id}"] li.entry`)).toHaveCount(3);
  const upcoming = page.locator('section[aria-labelledby="upcoming-title"]');
  await expect(upcoming.locator('li.entry')).toHaveCount(13);
  await expect(upcoming).toContainText('Авто 12');
  await expect(upcoming.getByRole('button', { name: 'Наступні' })).toHaveCount(0);
  const recent = page.locator('section[aria-labelledby="new-title"]');
  await recent.getByRole('button', { name: 'Наступні' }).click();
  await expect(recent.getByRole('alert')).toContainText('Не вдалося');
  await expect(recent).toContainText('Авто 0');
  await recent.getByRole('button', { name: 'Спробувати ще раз' }).click();
  await expect(recent).toContainText('Авто 3');
  for (let i = 0; i < 3; i++) await recent.getByRole('button', { name: 'Наступні' }).click();
  await expect(recent).toContainText('Авто 12');
  await expect(recent.getByRole('button', { name: 'Наступні' })).toBeDisabled();
  await recent.getByRole('button', { name: 'Попередні' }).click(); await expect(recent).toContainText('Авто 9');
  const cancellations = page.locator('section[aria-labelledby="cancel-title"]');
  for (let i = 0; i < 4; i++) await cancellations.getByRole('button', { name: 'Наступні' }).click();
  await expect(cancellations).toContainText('Авто 12');
  await expect(cancellations.locator('li.entry')).toHaveCount(1);
});

test('contact tasks beyond twenty remain actionable and refresh after contact', async ({ page }, testInfo) => {
  await page.clock.setFixedTime(new Date('2026-12-28T12:00:00Z'));
  await setup(page); await page.setViewportSize({ width: 320, height: 740 }); await page.goto('/admin');
  const panel = page.locator('section[aria-labelledby="contacts-title"]');
  await expect(panel.locator('li.entry')).toHaveCount(3);
  await page.screenshot({ path: testInfo.outputPath('dashboard-compact-phone.png'), fullPage: true });
  await expect(panel.locator('.count')).toHaveCount(0);
  for (let i = 0; i < 8; i++) await panel.getByRole('button', { name: 'Наступні' }).click();
  await expect(panel).toContainText('Авто 24'); await expect(panel).toContainText('Авто 25');
  await expect(panel.getByRole('button', { name: 'Наступні' })).toBeDisabled();
  await panel.getByRole('button', { name: 'Зв’язатися з клієнтом: Клієнт 24, Тест Авто 24, Нова заявка' }).click();
  const dialog = page.getByRole('dialog', { name: 'Зв’язатися з клієнтом' });
  await expect(dialog).toContainText('Клієнт 24');
  await expect(dialog.locator('.message')).toContainText('1 січня 2027 о 11:00');
  await expect(dialog.getByRole('combobox', { name: 'Мова повідомлення' })).toHaveValue('uk');
  await dialog.getByRole('combobox', { name: 'Мова повідомлення' }).selectOption('ru');
  await expect(dialog.locator('.message')).toContainText('1 января 2027 в 11:00');
  await expect(dialog.getByRole('button', { name: 'Копіювати текст' })).toBeVisible();
  expect(await dialog.locator('.phone-actions').evaluate(element => parseFloat(getComputedStyle(element).columnGap))).toBeGreaterThanOrEqual(12);
  expect(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
  await dialog.getByRole('button', { name: 'Позначити, що зв’язалися' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Ручний контакт відмічено' })).toBeVisible();
  await expect(panel).toContainText('Авто 0'); await expect(panel).not.toContainText('Авто 24');
  for (let i = 0; i < 8; i++) await panel.getByRole('button', { name: 'Наступні' }).click();
  await expect(panel).toContainText('Авто 25'); await expect(panel).not.toContainText('Авто 24');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});

test('Russian order details default to a Ukrainian message and share the selected reason and language with the dialog', async ({ page }) => {
  await page.clock.setFixedTime(new Date('2026-12-28T12:00:00Z'));
  await setup(page, 'ru');
  await page.goto('/admin/appointments/id-0');
  await page.getByRole('tab', { name: 'Связаться с клиентом' }).click();
  const panel = page.getByRole('tabpanel', { name: 'Связаться с клиентом' });
  const reason = panel.getByRole('combobox', { name: 'Повод для связи' });
  const language = panel.getByRole('combobox', { name: 'Язык сообщения' });
  const message = panel.locator('.message');
  await expect(language).toHaveValue('uk');
  await expect(message).toContainText('Чекаємо на вас 1 січня 2027 о 11:00');
  await reason.selectOption('RepairDateConflict');
  await expect(message).toHaveText('Добрий день! Пропонуємо обговорити дати ремонту автомобіля Тест Авто 0. Які дні вам підійдуть?');
  await language.selectOption('ru');
  await expect(message).toContainText('Предлагаем обсудить даты ремонта');
  const expected = await message.textContent();
  await panel.getByRole('button', { name: 'Связаться с клиентом' }).click();
  const dialog = page.getByRole('dialog', { name: 'Связаться с клиентом' });
  await expect(dialog.getByRole('combobox', { name: 'Язык сообщения' })).toHaveValue('ru');
  await expect(dialog.locator('.message')).toHaveText(expected ?? '');
});
