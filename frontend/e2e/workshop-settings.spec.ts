import { expect, Page, test } from '@playwright/test';

async function setup(page: Page) {
  let contacts = { phone: '+380000000001', address: 'Тестова адреса', version: 1 };
  let workplaces = 3;
  const version = 'a7aa8564-66d2-4758-bdcb-c1177381d199';
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false } });
    if (url.pathname === '/api/auth/antiforgery') return route.fulfill({ status: 204 });
    if (url.pathname === '/api/admin/repair-capacity') {
      if (route.request().method() === 'PUT') { workplaces = route.request().postDataJSON().workplaces; return route.fulfill({ status: 204 }); }
      return route.fulfill({ json: { workplaces, inProgress: 2, days: [{ date: '2026-12-01', reserved: 4 }] } });
    }
    if (url.pathname === '/api/admin/inspection-schedule') return route.fulfill({ json: { version, intervals: [{ dayOfWeek: 'Monday', start: '09:00:00', end: '10:00:00' }] } });
    if (url.pathname === '/api/admin/inspection-exceptions') return route.fulfill({ json: { version, date: url.searchParams.get('date'), exception: null } });
    if (url.pathname === '/api/inspection-slots') return route.fulfill({ json: { date: url.searchParams.get('date'), slots: [] } });
    if (url.pathname === '/api/admin/inspection-calendar') return route.fulfill({ json: [] });
    if (url.pathname === '/api/admin/dashboard') return route.fulfill({ json: { counts: { awaitingInspection: 0, scheduled: 0, inProgress: 0, awaitingPayment: 0 }, upcomingInspections: [], newAppointments: [], cancellations: [], contactTasks: [] } });
    if (url.pathname === '/api/admin/workshop-contacts') {
      if (route.request().method() === 'PUT') contacts = { ...route.request().postDataJSON(), version: contacts.version + 1 };
      return route.fulfill({ json: contacts });
    }
    if (url.pathname === '/api/public/contacts') return route.fulfill({ json: { ...contacts, workingHours: null } });
    if (url.pathname === '/api/admin/appointments') return route.fulfill({ json: { page: 1, total: 0, items: [] } });
    if (url.pathname === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
    return route.fulfill({ json: [] });
  });
}

test('workplace fields align with balanced hints and stack on a phone', async ({ page }) => {
  await setup(page);
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto('/admin/prices?tab=workplaces');
  const first = page.locator('#workplaces'); const second = page.locator('#additional-orders');
  await expect(first).toBeVisible();
  const a = (await first.boundingBox())!; const b = (await second.boundingBox())!;
  expect(Math.abs(a.y - b.y)).toBeLessThan(1);
  expect(Math.abs(a.height - b.height)).toBeLessThan(1);
  await expect(page.locator('#workplaces-hint')).toContainText('звичайного завантаження');
  await expect(page.locator('#additional-orders-hint')).toContainText('понад звичайну');
  const save = (await page.getByRole('button', { name: 'Зберегти налаштування' }).boundingBox())!;
  expect(save.y).toBeGreaterThan(b.y + b.height);
  await page.setViewportSize({ width: 320, height: 800 });
  const mobileA = (await first.boundingBox())!; const mobileB = (await second.boundingBox())!;
  expect(mobileB.y).toBeGreaterThan(mobileA.y + mobileA.height);
  expect(mobileB.x + mobileB.width).toBeLessThanOrEqual(320);
});

test('desktop menu follows page order and select supports keyboard selection', async ({ page }) => {
  await setup(page); await page.goto('/');
  const links = page.getByRole('navigation', { name: 'Основна навігація' }).getByRole('link');
  await expect(links).toHaveText(['Про нас', 'Як це працює', 'Ціни', 'Контакти']);
  await page.goto('/admin/appointments');
  await page.getByRole('button', { name: 'Додаткові фільтри' }).click();
  const select = page.locator('#filter-status');
  await select.click(); await page.keyboard.press('ArrowDown'); await page.keyboard.press('Enter');
  await expect(select).toHaveValue('AwaitingInspection');
  expect(await select.evaluate(el => getComputedStyle(el).paddingRight)).not.toBe('0px');
});

