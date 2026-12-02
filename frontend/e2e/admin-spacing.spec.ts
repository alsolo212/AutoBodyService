import { expect, test } from '@playwright/test';

const id = '00000000-0000-0000-0000-000000000001';
const pages = [
  ['/admin', 'Робочий простір'], ['/admin/appointments', 'Замовлення'],
  ['/admin/assignments', 'Розподіл робіт'], ['/admin/inspection-calendar', 'Календар оглядів'],
  ['/admin/employees', 'Працівники'], ['/admin/prices', 'Налаштування майстерні'],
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
    for (const [url, heading] of pages) {
      await page.goto(url);
      await expect(page.locator('main').getByRole('heading', { name: heading, exact: true })).toBeVisible();
      await page.addStyleTag({ content: `html { font-size: ${fontScale}%; }` });
      const measure = await page.locator('main').evaluate(main => {
        const breadcrumbs = main.querySelector('.breadcrumbs');
        const eyebrow = main.querySelector('.eyebrow');
        return breadcrumbs && eyebrow ? { gap: eyebrow.getBoundingClientRect().top - breadcrumbs.getBoundingClientRect().bottom, expected: parseFloat(getComputedStyle(document.documentElement).fontSize) * 2.5 } : null;
      });
      expect(measure, `${heading}: breadcrumb and page heading`).not.toBeNull();
      expect(measure!.gap, heading).toBeCloseTo(measure!.expected, 1);
    }
  });
}
