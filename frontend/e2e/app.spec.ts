import { expect, test } from '@playwright/test';

test('loads the public shell and directs guests to sign in', async ({ page }) => {
  await page.route('**/api/auth/session', route => route.fulfill({ status: 401 }));
  await page.goto('/');
  await expect(page).toHaveTitle('AutoBodyService');
  await expect(page.getByRole('heading', { name: /Турбота про авто/ })).toBeVisible();
  await page.locator('.site-header').getByRole('link', { name: 'Увійти', exact: true }).click();
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByRole('heading', { name: 'Вітаємо знову.' })).toBeVisible();
});

test('shows the published public brand, photo crop and hours across phone and desktop', async ({ page }) => {
  const media = '/api/public/landing/media/f5c1f826-b2bc-4b8c-a4d3-009c17470fde';
  const brand = {
    nameWords: ['Майстерня', 'Дбайливого', 'РемонтуАвтомобілів'],
    tagline: '',
    style: 'greenDark',
    favicon: 'custom',
    faviconUrl: media,
  };
  const name = brand.nameWords.join('');
  const photo = { url: media, positionX: 18, positionY: 72 };
  await page.route('**/api/**', route => {
    switch (new URL(route.request().url()).pathname) {
      case '/api/public/landing':
        return route.fulfill({ json: {
          brand,
          hero: { eyebrow: 'СЕРВІС', title: 'Піклуємося про авто', highlight: 'Щодня.', description: 'Зустрінемо на огляді.', photo },
          about: { eyebrow: 'ПРО НАС', title: 'Робота команди', description: 'Оглядаємо авто.', advantages: [], photo },
          contacts: { photo },
          footer: { description: 'Працюємо з увагою до деталей.' },
          weeklyHours: [
            { dayOfWeek: 1, start: '08:00', end: '12:00' },
            { dayOfWeek: 1, start: '13:00', end: '16:00' },
          ],
        } });
      case '/api/public/landing/brand':
        return route.fulfill({ json: brand });
      case '/api/public/contacts':
        return route.fulfill({ json: { phone: '+380000000000', address: 'Тестова адреса', workingHours: 'Дубль графіка' } });
      case '/api/prices':
        return route.fulfill({ json: [] });
      case media:
        return route.fulfill({ contentType: 'image/png', body: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jXucAAAAASUVORK5CYII=', 'base64') });
      default:
        return route.fulfill({ status: 401 });
    }
  });

  for (const width of [1440, 320]) {
    await page.setViewportSize({ width, height: 850 });
    await page.emulateMedia({ reducedMotion: 'reduce' });
    await page.goto('/');
    await expect(page).toHaveTitle(name);
    await expect(page.locator('#site-favicon')).toHaveAttribute('href', media);
    await expect(page.locator('.site-header .brand-tagline')).toHaveCount(0);
    await expect(page.locator('.site-header .brand-name__green')).toHaveText('МайстерняДбайливого');
    await expect(page.locator('.hero__content')).toHaveCSS('animation-name', 'none');
    await expect(page.locator('app-landing-photo img')).toHaveCount(3);
    await expect(page.locator('.hero app-landing-photo img')).toHaveCSS('object-position', '18% 72%');
    await expect.poll(() => page.locator('.hero app-landing-photo img').evaluate((image: HTMLImageElement) => image.naturalWidth)).toBeGreaterThan(0);
    await expect(page.locator('#contacts')).toContainText('08:00–12:00, 13:00–16:00');
    await expect(page.locator('#contacts')).not.toContainText('Дубль графіка');
    await expect(page.locator('footer')).toContainText(name);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  }

  await page.goto('/forgot-password');
  await expect(page).toHaveTitle(`Відновлення доступу — ${name}`);
  await expect(page.locator('.auth-header .brand-name')).toHaveText(name);
  await page.locator('.auth-header .brand').focus();
  await page.keyboard.press('Enter');
  await expect(page).toHaveTitle(name);
});