test('settings keep drafts across contexts and protect navigation and date reload', async ({ page }) => {
  await setup(page);
  await page.goto('/admin/prices');
  await page.getByLabel('Адреса майстерні').fill('Чернетка контакту');
  await page.getByRole('button', { name: 'Послуги та ціни' }).click();
  await page.getByLabel('Назва послуги (українською)', { exact: true }).fill('Чернетка послуги');
  await page.getByRole('button', { name: 'Робочі місця' }).click();
  await page.getByLabel('Кількість робочих місць').fill('5');
  await page.getByText('Показати планову зайнятість за днями').click();
  await page.getByLabel('Місяць планової зайнятості').fill('2026-12');
  await page.getByRole('button', { name: 'Показати місяць' }).click();
  await expect(page.getByLabel('Кількість робочих місць')).toHaveValue('5');
  await expect(page.getByLabel('01.12.2026: заплановано 4 із 3 місць, перевантаження')).toBeVisible();
  await page.getByRole('button', { name: 'Графік оглядів' }).click();
  await page.getByRole('button', { name: '+ Додати слот' }).click();
  await page.getByLabel('Дата для винятку').fill('2026-12-15');
  page.once('dialog', dialog => dialog.dismiss());
  await page.getByRole('button', { name: 'Завантажити налаштування дати' }).click();
  await expect(page.getByLabel('Початок слота 1')).toHaveValue('08:00');
  await page.getByRole('button', { name: 'Контакти' }).click();
  await expect(page.getByLabel('Адреса майстерні')).toHaveValue('Чернетка контакту');
  await page.getByRole('button', { name: 'Послуги та ціни' }).click();
  await expect(page.getByLabel('Назва послуги (українською)', { exact: true })).toHaveValue('Чернетка послуги');
  expect(await page.evaluate(() => !window.dispatchEvent(new Event('beforeunload', { cancelable: true })))).toBe(true);
  page.once('dialog', dialog => dialog.dismiss());
  await page.locator('aside.sidebar').getByRole('link', { name: 'Робочий простір', exact: true }).click();
  await expect(page).toHaveURL(/\/admin\/prices$/);
  await expect(page.getByLabel('Назва послуги (українською)', { exact: true })).toHaveValue('Чернетка послуги');
  page.once('dialog', dialog => dialog.accept());
  await page.locator('aside.sidebar').getByRole('link', { name: 'Робочий простір', exact: true }).click();
  await expect(page).toHaveURL(/\/admin$/);
});

test('calendar and overview link to the correct settings context', async ({ page }) => {
  await setup(page); await page.goto('/admin');
  await expect(page.locator('.capacity-card')).toContainText('2 / 3');
  await expect(page.locator('.capacity-card')).toContainText('Вільно 1');
  await page.locator('.capacity-card').getByRole('link').click();
  await expect(page.getByLabel('Кількість робочих місць')).toHaveValue('3');
  await page.goto('/admin/inspection-calendar');
  await page.getByLabel('Дата огляду').fill('2026-12-16');
  await page.getByRole('button', { name: 'Показати дату' }).click();
  await expect(page.getByRole('heading', { name: /Записи на огляд · 16 грудня 2026/ })).toBeVisible();
  await page.getByRole('link', { name: 'Графік оглядів' }).click();
  await expect(page.getByRole('heading', { name: 'Робочі дні та години' })).toBeVisible();
  await expect(page.getByLabel('Дата для винятку')).toHaveValue('2026-12-16');
});

test('inspection cards remain compact, readable and keyboard accessible at desktop and phone widths', async ({ page }) => {
  await setup(page);
  await page.route('**/api/admin/inspection-calendar?*', route => route.fulfill({ json: Array.from({ length: 6 }, (_, i) => ({
    id: `order-${i}`, make: i === 0 ? 'ДужеДовгаНазваМарки'.repeat(5) : 'Тест', model: 'Автомобіль', customerName: 'Тестовий клієнт',
    inspectionStartUtc: `2026-12-15T0${7 + i % 3}:00:00Z`, status: i === 2 ? 'Cancelled' : 'AwaitingInspection', inspectionPerformed: i === 1,
  })) }));
  for (const width of [1440, 320]) {
    await page.setViewportSize({ width, height: 1000 });
    await page.goto('/admin/inspection-calendar');
    const cards = page.locator('.appointment-card');
    await expect(cards).toHaveCount(6);
    await expect(page.locator('.appointment-count')).toHaveText('Усього записів: 6');
    await expect(cards.nth(0)).toContainText('Очікує огляду');
    await expect(cards.nth(1)).toContainText('Оглянуто');
    await expect(cards.nth(2)).toContainText('Скасовано');
    await expect(cards.first()).toHaveAttribute('href', '/admin/appointments/order-0');
    await cards.first().focus(); await expect(cards.first()).toBeFocused();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true);
    expect(await cards.first().evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true);
    expect(await cards.first().evaluate(el => getComputedStyle(el).fontFamily)).toBe(await page.locator('body').evaluate(el => getComputedStyle(el).fontFamily));
    await page.screenshot({ path: `/tmp/autobody-inspection-calendar-${width}.png`, fullPage: true });
  }
});

