import { expect, test } from '@playwright/test';

const early = { id: 'early', customerName: 'Олександра Вишневська-Ковальчук', customerPhone: '+380000000000', make: 'Mercedes-Benz', model: 'Sprinter 319 CDI Long', start: '2027-01-20', finish: '2027-01-28', alternativeStart: '2027-01-01', alternativeFinish: '2027-01-09', version: 7 };
const temporary = { ...early, id: 'temporary', make: 'Volkswagen', model: 'Transporter', start: '2027-02-01' };

for (const width of [320, 1440]) {
  test(`attention offers and saved reserve at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.emulateMedia({ reducedMotion: 'reduce' });
    let reserve = 2; let conflict = false; let postBody: unknown;
    const overview = () => ({ conflicts: [], earlyOpportunity: conflict ? null : early, overdue: [{ ...early, id: 'overdue', finish: '2026-12-31' }],
      pauseBufferDays: reserve, pauseOffers: [{ pauseId: 'pause-1', expectedReturn: '2027-01-11', candidate: conflict ? null : temporary, bufferDays: reserve }] });
    await page.route('**/api/**', async route => {
      const request = route.request(); const path = new URL(request.url()).pathname;
      if (path === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false } });
      if (path === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
      if (path === '/api/auth/antiforgery') return route.fulfill({ status: 204 });
      if (path === '/api/admin/dashboard') return route.fulfill({ json: { counts: { awaitingInspection: 1, scheduled: 2, inProgress: 3, awaitingPayment: 0 }, upcomingInspections: [], newAppointments: [], cancellations: [], contactTasks: [] } });
      if (path === '/api/admin/inspection-calendar') return route.fulfill({ json: [] });
      if (path === '/api/inspection-slots') return route.fulfill({ json: { slots: [] } });
      if (path === '/api/admin/repair-capacity') return route.fulfill({ json: { workplaces: 2, inProgress: 1, days: [] } });
      if (path === '/api/admin/repair-planning/pause-buffer') { reserve = request.postDataJSON().days; return route.fulfill({ status: 204 }); }
      if (path === '/api/admin/repair-planning/temporary/accept-earlier') { postBody = request.postDataJSON(); conflict = true; return route.fulfill({ status: 409, json: {} }); }
      if (path === '/api/admin/repair-planning') return route.fulfill({ json: overview() });
      return route.fulfill({ json: [] });
    });
    await page.goto('/admin');
    const attention = page.locator('app-repair-attention');
    await expect(attention.locator('h3')).toHaveText(['Прострочені ремонти', 'Можна почати раніше', 'Можна виконати на час паузи']);
    const positions = await Promise.all([page.locator('.summary-grid').boundingBox(), attention.boundingBox(), page.locator('.dashboard-grid').boundingBox()]);
    expect(positions[2]!.y).toBeGreaterThan(positions[0]!.y + positions[0]!.height);
    expect(positions[1]!.y).toBeGreaterThan(positions[2]!.y + positions[2]!.height);
    await expect(page.locator('.summary-grid a')).toHaveCount(4);
    await expect(page.locator('#pause-buffer')).toHaveValue('2');
    const pauseHeader = attention.locator('.pause-heading');
    await expect(pauseHeader.locator('label')).toContainText('Запас до повернення');
    const title = await pauseHeader.locator('h3').boundingBox(), control = await pauseHeader.locator('label').boundingBox();
    expect(control!.x).toBeGreaterThan(title!.x);
    expect(Math.abs(control!.y - title!.y)).toBeLessThan(5);
    await expect(attention.locator('[aria-labelledby="early-title"]')).toContainText('01.01.2027 – 09.01.2027');
    await expect(attention.locator('[aria-labelledby="pause-title"]')).toContainText('Пропозиція: 01.01.2027 – 09.01.2027');
    await expect(attention.locator('[aria-labelledby="pause-title"]')).not.toContainText('Повернення:');
    await page.screenshot({ path: `/tmp/autobody-attention-${width}.png`, fullPage: true });
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    const buffer = page.locator('#pause-buffer');
    if (width === 1440 && await page.evaluate(() => CSS.supports('appearance', 'base-select'))) {
      const pickerStyle = await buffer.evaluate(element => {
        const style = getComputedStyle(element, '::picker(select)');
        return { maxHeight: parseFloat(style.maxHeight), overflowY: style.overflowY, fontWeight: getComputedStyle(element).fontWeight };
      });
      expect(pickerStyle.maxHeight).toBeLessThanOrEqual(256);
      expect(pickerStyle.overflowY).toBe('auto');
      expect(pickerStyle.fontWeight).toBe('400');
      await buffer.scrollIntoViewIfNeeded();
      const closedBox = await buffer.boundingBox();
      const closedIcon = await buffer.evaluate(element => {
        const icon = getComputedStyle(element, '::picker-icon');
        return { display: icon.display, width: icon.width, height: icon.height, image: icon.backgroundImage };
      });
      expect(closedIcon).toMatchObject({ display: 'block', width: '20px', height: '20px' });
      expect(closedIcon.image).toContain('data:image/svg+xml');
      await buffer.focus();
      await page.keyboard.press('Space');
      await expect(page.locator('#pause-buffer:open')).toHaveCount(1);
      const openBox = await buffer.boundingBox();
      expect(openBox).toEqual(closedBox);
      expect(await buffer.evaluate(element => getComputedStyle(element, '::picker-icon').rotate)).toBe('180deg');
      await page.keyboard.press('Home');
      await page.keyboard.press('Enter');
    } else {
      await buffer.selectOption('1');
    }
    await expect(buffer).toHaveValue('1');
    await page.reload();
    await expect(page.locator('#pause-buffer')).toHaveValue('1');
    await attention.locator('[aria-labelledby="pause-title"]').getByRole('button', { name: 'Клієнт погодився' }).click();
    await page.getByRole('dialog', { name: 'Підтвердити погоджену дату?' }).getByRole('button', { name: 'Підтвердити' }).click();
    await expect(attention.getByRole('alert')).toContainText('Зайнятість або замовлення змінилися');
    expect(postBody).toMatchObject({ version: 7, pauseId: 'pause-1', start: '2027-01-01', pauseBufferDays: 1, pauseReturn: '2027-01-11', customerAgreed: true });
    await attention.getByRole('button', { name: 'Оновити' }).first().click();
    await expect(attention.locator('#early-title')).toHaveCount(0);
    await expect(attention.locator('#pause-title')).toHaveCount(0);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  });
}
