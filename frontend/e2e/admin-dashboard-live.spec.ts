import { execFileSync } from 'node:child_process';
import { expect, Page, test } from '@playwright/test';

test('common dashboard reflects real orders and manual contacts for Admin and SuperAdmin', async ({ page, browser }, testInfo) => {
  test.skip(process.env['E2E_LIVE_API'] !== '1', 'Requires an isolated API and PostgreSQL.');
  test.setTimeout(90_000);
  const login = async (target: Page, phone: string, password: string) => {
    await target.goto('/login'); await target.getByLabel('Номер телефону').fill(phone); await target.getByLabel('Пароль', { exact: true }).fill(password);
    await target.getByRole('button', { name: 'Увійти' }).click(); await expect(target).toHaveURL(/\/admin$/);
  };
  await login(page, process.env['E2E_ADMIN_PHONE']!, process.env['E2E_ADMIN_PASSWORD']!);
  const ids = await page.evaluate(async () => {
    await fetch('/api/auth/antiforgery');
    const headers = () => ({ 'Content-Type': 'application/json', RequestVerificationToken: decodeURIComponent(document.cookie.split('; ').find(c => c.startsWith('XSRF-TOKEN='))!.split('=')[1]) });
    const schedule = await (await fetch('/api/admin/inspection-schedule')).json();
    const intervals = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'].map(dayOfWeek => ({ dayOfWeek, start: '09:00', end: '12:00' }));
    const preview = await fetch('/api/admin/inspection-schedule/preview', { method: 'POST', headers: headers(), body: JSON.stringify({ version: schedule.version, intervals }) });
    if (!preview.ok) throw new Error(`Preview ${preview.status}`);
    const update = await fetch('/api/admin/inspection-schedule', { method: 'PUT', headers: headers(), body: JSON.stringify({ version: schedule.version, intervals, confirmationToken: (await preview.json()).confirmationToken }) });
    if (update.status !== 204) throw new Error(`Schedule ${update.status}`);
    const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
    const tomorrow = new Date(`${today}T12:00:00Z`); tomorrow.setUTCDate(tomorrow.getUTCDate() + 1);
    const slots = (await (await fetch(`/api/inspection-slots?date=${tomorrow.toISOString().slice(0, 10)}`)).json()).slots;
    if ((await fetch('/api/admin/repair-capacity', { method: 'PUT', headers: headers(), body: JSON.stringify({ workplaces: 5 }) })).status !== 204) throw new Error('Capacity update failed');
    if (slots.length < 5) throw new Error('Expected five slots');
    const result: string[] = [];
    for (let i = 0; i < 5; i++) {
      const response = await fetch('/api/appointments', { method: 'POST', headers: headers(), body: JSON.stringify({ inspectionStartUtc: slots[i].startUtc, vin: '1HGCM82633A123456', registrationNumber: `TEST-${i}`, make: 'Тестова', model: `Dashboard${i}`, problemDescription: 'Опис для перевірки' }) });
      if (response.status !== 201) throw new Error(`Booking ${response.status}`);
      result.push((await response.json()).id);
    }
    for (let i = 1; i <= 3; i++) {
      const id = result[i]; let item = await (await fetch(`/api/appointments/${id}`)).json();
      const plan = await fetch(`/api/admin/appointments/${id}/schedule`, { method: 'POST', headers: headers(), body: JSON.stringify({ version: item.version, price: 1299, start: today, durationDays: 1, inspectionPerformed: true }) });
      if (plan.status !== 204) throw new Error(`Plan ${plan.status}`);
      for (const target of ['InProgress', 'AwaitingPayment'].slice(0, i - 1)) {
        item = await (await fetch(`/api/appointments/${id}`)).json();
        const transition = await fetch(`/api/admin/appointments/${id}/transition`, { method: 'POST', headers: headers(), body: JSON.stringify({ version: item.version, target, inspectionPerformed: true }) });
        if (transition.status !== 204) throw new Error(`Transition ${target}: ${transition.status}`);
      }
    }
    const last = await (await fetch(`/api/appointments/${result[4]}`)).json();
    const cancel = await fetch(`/api/admin/appointments/${result[4]}/cancel`, { method: 'POST', headers: headers(), body: JSON.stringify({ version: last.version, confirmed: true, reason: 'Тестова причина' }) });
    if (cancel.status !== 204) throw new Error(`Cancel ${cancel.status}`);
    return result;
  });

  let dashboardRequests = 0;
  page.on('request', request => { if (request.url().endsWith('/api/admin/dashboard') && request.method() === 'GET') dashboardRequests++; });
  await page.goto('/admin');
  await expect(page.getByRole('heading', { name: 'Робочий простір' })).toBeVisible();
  await expect(page.locator('.summary-grid strong')).toHaveText(['1', '1', '1', '1']);
  expect(dashboardRequests).toBe(1);
  const dashboard = page.getByRole('main');
  await expect(dashboard.getByRole('heading', { name: /^Огляди сьогодні/ })).toBeVisible();
  await expect(dashboard.getByRole('heading', { name: 'Останні записи' })).toBeVisible();
  await expect(dashboard.getByRole('heading', { name: 'Скасування' })).toBeVisible();
  await expect(dashboard.locator('section[aria-labelledby="cancel-title"]')).toContainText('Dashboard4');
  await expect(dashboard).not.toContainText('1 299');
  const container = process.env['PROFILE_VERIFY_CONTAINER'] ?? '';
  if (!/^autobody-ui-verify-[a-f0-9]+$/.test(container)) throw new Error('Expected the disposable E2E database container');
  const label = execFileSync('docker', ['inspect', '-f', '{{ index .Config.Labels "autobody.auth-e2e.disposable" }}', container], { encoding: 'utf8' }).trim();
  if (label !== 'true' || !/^[a-f0-9-]{36}$/i.test(ids[0])) throw new Error('Expected disposable database and appointment ID');
  const contactState = () => JSON.parse(execFileSync('docker', ['exec', container, 'psql', '-U', 'auth_test', '-d', 'auth_test', '-v', 'ON_ERROR_STOP=1', '-At', '-c',
    `SELECT json_build_object('unread', (SELECT count(*) FROM "Notifications" WHERE "AppointmentId" = '${ids[0]}' AND "Type" = 'AdminAppointmentCreated' AND "ReadAtUtc" IS NULL), 'contacts', (SELECT count(*) FROM "ManualContactEvents" WHERE "AppointmentId" = '${ids[0]}' AND "Reason" = 0))`], { encoding: 'utf8' }));
  expect(contactState()).toEqual({ unread: 1, contacts: 0 });
  const task = dashboard.locator('.contact-entry').filter({ hasText: 'Dashboard0' }).filter({ hasText: 'Нова заявка' });
  await expect(task).toBeVisible();
  await task.getByRole('button').focus(); await page.keyboard.press('Enter');
  const contactDialog = page.getByRole('dialog', { name: 'Зв’язатися з клієнтом' });
  await expect(contactDialog).toContainText('Dashboard0');
  await expect(contactDialog.getByRole('link', { name: process.env['E2E_ADMIN_PHONE']! })).toBeVisible();
  await contactDialog.getByRole('button', { name: 'Закрити' }).click();
  expect(contactState()).toEqual({ unread: 1, contacts: 0 });
  await task.getByRole('button').click();
  const refresh = page.waitForResponse(response => response.url().endsWith('/api/admin/dashboard') && response.request().method() === 'GET');
  await contactDialog.getByRole('button', { name: 'Позначити, що зв’язалися' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Ручний контакт відмічено' })).toBeVisible();
  expect((await refresh).status()).toBe(200);
  await expect(page.getByRole('heading', { name: 'Зв’язок із клієнтами' })).toBeVisible();
  await expect(task).toHaveCount(0);
  expect(contactState()).toEqual({ unread: 1, contacts: 1 });
  expect(dashboardRequests).toBe(2);
  const details = await page.evaluate(async id => (await (await fetch(`/api/appointments/${id}`)).json()).manualContacts, ids[0]);
  expect(details.some((event: { reason: string; actorName: string; recordedAtUtc: string }) => event.reason === 'NewAppointment' && event.actorName === 'E2E test' && !!event.recordedAtUtc)).toBe(true);
  for (const [path, label] of [['assignments', 'Розподіл робіт'], ['employees', 'Працівники'], ['prices', 'Налаштування майстерні']]) {
    await page.goto('/admin'); await expect(page.getByRole('heading', { name: 'Робочий простір' })).toBeVisible();
    const beforePlaceholder = dashboardRequests;
    await page.locator('aside.sidebar').getByRole('link', { name: path === 'prices' ? 'Налаштування' : label, exact: true }).click();
    await expect(page).toHaveURL(new RegExp(`/admin/${path}$`));
    if (path === 'employees') await expect(page.getByRole('heading', { name: 'Список працівників' })).toBeVisible();
    else if (path === 'assignments') await expect(page.getByRole('heading', { name: 'Усі замовлення в роботі' })).toBeVisible();
    else { await page.getByRole('button', { name: 'Послуги та ціни' }).click(); await expect(page.getByRole('heading', { name: 'Список послуг' })).toBeVisible(); await expect(page.getByLabel('Назва послуги (українською)', { exact: true })).toBeVisible(); }
    await expect(page.getByText('Перейти до вмісту')).toHaveAttribute('href', `/admin/${path}#workspace-main`);
    expect(dashboardRequests).toBe(beforePlaceholder);
  }
  await page.goto('/admin');
  await page.locator('aside.sidebar').getByRole('link', { name: 'Замовлення', exact: true }).click(); await expect(page).toHaveURL(/\/admin\/appointments$/);
  await page.goto('/admin');
  await page.getByRole('link', { name: /Календар оглядів/ }).first().click(); await expect(page).toHaveURL(/\/admin\/inspection-calendar$/);

  const userContext = await browser.newContext({ ignoreHTTPSErrors: true });
  try {
    const user = await userContext.newPage(); await user.goto('/register');
    await user.getByLabel('Ім’я').fill('Тестовий адміністратор'); await user.getByLabel('Номер телефону').fill('0000000098');
    await user.getByLabel('Пароль', { exact: true }).fill('Example-password-123!'); await user.getByLabel('Повторіть пароль').fill('Example-password-123!');
    await user.getByRole('button', { name: 'Зареєструватися' }).click(); await expect(user).toHaveURL(/\/account\/appointments$/);
    expect(await user.evaluate(async () => (await fetch('/api/admin/dashboard')).status)).toBe(403);
    await user.goto('/admin'); await expect(user).toHaveURL(/\/account\/appointments$/);
  } finally { await userContext.close(); }

  const sql = `INSERT INTO "AspNetUserRoles" ("UserId", "RoleId") SELECT "Id", 'role-admin' FROM "AspNetUsers" WHERE "PhoneNormalized" = '+380000000098'`;
  const promoted = execFileSync('docker', ['exec', container, 'psql', '-U', 'auth_test', '-d', 'auth_test', '-v', 'ON_ERROR_STOP=1', '-c', sql], { encoding: 'utf8' });
  expect(promoted).toContain('INSERT 0 1');
  const adminContext = await browser.newContext({ ignoreHTTPSErrors: true });
  try {
    const admin = await adminContext.newPage(); await login(admin, '0000000098', 'Example-password-123!');
    await expect(admin.locator('.summary-grid strong')).toHaveText(['1', '1', '1', '1']);
    const response = await admin.evaluate(async () => { const r = await fetch('/api/admin/dashboard'); return { status: r.status, body: await r.text() }; });
    expect(response.status).toBe(200); expect(response.body).not.toMatch(/agreedPrice|revenue|expenses|password|audit/i);
    await expect(admin.getByRole('main')).not.toContainText('1 299');
    await admin.setViewportSize({ width: 768, height: 900 }); expect(await admin.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await admin.setViewportSize({ width: 320, height: 800 }); expect(await admin.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await admin.screenshot({ path: testInfo.outputPath('dashboard-mobile.png'), fullPage: true });
  } finally { await adminContext.close(); }
});
