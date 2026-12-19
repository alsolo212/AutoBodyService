import { expect, test } from '@playwright/test';

for (const width of [320, 1440]) {
  test(`pause and forecast stay consistent at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    let status = 'InProgress', expectedReturn: string | null = null, forecast = '2099-12-17T22:00:00Z', version = 1;
    const repairPlan = () => ({ agreedPriceExact: '5000', currency: 'UAH', plannedStartUtc: '2099-12-10T22:00:00Z', estimatedFinishUtc: '2099-12-17T22:00:00Z', calendarDatesOnly: true, forecastFinishUtc: forecast, forecastCalendarDatesOnly: true });
    const item = () => ({ id: 'order-1', make: 'Тест', model: 'Авто', customerName: 'Тест', customerPhone: '+380000000000', vin: null, registrationNumber: 'TEST-1', problemDescription: 'Опис', inspectionStartUtc: '2099-01-01T10:00:00Z', inspectionStartLocal: '2099-01-01T12:00:00+02:00', status, version, repairPlan: repairPlan(), history: [], participants: [], manualContacts: [], assignments: [], paymentConfirmation: null, suggestedRemainingWorkDays: 2, pauseExpectedReturn: expectedReturn,
      activePause: expectedReturn ? { id: 'pause-1', reason: 'Деталь', durationDays: 2, workplaceReleased: false, startedOn: '2099-12-18', expectedReturn, remainingWorkDays: 2 } : null });
    let pauseBody: unknown;
    await page.route('**/api/**', async route => {
      const req = route.request(), url = new URL(req.url());
      if (url.pathname === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false } });
      if (url.pathname === '/api/auth/antiforgery') return route.fulfill({ status: 204 });
      if (url.pathname === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
      if (url.pathname === '/api/admin/appointments/order-1/pause' && req.method() === 'POST') {
        pauseBody = req.postDataJSON(); status = 'Paused'; expectedReturn = '2099-12-20'; forecast = '2099-12-21T22:00:00Z'; version++;
        return route.fulfill({ status: 204 });
      }
      if (url.pathname === '/api/admin/appointments/order-1/pause/expected-return' && req.method() === 'PUT') {
        expectedReturn = req.postDataJSON().expectedReturn; forecast = '2099-12-23T22:00:00Z'; version++;
        return route.fulfill({ status: 204 });
      }
      if (url.pathname === '/api/admin/appointments') {
        const selected = url.searchParams.get('status');
        const items = selected === status || (status === 'Paused' && selected === 'InProgress' && url.searchParams.get('includePaused') === 'true') ? [item()] : [];
        return route.fulfill({ json: { items, total: items.length, page: 1, pageSize: 10 } });
      }
      if (url.pathname === '/api/appointments/order-1' || url.pathname === '/api/appointments/my/order-1') return route.fulfill({ json: item() });
      if (url.pathname === '/api/appointments/my') return route.fulfill({ json: [item()] });
      return route.fulfill({ json: [] });
    });
    await page.goto('/admin/appointments/order-1');
    await page.getByRole('button', { name: 'Призупинити', exact: true }).click();
    await page.locator('#pause-reason').fill('Деталь');
    await page.locator('#pause-return').fill('2099-12-20');
    await expect(page.locator('#pause-remaining')).toHaveValue('2');
    await expect(page.locator('[aria-labelledby="pause-heading"]')).toContainText('22.12.2099');
    await page.getByRole('button', { name: 'Підтвердити паузу' }).click();
    await expect(page.locator('[aria-labelledby="pause-details"]')).toContainText('22 грудня 2099');
    expect(pauseBody).toMatchObject({ expectedReturn: '2099-12-20', remainingWorkDays: 2, workplaceReleased: false });
    await page.getByRole('button', { name: 'Змінити дату відновлення' }).click();
    await page.locator('#pause-return-change').fill('2099-12-22');
    await page.getByRole('button', { name: 'Зберегти дату' }).click();
    await expect(page.locator('[aria-labelledby="pause-details"]')).toContainText('24 грудня 2099');
    await expect(page.locator('#delay-heading')).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.goto('/admin/appointments');
    await expect(page.locator('[data-card-id="order-1"]')).toContainText('24.12.2099');
    await expect(page.locator('[data-card-id="order-1"]')).toContainText('22.12.2099');
    await page.goto('/account/appointments');
    await expect(page.locator('article.card').first()).toContainText('24 грудня 2099');
    await expect(page.locator('article.card').first()).toContainText('22.12.2099');
    await page.goto('/account/appointments/order-1');
    await expect(page.locator('[aria-labelledby="customer-plan-heading"]')).toContainText('24 грудня 2099');
    await expect(page.locator('[aria-labelledby="customer-plan-heading"]')).toContainText('22.12.2099');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  });
}
