import { expect, test } from 'bun:test';

const origin = process.env.SYSTEM_TEST_ORIGIN;
const playwright = process.env.SYSTEM_TEST_PLAYWRIGHT;

const strips = [
  { route: 'quota', role: 'group', name: 'Filter by provider', item: 'provider' },
  { route: 'config', role: 'tablist', name: 'Config Panel', item: 'config section' },
] as const;

for (const { route, role, name, item } of strips) {
  test.skipIf(!origin || !playwright)(
    `${route} tabs advance and reverse by item with keyboard-safe, scroll-free edges`,
    async () => {
      const { chromium } = await import(playwright!);
      const browser = await chromium.launch({
        channel: process.env.SYSTEM_TEST_BROWSER_CHANNEL ?? 'chrome',
      });
      try {
        const page = await browser.newPage({
          locale: 'en-US',
          reducedMotion: 'reduce',
          viewport: { width: 480, height: 800 },
        });
        page.setDefaultTimeout(7000);
        await page.route('**/v8/management/**', (request) => {
          const path = new URL(request.request().url()).pathname;
          if (path.endsWith('/config.yaml')) return request.fulfill({ body: '{}\n' });
          return request.fulfill({ json: path.endsWith('/credentials') ? { files: [] } : {} });
        });
        await page.goto(`${origin}/#/${route}`);
        await page.locator('input[type=password]').fill('fixture');
        await page.getByRole('button', { name: 'Login', exact: true }).click();

        const strip = page.getByRole(role, { name });
        const next = page.getByRole('button', { name: `Scroll to the next ${item}` });
        const previous = page.getByRole('button', { name: `Scroll to the previous ${item}` });
        const selected =
          route === 'quota'
            ? strip.getByRole('button', { pressed: true })
            : strip.getByRole('tab', { selected: true });
        await next.waitFor();
        await previous.waitFor({ state: 'hidden' });

        const stripId = await strip.getAttribute('id');
        const selection = await selected.textContent();
        const positions = await strip.evaluate((element: HTMLElement) => {
          const first = element.firstElementChild!.getBoundingClientRect().left;
          return Array.from(element.children, (tab) => tab.getBoundingClientRect().left - first);
        });
        const scrollLeft = () => strip.evaluate((element: HTMLElement) => element.scrollLeft);
        const isFocused = (button: HTMLElement) => document.activeElement === button;
        const edgeGeometry = (button: HTMLElement, side: 'left' | 'right') => {
          const edge = button.parentElement!;
          const a = edge.getBoundingClientRect();
          const b = button.getBoundingClientRect();
          const atCenter = document.elementFromPoint(b.x + b.width / 2, b.y + b.height / 2);
          return {
            width: a.width,
            buttonSize: Math.round(b.width),
            inset: Math.round(side === 'left' ? b.left - a.left : a.right - b.right),
            verticallyCentered: Math.abs(a.y + a.height / 2 - b.y - b.height / 2) < 1,
            fade: getComputedStyle(edge, '::before').backgroundImage,
            onTop: button.contains(atCenter),
          };
        };
        const rightEdge = await next.evaluate(edgeGeometry, 'right');
        expect(rightEdge).toMatchObject({
          buttonSize: 40,
          inset: 4,
          verticallyCentered: true,
          onTop: true,
        });
        expect(rightEdge.width).toBeGreaterThan(64);
        expect(rightEdge.fade).toContain('to right');

        await strip.hover();
        await page.mouse.wheel(240, 0);
        await page.mouse.wheel(0, 80);
        await page.waitForTimeout(150);
        expect(await scrollLeft()).toBe(0);
        await next.click();
        expect(Math.abs((await scrollLeft()) - positions[1])).toBeLessThanOrEqual(1);
        await previous.waitFor();
        const leftEdge = await previous.evaluate(edgeGeometry, 'left');
        expect(leftEdge).toMatchObject({
          width: rightEdge.width,
          buttonSize: rightEdge.buttonSize,
          inset: rightEdge.inset,
          verticallyCentered: true,
          onTop: true,
        });
        expect(leftEdge.fade).toContain('to left');
        await next.press('Space');
        expect(Math.abs((await scrollLeft()) - positions[2])).toBeLessThanOrEqual(1);
        await previous.press('Enter');
        expect(Math.abs((await scrollLeft()) - positions[1])).toBeLessThanOrEqual(1);

        for (let i = 0; i < positions.length && (await next.isVisible()); i++) {
          await next.press('Enter');
        }
        await next.waitFor({ state: 'hidden' });
        expect(await previous.evaluate(isFocused)).toBe(true);
        for (let i = 0; i < positions.length && (await previous.isVisible()); i++) {
          await previous.press('Enter');
        }
        await previous.waitFor({ state: 'hidden' });
        expect(await next.evaluate(isFocused)).toBe(true);
        expect(await scrollLeft()).toBe(0);
        expect(await selected.textContent()).toBe(selection);

        await page.emulateMedia({ reducedMotion: 'no-preference' });
        await next.evaluate((button: HTMLButtonElement) => {
          button.click();
          button.click();
        });
        await page.waitForFunction(
          ({ id, offset }: { id: string; offset: number }) =>
            Math.abs((document.getElementById(id)?.scrollLeft ?? 0) - offset) <= 1,
          { id: stripId, offset: positions[2] }
        );
        await page.emulateMedia({ reducedMotion: 'reduce' });

        if (route === 'config') {
          await selected.press('End');
          const last = strip.getByRole('tab').last();
          expect(await last.getAttribute('aria-selected')).toBe('true');
          expect(await last.evaluate(isFocused)).toBe(true);
          await next.waitFor({ state: 'hidden' });
          await last.press('Home');
          expect(await selected.textContent()).toBe(selection);
          expect(await selected.evaluate(isFocused)).toBe(true);
        }

        await page.setViewportSize({ width: 1800, height: 800 });
        await previous.waitFor({ state: 'hidden' });
        await next.waitFor({ state: 'hidden' });
        expect(await selected.evaluate(isFocused)).toBe(true);
        if (route === 'quota') {
          const gutters = await strip.evaluate((element: HTMLElement) => {
            const a = element.getBoundingClientRect();
            const first = element.firstElementChild!.getBoundingClientRect();
            const last = element.lastElementChild!.getBoundingClientRect();
            return [
              first.left - a.left - (a.right - last.right),
              first.y - a.y - (a.bottom - first.bottom),
            ];
          });
          expect(gutters.every((difference: number) => Math.abs(difference) <= 1)).toBe(true);
        }
      } finally {
        await browser.close();
      }
    },
    30_000
  );
}
