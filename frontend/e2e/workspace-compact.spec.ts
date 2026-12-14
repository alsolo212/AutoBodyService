import { expect, test } from '@playwright/test';

for (const { name, width } of [{ name: 'desktop', width: 1440 }, { name: 'medium', width: 900 }, { name: 'phone', width: 320 }]) {
  test(`workspace navigation and capacity fit on ${name}`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.route('**/api/**', route => {
      const path = new URL(route.request().url()).pathname;
      if (path === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false } });
      if (path === '/api/admin/dashboard') return route.fulfill({ json: { counts: { awaitingInspection: 0, scheduled: 0, inProgress: 1, awaitingPayment: 0 }, upcomingInspections: [], newAppointments: [], cancellations: [], contactTasks: [] } });
      if (path === '/api/admin/repair-capacity') return route.fulfill({ json: { workplaces: 10, inProgress: 1, days: [] } });
      if (path === '/api/admin/repair-planning') return route.fulfill({ json: { conflicts: [], earlyOpportunity: null } });
      return route.fulfill({ json: [] });
    });
    await page.goto('/admin');
    const heading = page.getByRole('heading', { name: 'Робочий простір', exact: true });
    const capacity = page.locator('.capacity-card');
    await expect(capacity).toContainText('Зайнято 1 із 10');
    await expect(capacity).toContainText('Вільних місць: 9');
    await expect(capacity.getByRole('link', { name: 'Робочі місця' })).toHaveAttribute('href', '/admin/prices?tab=workplaces');
    await expect(page.getByRole('navigation', { name: 'Швидкі переходи' }).getByRole('link', { name: 'Налаштування майстерні' })).toHaveAttribute('href', '/admin/prices');
    const titleBox = (await heading.boundingBox())!; const indicatorBox = (await capacity.boundingBox())!;
    if (width > 700) expect(indicatorBox.x).toBeGreaterThan(titleBox.x + titleBox.width);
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
