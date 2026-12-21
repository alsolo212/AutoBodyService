import { expect, test } from '@playwright/test';

for (const width of [320, 1440]) {
  test(`repair conflict requires agreement and shows updated date at ${width}px`, async ({ page }) => {
    await page.clock.setFixedTime(new Date('2026-12-16T12:00:00Z'));
    await page.setViewportSize({ width, height: 900 });
    let agreedStart = '2026-12-17T22:00:00Z', agreedFinish = '2026-12-19T22:00:00Z', open = true, version = 1;
    let confirmations = 0;
    const plan = () => ({ agreedPriceExact: '5000', currency: 'UAH', plannedStartUtc: agreedStart, estimatedFinishUtc: agreedFinish, calendarDatesOnly: true, forecastFinishUtc: agreedFinish, forecastCalendarDatesOnly: true });
    const order = () => ({ id: 'order-1', make: 'Тест', model: 'Авто', customerName: 'Тест', customerPhone: '+380000000000', vin: null, registrationNumber: 'TEST-1', problemDescription: 'Опис', inspectionStartUtc: '2026-01-01T10:00:00Z', inspectionStartLocal: '2026-01-01T12:00:00+02:00', status: 'Scheduled', version, repairPlan: plan(), dateConflict: open, alternativeStart: open ? '2026-12-22' : null, history: [], participants: [], manualContacts: [], assignments: [], paymentConfirmation: null });
    await page.route('**/api/**', async route => {
      const req = route.request(), url = new URL(req.url());
      if (url.pathname === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false } });
      if (url.pathname === '/api/auth/antiforgery') return route.fulfill({ status: 204 });
      if (url.pathname === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
      if (url.pathname === '/api/admin/repair-planning/order-1/reschedule-preview') {
        const selected = url.searchParams.get('start');
        return route.fulfill({ json: { appointmentId: 'order-1', version, agreedStart: '2026-12-18', agreedFinish: '2026-12-20', durationDays: 3, alternativeStart: '2026-12-22', selectedStart: selected, selectedFinish: selected ? '2026-12-26' : null, fits: !!selected } });
      }
      if (url.pathname === '/api/admin/repair-planning/order-1/reschedule' && req.method() === 'POST') {
        expect(req.postDataJSON()).toEqual({ version: 1, start: '2026-12-24', customerAgreed: true });
        confirmations++; open = false; agreedStart = '2026-12-23T22:00:00Z'; agreedFinish = '2026-12-25T22:00:00Z'; version++;
        return route.fulfill({ status: 204 });
      }
      if (url.pathname === '/api/admin/appointments') {
        const items = url.searchParams.get('status') === 'Scheduled' ? [order()] : [];
        return route.fulfill({ json: { items, total: items.length, page: 1, pageSize: 10 } });
      }
      if (url.pathname === '/api/appointments/order-1' || url.pathname === '/api/appointments/my/order-1') return route.fulfill({ json: order() });
      if (url.pathname === '/api/appointments/my') return route.fulfill({ json: [order()] });
      return route.fulfill({ json: [] });
    });
    await page.goto('/account/appointments/order-1');
    await expect(page.locator('[aria-labelledby="customer-plan-heading"]')).toContainText('18.12.2026');
    await page.goto('/admin/appointments');
    const card = page.locator('[data-card-id="order-1"]');
    await expect(card).toContainText('18.12.2026 — 20.12.2026'); await expect(card).toContainText('22.12.2026');
    await card.getByRole('link', { name: 'Тест Авто' }).click();
    await page.getByRole('tab', { name: 'Ручний зв’язок' }).click();
    await page.locator('#contact-reason').selectOption('RepairDateConflict');
    await page.getByRole('button', { name: 'Зв’язатися з клієнтом', exact: true }).click();
    const dialog = page.getByRole('dialog', { name: 'Зв’язатися з клієнтом' });
    await expect(dialog).toContainText('Тривалість: 3'); await expect(dialog).toContainText('22.12.2026');
    await dialog.getByRole('link', { name: 'Обрати дату ремонту' }).click();
    await expect(page.locator('#repair-move-start')).toBeVisible();
    await page.getByRole('button', { name: 'Закрити', exact: true }).click();
    await page.getByRole('button', { name: 'Обрати дату у вартості та термінах' }).click();
    await expect(page.locator('#repair-move-start')).toHaveValue('2026-12-22');
    await page.locator('#repair-move-start').fill('2026-12-24');
    await page.getByRole('button', { name: 'Перевірити весь період' }).click();
    await expect(page.getByText('Період доступний.', { exact: false })).toBeVisible();
    await page.getByRole('button', { name: 'Підтвердити перенесення' }).click();
    await expect(page.getByRole('alert').filter({ hasText: 'згоду клієнта' })).toBeVisible();
    expect(confirmations).toBe(0);
    await page.getByLabel('Клієнт погодив нову дату').check();
    await page.getByRole('button', { name: 'Підтвердити перенесення' }).click();
    await expect(page.getByText('Узгоджену дату ремонту змінено.')).toBeVisible();
    expect(confirmations).toBe(1);
    await expect(page.locator('.date-conflict')).toHaveCount(0);
    await page.goto('/account/appointments/order-1');
    await expect(page.locator('[aria-labelledby="customer-plan-heading"]')).toContainText('24.12.2026');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  });
}
