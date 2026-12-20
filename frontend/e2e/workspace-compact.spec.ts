import { expect, test } from '@playwright/test';

const events = [
  { id: 'order-1', customerName: 'Клієнт А', make: 'Тест', model: 'Авто', status: 'AwaitingInspection', inspectionStartUtc: '2026-07-01T09:00:00Z', occurredAtUtc: '2026-07-01T07:00:00Z' },
  { id: 'order-2', customerName: 'Клієнт Б', make: 'Приклад', model: 'Седан', status: 'Scheduled', inspectionStartUtc: '2026-07-01T11:00:00Z', occurredAtUtc: '2026-06-30T07:00:00Z' },
];

for (const { name, width } of [{ name: 'desktop', width: 1440 }, { name: 'medium', width: 900 }, { name: 'phone', width: 320 }]) {
  test(`workspace navigation and capacity fit on ${name}`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.route('**/api/**', route => {
      const path = new URL(route.request().url()).pathname;
      if (path === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false } });
      if (path === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
      if (path === '/api/admin/dashboard') return route.fulfill({ json: { counts: { awaitingInspection: 8, scheduled: 0, inProgress: 1, awaitingPayment: 0 }, upcomingInspections: [], newAppointments: events, cancellations: [events[0]], contactTasks: [{ appointmentId: 'order-1', customerName: 'Клієнт А', make: 'Тест', model: 'Авто', reason: 'NewAppointment', triggeredAtUtc: null }, { appointmentId: 'order-2', customerName: 'Клієнт Б', make: 'Приклад', model: 'Седан', reason: 'Agreement', triggeredAtUtc: null }] } });
      if (path === '/api/inspection-slots') return route.fulfill({ json: { slots: [{ startUtc: '2026-07-01T08:00:00Z', endUtc: '2026-07-01T08:30:00Z' }] } });
      if (path === '/api/admin/inspection-calendar') return route.fulfill({ json: [events[0]] });
      if (path === '/api/admin/repair-capacity') return route.fulfill({ json: { workplaces: 10, inProgress: 1, days: [] } });
      if (path === '/api/admin/repair-planning') return route.fulfill({ json: { conflicts: [], earlyOpportunity: null, overdue: [], pauseOffers: [], pauseBufferDays: 2 } });
      return route.fulfill({ json: [] });
    });
    await page.goto('/admin');
    const heading = page.getByRole('heading', { name: 'Робочий простір', exact: true });
    const capacity = page.locator('.capacity-card');
    await expect(capacity).toContainText('Робочі місця:');
    await expect(capacity).toContainText('1 / 10 · Вільно 9');
    await expect(capacity.getByRole('link', { name: 'Робочі місця' })).toHaveAttribute('href', '/admin/prices?tab=workplaces');
    const booking = page.locator('.booking-link');
    await expect(booking).toHaveAttribute('href', '/admin/appointments/new');
    await expect(page.locator('.quick-links')).toHaveCount(0);
    await expect(page.locator('.summary-grid strong').first()).toHaveText('8');
    await expect(page.locator('.inspection-entry')).toContainText('Тест Авто');
    await expect(page.locator('.free-slots')).toContainText('11:00');
    await expect(page.locator('.contact-entry')).toHaveCount(2);
    await expect(page.locator('.contact-entry').first().getByRole('button', { name: /Зв’язатися з клієнтом/ })).toBeVisible();
    await expect(page.locator('.event-list .event-entry')).toHaveCount(3);
    const panels = await Promise.all([
      page.locator('.dashboard-panel').nth(0).boundingBox(), page.locator('.dashboard-panel').nth(1).boundingBox(),
      page.locator('.event-list').nth(0).boundingBox(), page.locator('.event-list').nth(1).boundingBox(),
    ]);
    expect(panels.every(Boolean)).toBe(true);
    for (const [upper, lower] of [[panels[0]!, panels[2]!], [panels[1]!, panels[3]!]]) {
      expect(lower.x).toBeCloseTo(upper.x, 1);
      expect(lower.width).toBeCloseTo(upper.width, 1);
    }
    if (width <= 700) expect(panels[3]!.y).toBeGreaterThan(panels[2]!.y);
    else {
      expect(panels[2]!.width).toBeGreaterThan(panels[3]!.width);
      expect(panels[0]!.height).toBeCloseTo(panels[1]!.height, 1);
      expect(panels[2]!.height).toBeCloseTo(panels[3]!.height, 1);
    }
    await expect(page.locator('.event-list').first()).toHaveCSS('background-color', 'rgb(255, 255, 255)');
    const typography = await page.locator('app-admin-dashboard').evaluate(root => {
      const type = (element: Element) => {
        const style = getComputedStyle(element);
        return [style.fontFamily, style.fontSize, style.fontWeight, style.lineHeight, style.letterSpacing, style.color];
      };
      const headings = Array.from(root.querySelectorAll('.dashboard-panel h2, .events h2, .event-list h3, #attention-title')).map(type);
      const calendarLink = root.querySelector('.inspections-panel .section-heading a')!;
      const refresh = root.querySelector('.dashboard-panel .section-heading .retry')!;
      return { bodyFont: getComputedStyle(document.body).fontFamily, headings, calendarLink: type(calendarLink), refresh: type(refresh) };
    });
    expect(typography.headings).toHaveLength(6);
    for (const type of typography.headings) {
      expect(type[0]).toBe(typography.bodyFont);
      expect(type).toEqual(typography.headings[0]);
    }
    expect(typography.refresh.slice(0, 3)).toEqual(typography.calendarLink.slice(0, 3));
    if (width > 1200) {
      const row = page.locator('.event-entry').first();
      const nameBox = (await row.locator('a').boundingBox())!;
      const dateBox = (await row.locator('time').boundingBox())!;
      expect(Math.abs(nameBox.y - dateBox.y)).toBeLessThan(4);
      expect(dateBox.x).toBeGreaterThan(nameBox.x);
    }
    const titleBox = (await heading.boundingBox())!; const indicatorBox = (await capacity.boundingBox())!;
    if (width > 1050) {
      expect(indicatorBox.x).toBeGreaterThan(titleBox.x + titleBox.width);
      expect((await booking.boundingBox())!.x).toBeGreaterThan(indicatorBox.x + indicatorBox.width);
    }
    else expect(indicatorBox.y).toBeGreaterThan(titleBox.y + titleBox.height);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    if (width > 1200) {
      const sidebar = page.locator('aside.sidebar');
      await expect(sidebar.locator('.sidebar__intro')).toHaveCount(0);
      await expect(sidebar.getByRole('link', { name: 'Робочий простір', exact: true })).toHaveAttribute('aria-current', 'page');
      const labels = sidebar.locator('.sidebar__label');
      await expect(labels).toHaveText(['ОСНОВНЕ', 'КЕРУВАННЯ']);
      const labelStyle = await labels.first().evaluate(element => ({ size: getComputedStyle(element).fontSize, weight: getComputedStyle(element).fontWeight }));
      const linkStyle = await sidebar.locator('.sidebar__item').nth(1).evaluate(element => ({ size: getComputedStyle(element).fontSize, weight: getComputedStyle(element).fontWeight }));
      expect(labelStyle).not.toEqual(linkStyle);
      expect((await labels.nth(1).boundingBox())!.y).toBeGreaterThan((await sidebar.getByRole('link', { name: 'Календар оглядів' }).boundingBox())!.y + 30);
    } else {
      await page.getByRole('button', { name: 'Відкрити меню' }).click();
      const menu = page.getByRole('dialog', { name: 'Меню' });
      await expect(menu.getByRole('link', { name: 'Робочий простір', exact: true })).toHaveAttribute('aria-current', 'page');
      await expect(menu.getByRole('link', { name: 'Налаштування', exact: true })).toBeVisible();
      await expect(menu.locator('.admin-nav > ul:last-child a')).toHaveText(['Користувачі', 'Працівники', 'Сповіщення', 'Мій профіль', 'Налаштування']);
      await page.keyboard.press('Escape');
    }
    await page.screenshot({ path: `/tmp/autobody-workspace-${name}.png`, fullPage: true });
  });
}
