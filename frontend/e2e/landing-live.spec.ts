import { expect, test } from '@playwright/test';
import { login } from './admin-users-helpers';

// A valid 1×1 PNG for exercising the real upload and browser decoding paths.
const image = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNwTdAEAAG8AM+MbSdvAAAAAElFTkSuQmCC',
  'base64',
);
const publicMediaPath = /^\/api\/public\/landing\/media\/[0-9a-f-]{36}$/i;

test('saved brand and hero media appear on the public homepage after reload', async ({ page, browser }) => {
  test.skip(process.env['E2E_LIVE_API'] !== '1', 'Requires an isolated API and PostgreSQL.');
  const name = 'KyivAutoLab';
  const tagline = 'Сервіс для вашого авто';
  const title = 'Діагностика автомобіля.';
  const highlight = 'Із турботою про деталі.';
  const description = 'Перевіряємо автомобіль і погоджуємо роботи після огляду.';

  await login(page, process.env['E2E_ADMIN_PHONE']!, process.env['E2E_ADMIN_PASSWORD']!);
  await expect(page).toHaveURL(/\/admin$/);
  await page.goto('/admin/prices?tab=landing');
  const brand = page.locator('details').filter({ has: page.getByRole('heading', { name: 'Бренд і значок вкладки' }) });
  const hero = page.locator('details').filter({ has: page.getByRole('heading', { name: 'Перший екран', exact: true }) });

  const visitorContext = await browser.newContext({ ignoreHTTPSErrors: true });
  try {
    const visitor = await visitorContext.newPage();
    await visitor.goto('/');
    await expect(visitor.getByRole('banner').getByRole('link', { name: 'Увійти' })).toBeVisible();

    await brand.locator('summary').click();
    await brand.getByLabel('Слово 1', { exact: true }).fill('KyivAuto');
    await brand.getByLabel('Слово 2', { exact: true }).fill('Lab');
    await brand.getByLabel('Підпис (необов’язково)').fill(tagline);
    await brand.getByLabel('Значок вкладки браузера').selectOption('custom');
    await brand.getByLabel('Завантажити власний значок').setInputFiles({
      name: 'favicon.png', mimeType: 'image/png', buffer: image,
    });

    await hero.locator('summary').click();
    const heroTitle = hero.getByLabel('Заголовок', { exact: true });
    const publishedHeroTitle = await heroTitle.inputValue();
    await heroTitle.fill(title);
    await hero.getByLabel('Виділений текст заголовка (необов’язково)').fill(highlight);
    await hero.getByLabel('Опис', { exact: true }).fill(description);
    await hero.getByLabel('Завантажити фото').setInputFiles({
      name: 'hero.png', mimeType: 'image/png', buffer: image,
    });
    await hero.getByRole('slider', { name: 'Горизонталь' }).press('End');
    await hero.getByRole('slider', { name: 'Вертикаль' }).press('Home');

    await brand.getByRole('button', { name: 'Зберегти', exact: true }).click();
    await expect(brand.getByRole('status')).toHaveText('Зміни збережено й опубліковано.');

    const [landing] = await Promise.all([
      visitor.waitForResponse(response => new URL(response.url()).pathname === '/api/public/landing' && response.ok()),
      visitor.reload(),
    ]);
    expect(await landing.json()).toMatchObject({ hero: { title: publishedHeroTitle, photo: { url: null } } });
    await expect(visitor).toHaveTitle(name);
    await expect(visitor.getByRole('banner')).toContainText(tagline);
    await expect(visitor.getByRole('contentinfo').locator('.brand-name')).toHaveText(name);
    const favicon = visitor.locator('link[rel="icon"]');
    await expect(favicon).toHaveAttribute('href', publicMediaPath);
    await expect.poll(() => favicon.evaluate(async link => {
      const icon = new Image();
      icon.src = (link as HTMLLinkElement).href;
      await icon.decode();
      return icon.naturalWidth;
    })).toBe(1);
    await expect(visitor.getByRole('heading', { level: 1 })).not.toContainText(title);
    await expect(visitor.getByRole('img', { name: 'Робочий процес сервісу' })).toHaveCount(0);

    await hero.getByRole('button', { name: 'Зберегти', exact: true }).click();
    await expect(hero.getByText('Зміни збережено й опубліковано.', { exact: true })).toBeVisible();

    await visitor.reload();
    await expect(visitor).toHaveTitle(name);
    await expect(visitor.getByRole('heading', { level: 1 })).toHaveText(`${title} ${highlight}`);
    await expect(visitor.getByText(description, { exact: true })).toBeVisible();
    const photo = visitor.getByRole('img', { name: 'Робочий процес сервісу' });
    await expect(photo).toHaveAttribute('src', publicMediaPath);
    await expect(photo).toHaveCSS('object-position', '100% 0%');
    await expect.poll(() => photo.evaluate(image => (image as HTMLImageElement).naturalWidth)).toBe(1);
  } finally {
    await visitorContext.close();
  }
});
