import { expect, test } from '@playwright/test';
import type { Page } from '@playwright/test';
import type { LandingSection, LandingSettingsData } from '../src/app/features/admin/landing-settings/landing-settings-api';

const imageUrl = '/api/public/landing/media/00000000-0000-0000-0000-000000000001';
const image = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNwTdAEAAG8AM+MbSdvAAAAAElFTkSuQmCC',
  'base64',
);
const upload = { name: 'test.png', mimeType: 'image/png', buffer: image };

function settingsData(): LandingSettingsData {
  const photo = { url: null, positionX: 50, positionY: 50 };
  return {
    brand: { version: 1, nameWords: ['Auto', 'Service'], tagline: '', style: 'darkGreen', favicon: 'car', faviconUrl: null },
    hero: { version: 1, eyebrow: 'СЕРВІС', title: 'Огляд автомобіля', highlight: '', description: 'Опис сервісу', photo },
    about: {
      version: 1,
      eyebrow: 'НАШ ПІДХІД',
      title: 'Про сервіс',
      description: 'Опис підходу',
      advantages: [
        { title: 'Огляд', description: 'Оглядаємо автомобіль' },
        { title: 'Узгодження', description: 'Узгоджуємо роботи' },
        { title: 'Ремонт', description: 'Ремонтуємо автомобіль' },
      ],
      photo,
    },
    contacts: { version: 1, photo },
    footer: { version: 1, description: 'Огляд і ремонт автомобілів' },
  };
}

async function setup(page: Page, rejectedHeroWrites: Array<400 | 409> = []) {
  const published = settingsData();
  const writes: Array<{
    section: LandingSection;
    data: { version: number; description?: string; photo?: { positionX: number; positionY: number } };
    file: string | null;
    remove: boolean;
  }> = [];
  await page.route('**/api/**', async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    switch (path) {
      case '/api/auth/session':
        return route.fulfill({ json: { name: 'Тест', phone: '+380000000000', roles: ['Admin'], mustChangePassword: false } });
      case '/api/auth/antiforgery':
        return route.fulfill({ status: 204 });
      case '/api/health':
        return route.fulfill({ json: { status: 'Healthy' } });
      case '/api/admin/workshop-contacts':
      case '/api/public/contacts':
        return route.fulfill({ json: { phone: '+380000000001', address: 'Тестова адреса', version: 1 } });
      case '/api/public/landing':
        return route.fulfill({ json: { ...published, weeklyHours: [
          ...[1, 2, 3, 4, 5].map(dayOfWeek => ({ dayOfWeek, start: '09:00', end: '16:00' })),
          { dayOfWeek: 6, start: '10:00', end: '14:00' },
        ] } });
      case '/api/public/landing/brand':
        return route.fulfill({ json: published.brand });
      case '/api/admin/landing':
        return route.fulfill({ json: published });
      case imageUrl:
        return route.fulfill({ contentType: 'image/png', body: image });
    }

    if (path.startsWith('/api/admin/landing/') && request.method() === 'PUT') {
      const section = path.split('/').at(-1) as LandingSection;
      const bytes = request.postDataBuffer();
      const body = await new Response(bytes && new Uint8Array(bytes), {
        headers: { 'content-type': request.headers()['content-type'] },
      }).formData();
      const data = JSON.parse(String(body.get('settings')));
      const file = body.get('file');
      const fileName = typeof file === 'object' ? file?.name ?? null : null;
      const remove = body.get('removeMedia') === 'true';
      writes.push({ section, data, file: fileName, remove });

      const rejected = section === 'hero' && rejectedHeroWrites.shift();
      if (rejected === 400) {
        return route.fulfill({ status: 400, json: { detail: 'Не вдалося прочитати зображення.' } });
      }
      if (rejected === 409) {
        published.hero = { ...published.hero, title: 'Оновлений заголовок', version: 2 };
        return route.fulfill({ status: 409, json: {} });
      }

      const current = published[section];
      const updated = { ...current, ...data, version: current.version + 1 };
      if ('photo' in current) {
        updated.photo = { ...data.photo, url: remove ? null : file ? imageUrl : current.photo.url };
      }
      if ('favicon' in current) {
        updated.faviconUrl = data.favicon === 'custom' ? file ? imageUrl : current.faviconUrl : null;
      }
      Object.assign(current, updated);
      return route.fulfill({ json: current });
    }

    return route.fulfill({ json: [] });
  });
  return { published, writes };
}

