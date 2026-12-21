import { expect, Page, test } from '@playwright/test';

async function setup(page: Page) {
  const plan = { agreedPriceExact: '5000', currency: 'UAH', plannedStartUtc: '2099-01-02T22:00:00Z', estimatedFinishUtc: '2099-01-10T22:00:00Z', calendarDatesOnly: true };
  const item = { make: 'BMW', model: 'X5M', registrationNumber: 'AA 1234 BB', maskedVin: '*************4352', inspectionStartUtc: '2099-01-01T10:00:00Z', pauseExpectedReturn: null, repairPlan: null };
  await page.route('**/api/**', route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['User'], mustChangePassword: false } });
    if (url.pathname === '/api/appointments/my') return route.fulfill({ json: [
      { ...item, id: 'one', status: 'AwaitingInspection' },
      { ...item, id: 'two', make: 'BYD', model: 'Seal EV', status: 'InProgress', repairPlan: plan },
      { ...item, id: 'three', make: 'ДужеДовгаНазваАвтомобіляДляПеревіркиПеренесення', model: 'Модель', registrationNumber: 'FOREIGN-LONG-REGISTRATION-NUMBER', status: 'Paused', repairPlan: plan, pauseExpectedReturn: '2099-01-15' },
      { ...item, id: 'four', status: 'Cancelled', registrationNumber: null },
    ] });
    if (url.pathname === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
    if (url.pathname === '/api/public/contacts') return route.fulfill({ json: { phone: '+380000000000', address: null, workingHours: null } });
    return route.fulfill({ json: [] });
  });
  await page.goto('/account/appointments');
  await expect(page.locator('article.card')).toHaveCount(4);
}

for (const width of [320, 1440]) {
  test(`personal cards remain usable at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await setup(page);
    const cards = page.locator('article.card');
    await expect(cards.nth(0)).toContainText('01.01.2099');
    await expect(cards.nth(0)).toContainText('AA 1234 BB');
    await expect(cards.nth(0)).not.toContainText('4352');
    await expect(cards.nth(1)).toContainText('5 000,00');
    await expect(cards.nth(0).locator('dt')).toHaveText(['Час огляду', 'Дата огляду']);
    await expect(cards.nth(1)).not.toContainText('Час огляду');
    await expect(cards.nth(2)).toContainText('15.01.2099');
    await expect(cards.nth(3)).not.toContainText('Запланований огляд');
    await expect(cards.first().getByRole('heading').getByRole('link')).toHaveAttribute('href', '/account/appointments/one');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    for (const card of await cards.all()) {
      expect(await card.evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true);
    }
    await cards.first().locator('summary').click();
    await expect(cards.first().getByRole('link', { name: 'Переглянути' })).toHaveAttribute('href', '/account/appointments/one');
    await cards.first().getByRole('button', { name: 'Скасувати запис' }).click();
    await expect(page.getByRole('dialog')).toBeVisible();
    await page.getByRole('button', { name: 'Залишити запис' }).click();
    await cards.nth(1).locator('summary').click();
    await expect(cards.nth(1).getByRole('link', { name: 'Переглянути' })).toBeVisible();
    await expect(cards.nth(1).getByRole('button', { name: 'Скасувати запис' })).toHaveCount(0);
    await cards.nth(1).getByRole('button', { name: 'Зв’язатися з сервісом' }).click();
    const contact = page.getByRole('dialog', { name: 'Зв’язатися з сервісом' });
    await expect(contact).toBeVisible();
    await expect(contact.getByRole('link', { name: '+380000000000' })).toHaveAttribute('href', 'tel:+380000000000');
    await contact.getByRole('button', { name: 'Закрити' }).click();
    await expect(cards.nth(1).locator('summary')).toBeFocused();
    await cards.nth(1).locator('summary').click();
    await page.keyboard.press('Escape');
    await expect(cards.nth(1).locator('details.actions')).not.toHaveAttribute('open');
  });
}
