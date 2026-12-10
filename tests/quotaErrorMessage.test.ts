import { beforeAll, expect, test } from 'bun:test';
import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import i18n from '@/i18n';
import { QuotaErrorMessage } from '@/features/quota/components/QuotaErrorMessage';
import type { QuotaCardState } from '@/features/quota/providers';

beforeAll(async () => {
  await i18n.changeLanguage('en');
});

const message = 'Verify your account to continue.';
const render = (overrides: Partial<QuotaCardState>, masked = false) =>
  renderToStaticMarkup(
    createElement(QuotaErrorMessage, {
      quota: { status: 'error', errorStatus: 403, error: message, ...overrides },
      i18nPrefix: 'antigravity_quota',
      masked,
    })
  );

test('validation preserves the upstream message and offers a safe external action', () => {
  const url = 'https://accounts.google.com/signin/continue?example=1';
  const html = render({ validation: { url } });
  expect(html).toContain(message);
  expect(html).toContain(`href="${url}"`);
  expect(html).toContain('target="_blank"');
  expect(html).toContain('rel="noopener noreferrer"');
  expect(html).toContain('Open verification link');
});

test('validation without a trusted link still shows the message', () => {
  for (const url of [undefined, 'javascript:void(0)', 'https://accounts.google.com.example.org/']) {
    const html = render({ validation: { url } });
    expect(html).toContain(message);
    expect(html).not.toContain('<a ');
  }
});

test('ordinary errors retain the provider wrapper and existing status messages', () => {
  for (const [errorStatus, expected] of [
    [403, i18n.t('common.quota_check_credential')],
    [404, i18n.t('common.quota_update_required')],
    [500, message],
  ] as const) {
    expect(render({ errorStatus })).toBe(
      i18n.t('antigravity_quota.load_failed', { message: expected })
    );
  }
});

test('masked errors hide upstream identities while retaining verification actions', () => {
  const error = 'The email account@fixture.example needs verification';
  const url = 'https://accounts.google.com/signin/continue?example=1';
  const failed = render({ error, errorStatus: 400 }, true);
  expect(failed).toContain(i18n.t('common.unknown_error'));
  expect(failed).not.toContain('account@fixture.example');

  const verification = render({ error, validation: { url } }, true);
  expect(verification).toContain(i18n.t('antigravity_quota.verify_account'));
  expect(verification).toContain(`href="${url}"`);
  expect(verification).not.toContain('account@fixture.example');
});

test.each(['reset_not_confirmed', 'reset_cooldown_failed', 'reset_refresh_failed'] as const)(
  'masked errors preserve the authored Codex recovery instruction for %s',
  (resetReason) => {
    const error = 'Provider error for account@fixture.example';
    const rendered = render({ resetReason, error }, true);
    expect(rendered).toContain(i18n.t(`codex_quota.${resetReason}`));
    expect(rendered).not.toContain(error);
  }
);
