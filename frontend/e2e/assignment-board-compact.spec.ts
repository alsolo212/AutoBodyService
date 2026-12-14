import { expect, test } from '@playwright/test';

const cars = Array.from({ length: 12 }, (_, i) => ({ id: `car-${i}`, make: 'Test', model: `Car ${i}`, registrationNumber: `TEST-${i}`, customerName: 'Private Client', vin: 'PRIVATE-VIN', status: 'InProgress', inspectionStartUtc: '2099-01-01T00:00:00Z', inspectionStartLocal: '2099-01-01T02:00:00+02:00', repairPlan: null, version: 1 }));
const worker = { id: 'worker-1', fullName: 'Майстер А', specialization: 'Маляр', isActive: true, version: 1, currentAssignments: [] };

test.beforeEach(async ({ page }) => {
  let assignments: { id: string; appointmentId: string; employeeId: string }[] = [];
  await page.route('**/api/**', async route => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.pathname === '/api/auth/session') return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false } });
    if (url.pathname === '/api/admin/appointments') {
      const items = url.searchParams.get('status') === 'InProgress' ? cars : [];
      return route.fulfill({ json: { items, page: 1, pageSize: 100, total: items.length } });
    }
    if (url.pathname === '/api/admin/employees') return route.fulfill({ json: [worker] });
    if (url.pathname === '/api/admin/assignments' && request.method() === 'POST') {
      const body = request.postDataJSON();
      assignments = [{ id: 'assignment-1', appointmentId: body.appointmentId, employeeId: body.employeeId }];
      return route.fulfill({ status: 201, json: assignments[0] });
    }
    if (url.pathname === '/api/admin/assignments') return route.fulfill({ json: assignments });
    return route.fulfill({ json: [] });
  });
});

test('mobile form opens above the assignments and assigns the selected car', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 800 });
  await page.goto('/admin/assignments');
  const card = page.locator('[data-employee-id="worker-1"]');
  const toggle = card.getByRole('button', { name: 'Додати призначення: Майстер А' });
  await expect(toggle).toBeVisible();
  await expect(card.locator('select')).toHaveCount(0);
  await toggle.click();
  const form = card.locator('.assignment-control');
  const assign = form.getByRole('button', { name: 'Призначити: Майстер А' });
  await expect(assign).toBeDisabled();
  expect((await form.boundingBox())!.y).toBeLessThan((await card.locator('.worker-drop').boundingBox())!.y);
  await form.locator('select').selectOption('car-0');
  await expect(assign).toBeEnabled();
  await assign.click();
  await expect(card.locator('.assigned-card')).toContainText('Test Car 0');
  await expect(card.locator('select')).toHaveCount(0);
  await expect(page.locator('#assignment-source')).not.toContainText('Private Client');
  await expect(page.locator('#assignment-source')).not.toContainText('PRIVATE-VIN');
  await expect(card).not.toContainText('Private Client');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
});

test('dragging assigns without replacing the board or jumping to the top', async ({ page }) => {
  await page.setViewportSize({ width: 900, height: 700 });
  await page.goto('/admin/assignments');
  const source = page.locator('#assignment-source');
  const handle = page.locator('[data-order-id="car-11"] .drag-handle');
  const drop = page.locator('[data-employee-id="worker-1"] .worker-drop');
  await drop.scrollIntoViewIfNeeded();
  const before = await page.evaluate(() => window.scrollY);
  expect(before).toBeGreaterThan(0);
  await source.evaluate(element => (window as unknown as { originalBoard: Element }).originalBoard = element);
  const from = (await handle.boundingBox())!; const to = (await drop.boundingBox())!;
  await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2); await page.mouse.down();
  await page.mouse.move(from.x + from.width / 2 + 10, from.y + from.height / 2, { steps: 3 });
  await page.mouse.move(to.x + to.width / 2, to.y + to.height / 2, { steps: 15 }); await page.mouse.up();
  await expect(page.locator('.assigned-card')).toContainText('Test Car 11');
  expect(await source.evaluate(element => element === (window as unknown as { originalBoard: Element }).originalBoard)).toBe(true);
  expect(await page.evaluate(() => window.scrollY)).toBeGreaterThan(0);
  await expect(page.locator('[data-order-id="car-11"]')).toBeVisible();
});
