import { expect, test } from '@playwright/test';

for (const width of [320, 1440]) {
  test(`customer detail is readable and owner-scoped at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.route('**/api/**', route => {
      const url = new URL(route.request().url());
      if (url.pathname === '/api/auth/session') return route.fulfill({ json: { name: 'Тестовий власник', phone: '+380000000000', roles: ['User'], mustChangePassword: false } });
      if (url.pathname === '/api/appointments/my') return route.fulfill({ json: [{ id: 'own' }] });
      if (url.pathname === '/api/appointments/my/own') return route.fulfill({ json: {
        id: 'own', make: 'BMW', model: 'X5M', registrationNumber: 'AA 1234 BB', vin: '1HGCM82633A123456', problemDescription: 'Пошкоджено двері',
        inspectionStartUtc: '2099-01-01T10:00:00Z', status: 'InProgress',
        history: [{ fromStatus: null, toStatus: 'AwaitingInspection', changedAtUtc: '2098-12-31T10:00:00Z' }, { fromStatus: 'AwaitingInspection', toStatus: 'Scheduled', changedAtUtc: '2099-01-01T11:00:00Z', actorName: 'Приватний адміністратор', reason: 'Приватна причина' }],
        repairPlan: { agreedPriceExact: '5000', currency: 'UAH', plannedStartUtc: '2099-01-02T22:00:00Z', estimatedFinishUtc: '2099-01-10T22:00:00Z', calendarDatesOnly: true },
        participants: [{ name: 'Майстер', specialization: 'Маляр' }], priceChanges: [],
      } });
      if (url.pathname === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
      return route.fulfill({ json: [] });
    });
    await page.goto('/account/appointments/own');
    const info = page.locator('section[aria-labelledby="customer-info-heading"]');
    await expect(info).toContainText('Тестовий власник');
    await expect(info.getByRole('link', { name: '+380000000000' })).toHaveAttribute('href', 'tel:+380000000000');
    await expect(info).toContainText('AA 1234 BB');
    await expect(info).toContainText('1HGCM82633A123456');
    await expect(info).not.toContainText('Редагувати');
    const plan = page.locator('section[aria-labelledby="customer-plan-heading"]');
    await expect(plan.locator('dt')).toHaveText(['Плановий початок', 'Орієнтовне завершення', 'Фактичний початок', 'Узгоджена вартість']);
    await expect(plan).toContainText('03.01.2099');
    await expect(page.locator('section[aria-labelledby="customer-workers-heading"]')).toContainText('Маляр');
    const history = page.locator('section[aria-labelledby="customer-history-heading"]');
    await expect(history).toContainText('Очікує огляду → Заплановано');
    await expect(history).not.toContainText('Приватний адміністратор');
    await expect(history).not.toContainText('Приватна причина');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    for (const section of await page.locator('section.profile-panel').all()) expect(await section.evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true);
  });
}
