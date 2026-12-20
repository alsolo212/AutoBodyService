import { expect, test } from '@playwright/test';

for (const { width, initial } of [{ width: 320, initial: 'Paused' }, { width: 1280, initial: 'InProgress' }]) {
  test(`terminate repair from ${initial} at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    let state = initial; let terminated = false; let version = 41; let requestBody: Record<string, unknown> | null = null;
    const details = () => ({ id: 'order-1', make: 'Тест', model: 'Авто', customerName: 'Клієнт', customerPhone: '+380000000000', vin: null, registrationNumber: 'TEST-1', problemDescription: 'Опис', inspectionStartUtc: '2099-01-01T10:00:00Z', inspectionStartLocal: '2099-01-01T12:00:00+02:00', status: state, version, repairTerminated: terminated,
      repairPlan: { agreedPriceExact: terminated ? '3000' : '12000', currency: 'UAH', plannedStartUtc: '2099-12-10T22:00:00Z', estimatedFinishUtc: '2099-12-17T22:00:00Z', calendarDatesOnly: true },
      activePause: state === 'Paused' ? { id: 'pause-1', reason: 'Деталь', durationDays: 2, workplaceReleased: false, startedOn: '2099-12-18', expectedReturn: '2099-12-20', remainingWorkDays: 2 } : null,
      history: [], participants: [], manualContacts: [], assignments: [], paymentConfirmation: null });
    await page.route('**/api/**', route => {
      const request = route.request(), path = new URL(request.url()).pathname;
      if (path === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false } });
      if (path === '/api/auth/antiforgery') return route.fulfill({ status: 204 });
      if (path === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
      if (path === '/api/appointments/order-1') return route.fulfill({ json: details() });
      if (path === '/api/admin/appointments/order-1/terminate') {
        requestBody = request.postDataJSON(); state = 'AwaitingPayment'; terminated = true; version++;
        return route.fulfill({ status: 204 });
      }
      return route.fulfill({ json: [] });
    });
    await page.goto('/admin/appointments/order-1');
    await page.getByLabel('Дії із замовленням').click();
    await page.getByRole('button', { name: 'Скасувати', exact: true }).click();
    const dialog = page.getByRole('dialog', { name: 'Скасувати замовлення?' });
    await expect(dialog.getByText('Скасувати без оплати')).toBeVisible();
    await dialog.getByLabel('Припинити ремонт з оплатою виконаних робіт').check();
    await expect(dialog.getByText('Частину робіт виконано', { exact: false })).toBeVisible();
    await dialog.getByLabel('Погоджена вартість виконаних робіт').fill('3000');
    await dialog.getByLabel('Причина (внутрішній коментар)').fill('Умови узгоджено');
    await dialog.getByRole('button', { name: 'Підтвердити', exact: true }).click();
    await expect(dialog.getByRole('alert')).toContainText('автомобіль прибрано');
    await dialog.getByLabel('Автомобіль прибрано з робочого місця').check();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: `/tmp/autobody-termination-${width}.png`, fullPage: true });
    await dialog.getByRole('button', { name: 'Підтвердити', exact: true }).click();
    await expect(page.getByText('Ремонт припинено', { exact: true }).first()).toBeVisible();
    await expect(page.getByText('Очікує оплати', { exact: true }).first()).toBeVisible();
    expect(requestBody).toMatchObject({ version: 41, price: 3000, reason: 'Умови узгоджено', workplaceReleased: true });
  });
}
