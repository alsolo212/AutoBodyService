import { expect, test } from '@playwright/test';

test('combined working column keeps pagination, exact filters and safe pause actions', async ({ page }) => {
  test.skip(process.env['E2E_LIVE_API'] !== '1', 'Requires an isolated API and PostgreSQL.');
  test.setTimeout(90_000);
  await page.setViewportSize({ width: 1600, height: 900 });
  await page.goto('/login');
  await page.getByLabel('Номер телефону').fill(process.env['E2E_ADMIN_PHONE']!);
  await page.getByLabel('Пароль', { exact: true }).fill(process.env['E2E_ADMIN_PASSWORD']!);
  await page.getByRole('button', { name: 'Увійти' }).click(); await expect(page).toHaveURL(/\/admin$/);
  const ids = await page.evaluate(async () => {
    await fetch('/api/auth/antiforgery');
    const token = decodeURIComponent(document.cookie.split('; ').find(c => c.startsWith('XSRF-TOKEN='))!.split('=')[1]);
    const headers = { 'Content-Type': 'application/json', RequestVerificationToken: token };
    const checked = async (response: Response, status: number) => { if (response.status !== status) throw new Error(`${response.url}: ${response.status}`); return response; };
    const schedule = await (await checked(await fetch('/api/admin/inspection-schedule'), 200)).json();
    const intervals = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'].map(dayOfWeek => ({ dayOfWeek, start: '09:00', end: '13:30' }));
    const preview = await (await checked(await fetch('/api/admin/inspection-schedule/preview', { method: 'POST', headers, body: JSON.stringify({ version: schedule.version, intervals }) }), 200)).json();
    await checked(await fetch('/api/admin/inspection-schedule', { method: 'PUT', headers, body: JSON.stringify({ version: schedule.version, intervals, confirmationToken: preview.confirmationToken }) }), 204);
    await checked(await fetch('/api/admin/repair-capacity', { method: 'PUT', headers, body: JSON.stringify({ workplaces: 20 }) }), 204);
    const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
    const tomorrow = new Date(`${today}T12:00:00Z`); tomorrow.setUTCDate(tomorrow.getUTCDate() + 1);
    const returnDate = new Date(`${today}T12:00:00Z`); returnDate.setUTCDate(returnDate.getUTCDate() + 3);
    const slots = (await (await checked(await fetch(`/api/inspection-slots?date=${tomorrow.toISOString().slice(0, 10)}`), 200)).json()).slots;
    if (slots.length < 8) throw new Error('Eight slots required');
    const result: string[] = [];
    for (let i = 0; i < 8; i++) {
      const created = await (await checked(await fetch('/api/appointments', { method: 'POST', headers, body: JSON.stringify({ inspectionStartUtc: slots[i].startUtc, make: 'Test', model: `Mixed${i}`, problemDescription: 'Test issue' }) }), 201)).json();
      const id = created.id as string; result.push(id);
      const details = async () => (await (await checked(await fetch(`/api/appointments/${id}`), 200)).json());
      let item = await details();
      await checked(await fetch(`/api/admin/appointments/${id}/schedule`, { method: 'POST', headers, body: JSON.stringify({ version: item.version, price: 100, start: today, durationDays: 1, inspectionPerformed: true }) }), 204);
      item = await details();
      await checked(await fetch(`/api/admin/appointments/${id}/transition`, { method: 'POST', headers, body: JSON.stringify({ version: item.version, target: 'InProgress', registrationNumber: `TEST-${i}` }) }), 204);
      if (i % 2 === 1) {
        item = await details();
        await checked(await fetch(`/api/admin/appointments/${id}/pause`, { method: 'POST', headers, body: JSON.stringify({ version: item.version, reason: 'Очікуємо деталі', expectedReturn: returnDate.toISOString().slice(0, 10), remainingWorkDays: 1, workplaceReleased: true }) }), 204);
        if (i === 1) {
          item = await details();
          await checked(await fetch(`/api/admin/appointments/${id}/registration-number`, { method: 'PUT', headers, body: JSON.stringify({ version: item.version, registrationNumber: null }) }), 204);
        }
      }
    }
    return result;
  });
  await page.goto('/admin/appointments');
  await page.getByRole('button', { name: 'Додаткові фільтри' }).click();
  await page.getByLabel('На сторінці').selectOption({ label: '5' });
  await page.getByRole('button', { name: 'Застосувати' }).click();
  await page.getByRole('button', { name: 'Додаткові фільтри' }).click();
  const column = page.locator('section').filter({ has: page.locator('#column-InProgress') });
  await expect(page.locator('#column-Paused')).toHaveCount(0);
  await expect(column.locator('.column-header span')).toHaveText('8 / 20');
  await expect(column.locator('.card')).toHaveCount(5);
  const first = await column.locator('.card').evaluateAll(cards => cards.map(card => card.getAttribute('data-card-id')));
  const paused = column.locator(`[data-card-id="${ids[1]}"]`);
  await expect(paused).toContainText('Призупинено'); await expect(paused).toHaveCSS('background-color', 'rgb(255, 245, 206)');
  await expect(paused.locator('.registration')).toHaveCount(0);
  await expect(paused).not.toContainText('Огляд:'); await expect(paused.locator('.plan')).toContainText(/\d{2}\.\d{2}\.\d{4}/);
  await expect(paused.getByRole('button', { name: 'Відновити роботу' })).toBeVisible();
  await expect(paused.getByRole('button', { name: /Очікує оплати/ })).toHaveCount(0);
  await expect(paused.locator('.drag-handle')).toHaveCount(1);
  const denied = await page.evaluate(async id => {
    await fetch('/api/auth/antiforgery'); const token = decodeURIComponent(document.cookie.split('; ').find(c => c.startsWith('XSRF-TOKEN='))!.split('=')[1]);
    const item = await (await fetch(`/api/appointments/${id}`)).json();
    const response = await fetch(`/api/admin/appointments/${id}/transition`, { method: 'POST', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify({ version: item.version, target: 'AwaitingPayment' }) });
    return { status: response.status, detail: await (await fetch(`/api/appointments/${id}`)).json() };
  }, ids[1]);
  expect(denied.status).toBe(409); expect(denied.detail.status).toBe('Paused'); expect(denied.detail.activePause.reason).toBe('Очікуємо деталі');
  await paused.locator('.drag-handle').scrollIntoViewIfNeeded();
  const from = (await paused.locator('.drag-handle').boundingBox())!;
  await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2); await page.mouse.down();
  await page.mouse.move(from.x + from.width / 2 - 35, from.y + from.height / 2 + 45, { steps: 10 }); await page.mouse.up();
  await expect(page).toHaveURL(new RegExp(`/admin/appointments/${ids[1]}[?]action=resume`));
  await page.goBack(); await expect(page.locator(`[data-card-id="${ids[1]}"]`)).toContainText('Призупинено');
  await page.getByRole('button', { name: 'Наступна сторінка: У роботі' }).click();
  await expect(column.locator('.card')).toHaveCount(3);
  const second = await column.locator('.card').evaluateAll(cards => cards.map(card => card.getAttribute('data-card-id')));
  expect(new Set([...first, ...second])).toEqual(new Set(ids));
  await column.locator('.card').first().getByRole('link').click();
  await expect(page).toHaveURL(/\/admin\/appointments\/[^/?]+$/); await page.goBack();
  await expect(page.locator('section').filter({ has: page.locator('#column-InProgress') }).getByText('Стор. 2 / 2')).toBeVisible();
  await page.getByRole('button', { name: 'Додаткові фільтри' }).click();
  await page.getByLabel('Статус', { exact: true }).selectOption('Paused'); await page.getByRole('button', { name: 'Застосувати' }).click();
  await expect(column.locator('.column-header span')).toHaveText('4 / 20'); await expect(column.locator('.card')).toHaveCount(4);
  await page.locator(`[data-card-id="${ids[1]}"]`).getByRole('button', { name: 'Відновити роботу' }).focus(); await page.keyboard.press('Enter');
  await expect(page).toHaveURL(new RegExp(`/admin/appointments/${ids[1]}[?]action=resume`));
  await page.goBack(); await expect(page.getByLabel('Статус', { exact: true })).toHaveValue('Paused');
  await page.getByLabel('Статус', { exact: true }).selectOption('InProgress'); await page.getByRole('button', { name: 'Застосувати' }).click();
  await expect(column.locator('.column-header span')).toHaveText('4 / 20');
  await expect(column.locator('.paused-label')).toHaveCount(0);
  await page.getByLabel('Статус', { exact: true }).selectOption(''); await page.getByRole('button', { name: 'Застосувати' }).click();
  await page.getByRole('button', { name: 'Додаткові фільтри' }).click();
  await expect(column.locator('.column-header span')).toHaveText('8 / 20');
  await expect(column.locator('.card')).toHaveCount(5);
  await page.screenshot({ path: '/tmp/autobody-working-board-desktop.png', fullPage: true });
  await page.setViewportSize({ width: 320, height: 800 });
  await expect(page.getByRole('navigation', { name: 'Перейти до статусу' }).getByRole('button', { name: 'У роботі' })).toBeVisible();
  await expect(page.locator(`[data-card-id="${ids[1]}"]`)).toContainText('Призупинено');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await page.screenshot({ path: '/tmp/autobody-working-board-mobile.png', fullPage: true });
});
