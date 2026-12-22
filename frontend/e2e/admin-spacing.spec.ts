import { expect, test } from '@playwright/test';

const id = '00000000-0000-0000-0000-000000000001';
const firstSections: Record<string, string> = {
  '/admin': '.summary', '/admin/appointments': '.filters', '/admin/assignments': '.workspace-first-section',
  '/admin/inspection-calendar': '.calendar-panel', '/admin/employees': '.workspace-first-section',
  '/admin/prices': '.settings-tabs', '/admin/users': '.workspace-first-section', '/admin/reports': '.report-tabs',
  '/admin/notifications': '.inbox__filters', '/admin/profile': '.workspace-first-section',
  [`/admin/appointments/${id}`]: '.profile-panel', '/admin/appointments/new': '.booking-progress',
};
const pages = [
  ['/admin', 'Робочий простір'], ['/admin/appointments', 'Замовлення'],
  ['/admin/assignments', 'Розподіл робіт'], ['/admin/inspection-calendar', 'Календар оглядів'],
  ['/admin/employees', 'Працівники'], ['/admin/prices', 'Налаштування'],
  ['/admin/users', 'Користувачі'], ['/admin/reports', 'Контроль та звітність'],
  ['/admin/notifications', 'Сповіщення'], ['/admin/profile', 'Мій профіль'],
  [`/admin/appointments/${id}`, 'Тест Авто'], ['/admin/appointments/new', 'Запис для клієнта'],
] as const;

for (const { label, width, fontScale } of [
  { label: 'desktop', width: 1440, fontScale: 100 },
  { label: 'intermediate', width: 900, fontScale: 100 },
  { label: 'phone', width: 320, fontScale: 100 },
  { label: 'larger text', width: 1440, fontScale: 125 },
]) {
  test(`administrative pages align page headings below breadcrumbs: ${label}`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.route('**/api/**', route => {
      const url = new URL(route.request().url());
      if (url.pathname === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['SuperAdmin'], mustChangePassword: false } });
      if (url.pathname === '/api/profile') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000' } });
      if (url.pathname === `/api/appointments/${id}`) return route.fulfill({ json: { id, vin: null, make: 'Тест', model: 'Авто', problemDescription: 'Тест', customerName: 'Клієнт', customerPhone: '+380000000001', inspectionStartUtc: '2099-01-01T00:30:00Z', status: 'AwaitingInspection', version: 1, history: [], repairPlan: null, participants: null, assignments: null, manualContacts: [], paymentConfirmation: null } });
      if (url.pathname === '/api/admin/dashboard') return route.fulfill({ json: { counts: { awaitingInspection: 0, scheduled: 0, inProgress: 0, awaitingPayment: 0 }, upcomingInspections: [], newAppointments: [], cancellations: [], contactTasks: [] } });
      if (url.pathname === '/api/admin/appointments') return route.fulfill({ json: { page: 1, total: 0, items: [] } });
      if (url.pathname === '/api/inspection-slots/month') return route.fulfill({ json: { days: [] } });
      if (url.pathname === '/api/inspection-slots') return route.fulfill({ json: { slots: [] } });
      if (['/api/notifications', '/api/admin/inspection-calendar', '/api/admin/employees', '/api/admin/users', '/api/admin/assignments'].includes(url.pathname)) return route.fulfill({ json: [] });
      return route.fulfill({ status: 503 });
    });
    let titleStyle: string[] | undefined;
    let orderNavigation: { textTop: number; titleTop: number } | undefined;
    for (const [url, heading] of pages) {
      await page.goto(url);
      await expect(page.locator('main').getByRole('heading', { name: heading, exact: true })).toBeVisible();
      await page.addStyleTag({ content: `html { font-size: ${fontScale}%; }` });
      const measure = await page.locator('main').evaluate(main => {
        const breadcrumbs = main.querySelector('.breadcrumbs');
        const title = main.querySelector('h1.workspace-page-title');
        const intro = main.querySelector('.workspace-page-intro, .detail-heading .status');
        if (!breadcrumbs || !title || (!intro && !title.closest('app-admin-dashboard'))) return null;
        const base = parseFloat(getComputedStyle(document.documentElement).fontSize);
        const style = getComputedStyle(title);
        return {
          titleGap: title.getBoundingClientRect().top - breadcrumbs.getBoundingClientRect().bottom,
          introGap: intro ? intro.getBoundingClientRect().top - title.getBoundingClientRect().bottom : null,
          align: title.getBoundingClientRect().left - breadcrumbs.getBoundingClientRect().left,
          expectedTitleGap: base * 2.5, expectedIntroGap: base * .75,
          style: [style.fontFamily, style.fontSize, style.lineHeight, style.fontWeight, style.letterSpacing],
        };
      });
      expect(measure, `${heading}: breadcrumb, heading and description`).not.toBeNull();
      expect(measure!.titleGap, heading).toBeCloseTo(measure!.expectedTitleGap, 1);
      if (url !== '/admin') expect(measure!.introGap!, heading).toBeCloseTo(measure!.expectedIntroGap, 1);
      expect(measure!.align, heading).toBeCloseTo(0, 1);
      titleStyle ??= measure!.style;
      expect(measure!.style, heading).toEqual(titleStyle);
      await expect(page.locator('main .eyebrow')).toHaveCount(0);
      const breadcrumbs = page.getByRole('navigation', { name: 'Шлях сторінки' });
      if (url === '/admin/appointments' || url === `/admin/appointments/${id}`) {
        const positions = await page.locator('main').evaluate(main => ({
          textTop: main.querySelector<HTMLAnchorElement>('.breadcrumbs a[href="/admin"]')!.getBoundingClientRect().top,
          titleTop: main.querySelector<HTMLElement>('h1.workspace-page-title')!.getBoundingClientRect().top,
        }));
        if (url === '/admin/appointments') orderNavigation = positions;
        else {
          expect(positions.textTop).toBeCloseTo(orderNavigation!.textTop, 1);
          if (width > 320) expect(positions.titleTop).toBeCloseTo(orderNavigation!.titleTop, 1);
        }
      }
      if (url === '/admin') await expect(breadcrumbs.getByRole('link', { name: 'Панель керування' })).toHaveCount(0);
      else await expect(breadcrumbs.getByRole('link', { name: 'Панель керування' })).toHaveAttribute('href', '/admin');
      // On narrow screens the heading action wraps between the description and content.
      if (!(width <= 560 && ['/admin/assignments', '/admin/employees', '/admin/inspection-calendar', '/admin/notifications'].includes(url))) {
        const first = await page.locator('main').evaluate((main, selector) => {
          const intro = main.querySelector(selector === '.summary' ? '.workspace-heading' : '.workspace-page-intro, .detail-heading .status');
          const section = main.querySelector(selector);
          return intro && section ? { gap: section.getBoundingClientRect().top - intro.getBoundingClientRect().bottom, expected: parseFloat(getComputedStyle(document.documentElement).fontSize) * 2 } : null;
        }, firstSections[url]);
        expect(first, `${heading}: first content section`).not.toBeNull();
        expect(first!.gap, heading).toBeCloseTo(first!.expected, 1);
      }
    }
  });
}