function editor(page: Page, title: string) {
  return page.locator('details.settings-item').filter({ has: page.getByRole('heading', { name: title, exact: true }) });
}

test('the contacts preview shows the compact weekly schedule', async ({ page }) => {
  await setup(page);
  await page.goto('/admin/prices?tab=landing');
  const contacts = editor(page, 'Фото контактів');
  await contacts.locator('summary').click();
  await expect(contacts.locator('.contact-preview dt')).toHaveText(['Телефон', 'Адреса']);
  await expect(contacts.locator('.hours-preview dt')).toHaveText(['Пн–Пт', 'Сб', 'Нд']);
  await expect(contacts.locator('.hours-preview dd')).toHaveText(['09:00–16:00', '10:00–14:00', 'вихідний']);
});

test('landing drafts survive tab changes and each save publishes only its section', async ({ page }) => {
  const { published, writes } = await setup(page);
  await page.goto('/admin/prices?tab=landing');
  const brand = editor(page, 'Бренд і значок вкладки');
  const footer = editor(page, 'Текст футера');
  await brand.locator('summary').focus();
  await page.keyboard.press('Enter');
  await brand.getByLabel('Слово 1', { exact: true }).fill('AutoCraft');
  await brand.getByLabel('Значок вкладки браузера').selectOption('wheel');
  await expect(brand.locator('.browser-preview img')).toHaveAttribute('src', '/brand/wheel.svg');
  await brand.getByLabel('Значок вкладки браузера').selectOption('custom');
  await brand.getByLabel('Завантажити власний значок').setInputFiles(upload);
  await expect(brand.locator('.browser-preview img')).toHaveAttribute('src', /^blob:/);
  await expect(brand.locator('app-brand-name')).toHaveText('AutoCraftService');

  await page.getByRole('button', { name: 'Контакти', exact: true }).click();
  await expect(page.getByLabel('Телефон майстерні')).toBeVisible();
  await page.getByRole('button', { name: /Головна сторінка/ }).click();
  await expect(brand.getByLabel('Слово 1', { exact: true })).toHaveValue('AutoCraft');
  await footer.locator('summary').click();
  await footer.getByLabel('Коротка фраза про сервіс').fill('Автомобільний сервіс поруч');
  await expect(footer.locator('.footer-preview')).toContainText('Автомобільний сервіс поруч');
  await expect(footer.locator('app-brand-name')).toHaveText('AutoService');
  await expect(footer.locator('.footer-preview-nav span')).toHaveText(['Про нас', 'Як це працює', 'Ціни']);
  await expect(footer.locator('.footer-preview-contacts')).toContainText('Контакти');
  await footer.getByRole('button', { name: 'Зберегти', exact: true }).click();
  await expect(footer.getByRole('status')).toHaveText('Зміни збережено й опубліковано.');
  expect(writes).toEqual([{
    section: 'footer', data: { description: 'Автомобільний сервіс поруч', russian: { description: '' }, version: 1 }, file: null, remove: false,
  }]);
  expect(published.brand.nameWords).toEqual(['Auto', 'Service']);

  page.once('dialog', dialog => dialog.dismiss());
  await page.getByRole('link', { name: 'Панель керування', exact: true }).click();
  await expect(page).toHaveURL(/\/admin\/prices\?tab=landing$/);
  expect(await page.evaluate(() => !window.dispatchEvent(new Event('beforeunload', { cancelable: true })))).toBe(true);
  await brand.getByRole('button', { name: 'Скасувати зміни' }).click();
  await expect(brand.getByLabel('Слово 1', { exact: true })).toHaveValue('Auto');
  await expect(brand.locator('.browser-preview img')).toHaveAttribute('src', '/brand/car.svg');
  expect(await page.evaluate(() => window.dispatchEvent(new Event('beforeunload', { cancelable: true })))).toBe(true);

  await brand.getByLabel('Слово 1', { exact: true }).fill('AutoCraft');
  await brand.getByLabel('Значок вкладки браузера').selectOption('custom');
  await brand.getByLabel('Завантажити власний значок').setInputFiles(upload);
  await brand.getByRole('button', { name: 'Зберегти', exact: true }).click();
  await expect(brand.getByRole('status')).toHaveText('Зміни збережено й опубліковано.');
  await expect(page.locator('.workspace-topbar app-brand-name')).toContainText('AutoCraftService');
  await expect(page).toHaveTitle(/AutoCraftService/);
  await expect(page.locator('link[rel="icon"]')).toHaveAttribute('href', imageUrl);
  expect(writes[1]).toMatchObject({
    section: 'brand', data: { version: 1, nameWords: ['AutoCraft', 'Service'], favicon: 'custom' }, file: 'test.png', remove: false,
  });
});

