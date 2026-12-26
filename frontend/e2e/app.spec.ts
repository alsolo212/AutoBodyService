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

test('the hero heading stays readable as the desktop viewport widens', async ({ page }) => {
  const photo = { url: null, positionX: 50, positionY: 50 };
  await page.route('**/api/**', route => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/public/landing') return route.fulfill({ json: {
      brand: { nameWords: ['AutoBody', 'Service'], tagline: '', style: 'darkGreen', favicon: 'car', faviconUrl: null },
      hero: { eyebrow: 'КУЗОВНИЙ РЕМОНТ', title: 'Увага до деталей.', highlight: 'Турбота про авто.', description: 'Опис сервісу.', photo },
      about: { eyebrow: 'ПРО НАС', title: 'Про нас', description: 'Опис.', advantages: [], photo },
      contacts: { photo }, footer: { description: 'Опис.' }, weeklyHours: [],
    } });
    if (path === '/api/public/contacts') return route.fulfill({ json: { phone: null, address: null, workingHours: null } });
    if (path === '/api/prices') return route.fulfill({ json: [] });
    return route.fulfill({ status: 401 });
  });
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.goto('/');
  const heading = page.locator('.hero h1');
  await expect(heading).toContainText('Турбота про авто.');

  for (const width of [1200, 1320, 1380, 1440, 1470, 1600, 1920]) {
    await page.setViewportSize({ width, height: 900 });
    const lines = await heading.evaluate(element => {
      const title = document.createRange();
      title.selectNodeContents(element.firstChild!);
      const highlight = document.createRange();
      highlight.selectNodeContents(element.querySelector('em')!);
      return [title.getClientRects().length, highlight.getClientRects().length];
    });
    expect(lines, `heading lines at ${width}px`).toEqual([1, 1]);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
    for (const section of ['#services', '#process', '#prices', '#contacts']) {
      const sectionHeading = page.locator(`${section} .section-heading`);
      await expect(sectionHeading).toHaveCSS('display', 'block');
      expect((await sectionHeading.boundingBox())!.width, `${section} width at ${width}px`).toBeGreaterThan(400);
    }
  }

  await page.setViewportSize({ width: 320, height: 800 });
  await heading.evaluate(element => {
    element.firstChild!.textContent = 'ДужеДовгаНазваБезПробілівДляПеревіркиПеренесення';
  });
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  expect(await heading.evaluate(element => element.scrollWidth)).toBeLessThanOrEqual(
    await heading.evaluate(element => element.clientWidth),
  );
  await expect(heading).toBeVisible();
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
            ...[1, 2, 3, 4, 5].flatMap(dayOfWeek => [
              { dayOfWeek, start: '08:00', end: '12:00' },
              { dayOfWeek, start: '13:00', end: '16:00' },
            ]),
            { dayOfWeek: 6, start: '10:00', end: '14:00' },
          ],
        } });
      case '/api/public/landing/brand':
        return route.fulfill({ json: brand });
      case '/api/public/contacts':
        return route.fulfill({ json: { phone: '+380000000000', address: 'Дуже довга тестова адреса, вулиця Автомобільна, будинок 123, приміщення 45', workingHours: 'Дубль графіка' } });
      case '/api/prices':
        return route.fulfill({ json: [] });
      case media:
        return route.fulfill({ contentType: 'image/png', body: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jXucAAAAASUVORK5CYII=', 'base64') });
      default:
        return route.fulfill({ status: 401 });
    }
  });

  for (const width of [1440, 1024, 768, 320]) {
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
    await expect(page.locator('.weekly-hours dt')).toHaveText(['Пн–Пт', 'Сб', 'Нд']);
    await expect(page.locator('.weekly-hours dd')).toHaveText(['08:00–12:00, 13:00–16:00', '10:00–14:00', 'вихідний']);
    const phone = page.locator('.contact-details > div').first();
    const address = page.locator('.contact-details > div').nth(1);
    const phoneBox = (await phone.boundingBox())!;
    const addressBox = (await address.boundingBox())!;
    if (width >= 1200) expect(addressBox.x).toBeGreaterThan(phoneBox.x + phoneBox.width - 1);
    else expect(addressBox.y).toBeGreaterThanOrEqual(phoneBox.y + phoneBox.height);
    await expect(phone.locator('a')).toHaveAttribute('href', 'tel:+380000000000');
    await expect(phone.locator('a')).toHaveText('+380 00 000 00 00');
    expect(await phone.locator('a').evaluate(element => element.getClientRects().length)).toBe(1);
    await expect(page.locator('#contacts')).not.toContainText('Дубль графіка');
    await expect(page.locator('footer')).toContainText(name);
    const footerNav = page.locator('footer nav a');
    await expect(footerNav).toHaveText(['Про нас', 'Як це працює', 'Ціни']);
    const links = await footerNav.evaluateAll(elements => elements.map(element => element.getBoundingClientRect().y));
    expect(links[0]).toBeLessThan(links[1]);
    expect(links[1]).toBeLessThan(links[2]);
    await expect(page.locator('footer a[href="#contacts"]')).toHaveCount(1);
    await expect(page.locator('footer .footer-contacts__link')).toHaveText('Контакти');
    await expect(page.locator('footer address a')).toHaveAttribute('href', 'tel:+380000000000');
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  }

  await page.locator('footer .footer-contacts__link').click();
  await expect(page).toHaveURL(/#contacts$/);
  await page.goto('/forgot-password');
  await expect(page).toHaveTitle(`Відновлення доступу — ${name}`);
  await expect(page.locator('.auth-header .brand-name')).toHaveText(name);
  await page.locator('.auth-header .brand').focus();
  await page.keyboard.press('Enter');
  await expect(page).toHaveTitle(name);
});