test('account pages keep their own headings when admin styling is applied', async ({ page }) => {
  await page.route('**/api/**', route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['User'], mustChangePassword: false } });
    if (url.pathname === '/api/profile') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000' } });
    if (url.pathname === '/api/notifications') return route.fulfill({ json: [] });
    if (url.pathname === '/api/inspection-slots/month') return route.fulfill({ json: { days: [] } });
    return route.fulfill({ status: 503 });
  });
  for (const [url, eyebrow] of [
    ['/account/profile', 'ОСОБИСТИЙ КАБІНЕТ'],
    ['/account/notifications', 'ОСОБИСТІ СПОВІЩЕННЯ'],
    ['/account/book', 'ОСОБИСТИЙ КАБІНЕТ'],
  ]) {
    await page.goto(url);
    await expect(page.locator('main .eyebrow')).toHaveText(eyebrow);
    await expect(page.locator('main h1')).toBeVisible();
  }
});

test('account appointment navigation stays aligned when opening details', async ({ page }) => {
  await page.route('**/api/**', route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['User'], mustChangePassword: false } });
    if (url.pathname === `/api/appointments/my/${id}`) return route.fulfill({ json: { id, make: 'Тест', model: 'Авто', inspectionStartUtc: '2099-01-01T00:30:00Z', status: 'AwaitingInspection', history: [], repairPlan: null, participants: null, problemDescription: 'Тест' } });
    if (url.pathname === '/api/health') return route.fulfill({ json: { status: 'Healthy' } });
    if (url.pathname === '/api/notifications' || url.pathname === '/api/appointments/my') return route.fulfill({ json: [] });
    return route.fulfill({ status: 503 });
  });
  for (const width of [1440, 320]) {
    await page.setViewportSize({ width, height: 900 });
    await page.goto('/account/appointments');
    const list = await page.locator('main').evaluate(main => ({
      label: main.querySelector('.eyebrow')!.getBoundingClientRect().top,
      title: main.querySelector('h1')!.getBoundingClientRect().top,
    }));
    await page.goto(`/account/appointments/${id}`);
    await expect(page.locator('main h1')).toHaveText('Тест Авто');
    const details = await page.locator('main').evaluate(main => ({
      label: main.querySelector('.account-breadcrumbs')!.getBoundingClientRect().top,
      title: main.querySelector('h1')!.getBoundingClientRect().top,
    }));
    expect(details.label).toBeCloseTo(list.label, 1);
    expect(details.title).toBeCloseTo(list.title, 1);
  }
});
