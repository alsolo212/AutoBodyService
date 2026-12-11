import { expect, test } from '@playwright/test';

test('board button and drag open number entry, while numbered scheduled cards stay visible', async ({ page }) => {
  test.skip(process.env['E2E_LIVE_API'] !== '1', 'Requires an isolated API and PostgreSQL.');
  await page.setViewportSize({ width: 1600, height: 900 });
  await page.goto('/login');
  await page.getByLabel('Номер телефону').fill(process.env['E2E_ADMIN_PHONE']!);
  await page.getByLabel('Пароль', { exact: true }).fill(process.env['E2E_ADMIN_PASSWORD']!);
  await page.getByRole('button', { name: 'Увійти' }).click();
  await expect(page).toHaveURL(/\/admin$/);
  const ids = await page.evaluate(async () => {
    const headers = () => ({ 'Content-Type': 'application/json', RequestVerificationToken: decodeURIComponent(document.cookie.split('; ').find(c => c.startsWith('XSRF-TOKEN='))!.split('=')[1]) });
    await fetch('/api/auth/antiforgery');
    const schedule = await (await fetch('/api/admin/inspection-schedule')).json();
    const intervals = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'].map(dayOfWeek => ({ dayOfWeek, start: '09:00', end: '11:00' }));
    const preview = await fetch('/api/admin/inspection-schedule/preview', { method: 'POST', headers: headers(), body: JSON.stringify({ version: schedule.version, intervals }) });
    const confirmationToken = (await preview.json()).confirmationToken;
    const updated = await fetch('/api/admin/inspection-schedule', { method: 'PUT', headers: headers(), body: JSON.stringify({ version: schedule.version, intervals, confirmationToken }) });
    if (updated.status !== 204) throw new Error(`Schedule update failed: ${updated.status}`);
    const capacity = await fetch('/api/admin/repair-capacity', { method: 'PUT', headers: headers(), body: JSON.stringify({ workplaces: 4 }) });
    if (capacity.status !== 204) throw new Error(`Capacity update failed: ${capacity.status}`);
    const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
    const tomorrow = new Date(`${today}T12:00:00Z`); tomorrow.setUTCDate(tomorrow.getUTCDate() + 1);
    const slots = (await (await fetch(`/api/inspection-slots?date=${tomorrow.toISOString().slice(0, 10)}`)).json()).slots;
    const result: string[] = [];
    for (let i = 0; i < 3; i++) {
      const created = await fetch('/api/appointments', { method: 'POST', headers: headers(), body: JSON.stringify({ inspectionStartUtc: slots[i].startUtc, make: 'Test', model: `Plate${i}`, problemDescription: 'Test issue' }) });
      if (created.status !== 201) throw new Error(`Booking failed: ${created.status}`);
      const id = (await created.json()).id; result.push(id);
      const item = await (await fetch(`/api/appointments/${id}`)).json();
      const planned = await fetch(`/api/admin/appointments/${id}/schedule`, { method: 'POST', headers: headers(), body: JSON.stringify({ version: item.version, price: 100, start: today, durationDays: 1, inspectionPerformed: true, ...(i === 2 ? { registrationNumber: 'TEST-Ä 42' } : {}) }) });
      if (planned.status !== 204) throw new Error(`Planning failed: ${planned.status}`);
    }
    return result;
  });
  await page.goto('/admin/appointments');
  const missing = page.locator(`[data-card-id="${ids[0]}"]`);
  await expect(missing).not.toContainText('Номер:');
  await expect(page.locator(`[data-card-id="${ids[2]}"]`)).toContainText('TEST-Ä 42');
  await missing.getByRole('button', { name: 'Перевести: У роботі' }).click();
  await expect(page.getByLabel('Номер автомобіля (обов’язково)')).toBeFocused();
  await page.getByLabel('Номер автомобіля (обов’язково)').fill('TEST-01');
  await page.getByRole('button', { name: 'Перевести: У роботі' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Змінити етап' }).click();
  await expect(page.getByText('Статус замовлення оновлено.')).toBeVisible();
  await page.goto('/admin/appointments');
  const source = page.locator(`[data-card-id="${ids[1]}"] .drag-handle`);
  const target = page.locator('[data-status="InProgress"]');
  await expect(source).toBeVisible(); await expect(target).toBeVisible();
  const from = (await source.boundingBox())!, to = (await target.boundingBox())!;
  await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2); await page.mouse.down();
  await page.mouse.move(from.x + from.width / 2 + 10, from.y + from.height / 2, { steps: 3 });
  await page.mouse.move(to.x + to.width / 2, to.y + Math.min(60, to.height / 2), { steps: 12 }); await page.mouse.up();
  await expect(page).toHaveURL(new RegExp(`/admin/appointments/${ids[1]}\\?action=start`));
  await expect(page.getByLabel('Номер автомобіля (обов’язково)')).toBeFocused();
});
