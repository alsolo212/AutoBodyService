import { expect, test } from '@playwright/test';
import { login } from './admin-users-helpers';

test('account language controls the interface and translated content on every device', async ({ page, browser }) => {
  test.skip(process.env['E2E_LIVE_API'] !== '1', 'Requires an isolated API and PostgreSQL.');
  const phone = process.env['E2E_ADMIN_PHONE']!;
  const password = process.env['E2E_ADMIN_PASSWORD']!;

  await login(page, phone, password);
  await expect(page).toHaveURL(/\/admin$/);
  await page.goto('/admin/prices');
  await expect(page.locator('#workshop-phone-hint')).toHaveText('Український номер: +380 і 9 цифр.');
  await page.goto('/admin/prices?tab=landing');
  const hero = page.locator('details').filter({ has: page.getByRole('heading', { name: 'Перший екран', exact: true }) });
  await hero.locator('summary').click();
  const title = hero.getByLabel('Заголовок', { exact: true });
  const highlight = hero.getByLabel('Виділений текст заголовка (необов’язково)');
  await title.fill('Кузовний ремонт для вашого авто');
  await highlight.fill('Турбота про деталі');
  await page.getByRole('radio', { name: 'Русский' }).check();
  await expect(title).toHaveValue('');
  await title.fill('Кузовной ремонт для вашего автомобиля');
  await page.getByRole('radio', { name: 'Українська' }).check();
  await expect(title).toHaveValue('Кузовний ремонт для вашого авто');
  await page.getByRole('radio', { name: 'Русский' }).check();
  await expect(title).toHaveValue('Кузовной ремонт для вашего автомобиля');
  await hero.getByRole('button', { name: 'Зберегти', exact: true }).click();
  await expect(hero.getByRole('status')).toContainText('Зміни збережено');

  await page.goto('/admin/prices?tab=prices');
  await page.getByLabel('Назва послуги (українською)').fill('Фарбування бампера');
  await page.getByLabel('Короткий опис (українською)').fill('За результатами огляду');
  await page.getByLabel('Назва послуги (російською)').fill('Покраска бампера');
  await page.getByLabel('Ціна, грн').fill('1250,51');
  await page.getByRole('button', { name: 'Додати послугу', exact: true }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Послугу додано' })).toBeVisible();

  await page.goto('/admin/profile');
  await expect(page.locator('html')).toHaveAttribute('lang', 'uk');
  await page.getByLabel('Вибір мови').selectOption('ru');
  await page.getByRole('button', { name: 'Зберегти мову' }).click();
  await expect(page.getByRole('heading', { name: 'Мой профиль' })).toBeVisible();
  await expect(page.locator('html')).toHaveAttribute('lang', 'ru');
  await page.goto('/admin/prices');
  const management = page.getByRole('navigation', { name: 'Навигация по панели управления' });
  await expect(management.getByText('УПРАВЛЕНИЕ', { exact: true })).toBeVisible();
  await expect(page.locator('#workshop-phone-hint')).toHaveText('Украинский номер: +380 и 9 цифр.');
  await page.goto('/admin/prices?tab=prices');
  await expect(page.getByLabel('Цена, грн', { exact: true })).toBeVisible();
  await page.goto('/admin/prices?tab=landing');
  await expect(page.getByRole('heading', { name: 'Первый экран', exact: true })).toBeVisible();

  const second = await browser.newContext({ ignoreHTTPSErrors: true, viewport: { width: 390, height: 844 }, isMobile: true });
  try {
    const mobile = await second.newPage();
    await mobile.goto('/');
    await expect(mobile.locator('html')).toHaveAttribute('lang', 'uk');
    await expect(mobile.getByRole('heading', { level: 1 })).toContainText('Кузовний ремонт для вашого авто');
    await login(mobile, phone, password);
    await expect(mobile).toHaveURL(/\/admin$/);
    await mobile.goto('/');
    await expect(mobile.locator('html')).toHaveAttribute('lang', 'ru');
    await expect(mobile.getByRole('heading', { level: 1 })).toContainText('Кузовной ремонт для вашего автомобиля');
    await expect(mobile.getByRole('heading', { level: 1 })).toContainText('Турбота про деталі');
    await expect(mobile.getByText('Покраска бампера', { exact: true })).toBeVisible();
    await expect(mobile.getByText('За результатами огляду', { exact: true })).toBeVisible();
    await expect(mobile.getByText('1250,51 ₴', { exact: true })).toBeVisible();
    await mobile.locator('.hero').getByRole('link', { name: 'Записаться на осмотр' }).click();
    await expect(mobile.getByRole('heading', { name: /Запись на осмотр/ })).toBeVisible();
    await mobile.goto('/account/notifications');
    await expect(mobile.getByRole('heading', { name: 'Уведомления', exact: true })).toBeVisible();
  } finally {
    await second.close();
  }

  await page.goto('/admin/profile');
  await page.getByRole('button', { name: 'Выйти', exact: true }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Выйти', exact: true }).click();
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.locator('html')).toHaveAttribute('lang', 'uk');
  await expect(page.getByLabel('Номер телефону')).toBeVisible();
});