test('date settings appear beside the selector and show loading errors', async ({ page }) => {
  await setup(page);
  const version = 'a7aa8564-66d2-4758-bdcb-c1177381d199';
  await page.route('**/api/admin/inspection-exceptions?*', route => {
    const date = new URL(route.request().url()).searchParams.get('date');
    if (date === '2026-12-17') return route.fulfill({ status: 503 });
    return route.fulfill({ json: { version, date, exception: date === '2026-12-16' ? { mode: 'Closed', reason: 'Вихідний', intervals: [], slots: [] } : null } });
  });
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.goto('/admin/prices?tab=schedule&date=2026-12-15');
  await expect(page.getByRole('heading', { name: 'Виняток для дати' })).toBeInViewport();
  await expect(page.getByRole('link', { name: 'календарі оглядів' })).toHaveAttribute('href', '/admin/inspection-calendar');
  await page.getByLabel('Дата для винятку').fill('2026-12-16');
  await expect(page.getByRole('status').filter({ hasText: 'Щоб переглянути іншу дату' })).toBeVisible();
  await page.getByRole('button', { name: 'Завантажити налаштування дати' }).click();
  await expect(page.getByRole('heading', { name: 'Налаштування на 2026-12-16' })).toBeInViewport();
  await expect(page.getByLabel('Правило дня')).toHaveValue('Closed');
  await expect(page.getByLabel('Причина (необов’язково)')).toHaveValue('Вихідний');
  await page.getByLabel('Дата для винятку').fill('2026-12-17');
  await page.getByRole('button', { name: 'Завантажити налаштування дати' }).click();
  await expect(page.getByRole('alert')).toContainText('Не вдалося завантажити');
  await expect(page.getByLabel('Правило дня')).toHaveCount(0);
});

test('navigation waits until a workplace save has completed', async ({ page }) => {
  await setup(page);
  let release!: () => void;
  const held = new Promise<void>(resolve => { release = resolve; });
  await page.route('**/api/admin/repair-capacity', async route => {
    if (route.request().method() !== 'PUT') return route.fallback();
    await held; return route.fulfill({ status: 204 });
  });
  await page.goto('/admin/prices?tab=workplaces');
  await page.getByLabel('Кількість робочих місць').fill('5');
  const request = page.waitForRequest(r => r.url().endsWith('/api/admin/repair-capacity') && r.method() === 'PUT');
  await page.getByRole('button', { name: 'Зберегти налаштування' }).click(); await request;
  await expect(page.getByRole('button', { name: 'Графік оглядів' })).toBeDisabled();
  await page.locator('aside.sidebar').getByRole('link', { name: 'Робочий простір', exact: true }).click();
  await expect(page.getByRole('alert')).toContainText('Зачекайте завершення збереження');
  await expect(page).toHaveURL(/\/admin\/prices\?tab=workplaces$/);
  release();
  await expect(page.getByText('Налаштування робочих місць збережено.')).toBeVisible();
});

test('settings contexts fit on a phone and remain keyboard accessible', async ({ page }, testInfo) => {
  await setup(page); await page.setViewportSize({ width: 320, height: 740 });
  await page.goto('/admin/prices?tab=workplaces');
  await expect(page.getByRole('heading', { name: 'Робочі місця і завантаження' })).toBeVisible();
  await page.screenshot({ path: testInfo.outputPath('workplaces-phone.png'), fullPage: true });
  for (const name of ['Контакти', 'Послуги та ціни', 'Робочі місця', 'Графік оглядів']) {
    const button = page.getByRole('button', { name, exact: true });
    await button.focus(); await page.keyboard.press('Enter');
    await expect(button).toHaveAttribute('aria-pressed', 'true');
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  }
  await expect(page.getByRole('heading', { name: 'Робочі дні та години' })).toBeVisible();
});

