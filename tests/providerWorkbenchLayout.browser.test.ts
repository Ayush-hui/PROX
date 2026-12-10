import { expect, test } from 'bun:test';

const origin = process.env.SYSTEM_TEST_ORIGIN;
const playwright = process.env.SYSTEM_TEST_PLAYWRIGHT;

test.skipIf(!origin || !playwright)(
  'Quick Start and the provider catalogue fill the available width',
  async () => {
    const { chromium } = await import(playwright!);
    const browser = await chromium.launch({
      channel: process.env.SYSTEM_TEST_BROWSER_CHANNEL ?? 'chrome',
    });
    try {
      const page = await browser.newPage({ locale: 'en-US', reducedMotion: 'reduce' });
      await page.route(
        '**/v8/management/**',
        (route: { fulfill(response: { json: unknown }): Promise<void> }) =>
          route.fulfill({ json: {} })
      );

      await page.goto(`${origin}/#/quick-start`);
      await page.locator('input[type=password]').fill('fixture');
      await page.getByRole('button', { name: 'Login', exact: true }).click();

      const workbench = page.locator('[class*="ProvidersWorkbenchPage-module__page"]');
      const panel = page.locator('[class*="SponsorQuickStartPanel-module__panel"]');
      await panel.waitFor();

      for (const width of [1920, 1139, 390]) {
        await page.setViewportSize({ width, height: 1000 });
        expect((await panel.boundingBox()).width).toBeCloseTo(
          (await workbench.boundingBox()).width
        );
      }

      await page.setViewportSize({ width: 1920, height: 1000 });
      await page.getByRole('link', { name: 'AI Providers', exact: true }).click();
      const section = page.getByRole('region', { name: 'Connect your first AI provider' });
      const cataloguePage = workbench.filter({ has: section });
      const featured = section.getByRole('list').first();
      for (const width of [2560, 1920, 1139, 390]) {
        await page.setViewportSize({ width, height: 1000 });
        const bounds = await section.boundingBox();
        expect(bounds.width).toBeCloseTo((await cataloguePage.boundingBox()).width);
        const boxes = await featured.getByRole('listitem').evaluateAll((cards: HTMLElement[]) =>
          cards.map((card) => {
            const { x, y, width } = card.getBoundingClientRect();
            return { x, y, width };
          })
        );
        expect(boxes).toHaveLength(3);
        if (width >= 1920) expect(new Set(boxes.map(({ y }) => y)).size).toBe(1);
        expect(Math.max(...boxes.map(({ x, width }) => x + width))).toBeCloseTo(
          bounds.x + bounds.width
        );
        expect(await section.evaluate((el: HTMLElement) => el.scrollWidth)).toBeLessThanOrEqual(
          Math.ceil(bounds.width)
        );
      }
    } finally {
      await browser.close();
    }
  },
  30_000
);