test('photo preview keeps the selected file after validation failure and refreshes a conflicted section', async ({ page }) => {
  const { published, writes } = await setup(page, [400, 409]);
  await page.setViewportSize({ width: 360, height: 800 });
  await page.goto('/admin/prices?tab=landing');
  const hero = editor(page, 'Перший екран');
  const footer = editor(page, 'Текст футера');
  await footer.locator('summary').click();
  await footer.getByLabel('Коротка фраза про сервіс').fill('Незбережений текст футера');
  await hero.locator('summary').click();
  await hero.getByLabel('Завантажити фото').setInputFiles(upload);
  await hero.getByRole('slider', { name: 'Горизонталь' }).press('End');
  await expect(hero.getByRole('img', { name: 'Попередній перегляд фото' })).toHaveCSS('object-position', '100% 50%');
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(360);

  await hero.getByRole('button', { name: 'Зберегти', exact: true }).click();
  await expect(hero.getByRole('alert')).toHaveText('Не вдалося прочитати зображення.');
  await expect(hero.getByText('Вибрано test.png')).toBeVisible();
  expect(published.hero.photo.url).toBeNull();
  await hero.getByRole('button', { name: 'Зберегти', exact: true }).click();
  await expect(hero.getByRole('alert')).toContainText('Цей розділ уже змінили.');

  page.once('dialog', dialog => dialog.accept());
  await hero.getByRole('button', { name: 'Оновити розділ' }).click();
  await expect(hero.getByLabel('Заголовок', { exact: true })).toHaveValue('Оновлений заголовок');
  await expect(footer.getByLabel('Коротка фраза про сервіс')).toHaveValue('Незбережений текст футера');

  await hero.getByLabel('Завантажити фото').setInputFiles(upload);
  await hero.getByRole('slider', { name: 'Вертикаль' }).press('Home');
  await hero.getByRole('button', { name: 'Зберегти', exact: true }).click();
  await expect(hero.getByRole('img', { name: 'Попередній перегляд фото' })).toHaveAttribute('src', imageUrl);
  expect(writes[2]).toMatchObject({ section: 'hero', file: 'test.png', data: { version: 2, photo: { positionX: 50, positionY: 0 } } });

  await hero.getByRole('button', { name: 'Видалити фото' }).click();
  await expect(hero.getByText('Фото буде видалено після збереження.')).toBeVisible();
  await hero.getByRole('button', { name: 'Зберегти', exact: true }).click();
  await expect(hero.getByRole('status')).toHaveText('Зміни збережено й опубліковано.');
  expect(writes[3]).toMatchObject({ section: 'hero', remove: true, file: null, data: { version: 3 } });
  expect(published.hero.photo.url).toBeNull();
});