test('workplace capacity and calendar remain usable across screen sizes', async ({ page }) => {
  await setup(page);
  await page.route('**/api/admin/repair-capacity?*', route => {
    const month = new URL(route.request().url()).searchParams.get('date')!.slice(0, 7);
    const total = month === '2028-02' ? 29 : 31;
    const days = Array.from({ length: total }, (_, i) => ({ date: `${month}-${String(i + 1).padStart(2, '0')}`, reserved: i === 0 ? 0 : i === 1 ? 3 : i === 2 ? 4 : 1 }));
    return route.fulfill({ json: { workplaces: 3, inProgress: 2, days } });
  });
  for (const width of [1440, 768, 320]) {
    await page.setViewportSize({ width, height: 900 }); await page.goto('/admin/prices?tab=workplaces');
    const actual = page.locator('.actual-capacity'); const settings = page.locator('.capacity-form'); const plan = page.locator('.planned-capacity');
    await expect(actual).toContainText('Зайнято 2 із 3');
    await expect(page.getByLabel('Кількість робочих місць')).toHaveValue('3');
    expect((await settings.boundingBox())!.y).toBeLessThan((await plan.boundingBox())!.y);
    await expect(plan).not.toHaveAttribute('open', '');
    await plan.locator('summary').focus(); await page.keyboard.press('Enter'); await expect(plan).toHaveAttribute('open', '');
    await page.getByLabel('Місяць планової зайнятості').fill('2026-12');
    await page.getByRole('button', { name: 'Показати місяць' }).click();
    await expect(page.locator('.calendar-day')).toHaveCount(31);
    await expect(page.getByLabel('03.12.2026: заплановано 4 із 3 місць, перевантаження')).toBeVisible();
    await expect(page.getByLabel('02.12.2026: заплановано 3 із 3 місць')).not.toHaveClass(/overloaded/);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: `/tmp/autobody-capacity-${width}.png`, fullPage: true });
    await page.getByLabel('Місяць планової зайнятості').fill('2028-02');
    await page.getByRole('button', { name: 'Показати місяць' }).click();
    await expect(page.locator('.calendar-day')).toHaveCount(29);
    await expect(page.getByLabel('29.02.2028: заплановано 1 із 3 місць')).toBeVisible();
  }
});

test.describe('phone layout', () => {
  test.use({ viewport: { width: 320, height: 740 }, isMobile: true, hasTouch: true });
  test('mobile menu order and saved contacts appear on the home and booking success screens', async ({ page }) => {
    await setup(page); await page.goto('/');
    await page.getByRole('button', { name: 'Відкрити меню' }).click();
    const menu = page.getByRole('navigation', { name: 'Мобільна навігація' });
    await expect(menu.getByRole('link').filter({ hasText: /^(Про нас|Як це працює|Ціни|Контакти)$/ })).toHaveText(['Про нас', 'Як це працює', 'Ціни', 'Контакти']);
    await page.goto('/admin/prices');
    await expect(page.getByRole('heading', { name: 'Налаштування', exact: true })).toBeVisible();
    await page.getByLabel('Телефон майстерні').fill('+380000000002');
    await page.getByLabel('Адреса майстерні').fill('Нова тестова адреса');
    await page.getByRole('button', { name: 'Зберегти контакти' }).click();
    await expect(page.getByRole('status').filter({ hasText: 'Контакти збережено' })).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.goto('/'); await expect(page.locator('#contacts a[href="tel:+380000000002"]')).toHaveText('+380 00 000 00 02'); await expect(page.locator('#contacts')).toContainText('Нова тестова адреса');
    await page.goto('/account/book/success'); await expect(page.locator('main')).toContainText('+380000000002'); await expect(page.locator('main')).toContainText('Нова тестова адреса');
    await page.goto('/admin/appointments');
    await page.getByRole('button', { name: 'Додаткові фільтри' }).click();
    const select = page.locator('#filter-status'); await expect(select).toBeVisible();
    await select.selectOption('Scheduled'); await expect(select).toHaveValue('Scheduled');
    expect(await select.evaluate(el => el.getBoundingClientRect().height)).toBeGreaterThanOrEqual(44);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  });
});
