import { describe, expect, test } from 'bun:test';
import { type QuotaFileEntry } from '@/features/quota/logic';
import { type QuotaCardState } from '@/features/quota/providers';
import { type QuotaProviderType } from '@/features/quota/providers/types';
import { lowestRemaining, summarizeProviderQuotas } from '@/features/quota/summary';

const success = (data: Record<string, unknown>) => ({ ...data, status: 'success' as const });
const entry = (type: QuotaProviderType, name: string): QuotaFileEntry => ({
  type,
  file: { name, type },
});

describe('quota provider summaries', () => {
  const cases: [QuotaProviderType, QuotaCardState, number][] = [
    ['claude', success({ windows: [{ usedPercent: 36 }, { usedPercent: null }] }), 64],
    ['antigravity', success({ groups: [{ buckets: [{ remainingFraction: 0.25 }] }] }), 25],
    ['codex', success({ windows: [{ usedPercent: 10 }, { usedPercent: 83 }] }), 17],
    ['xai', success({ billing: { mode: 'billing', periodType: 'weekly', usagePercent: 75 } }), 25],
    ['kimi', success({ rows: [{ used: 15, limit: 20 }] }), 25],
    ['devin', success({ windows: [{ remainingPercent: 20 }, { remainingPercent: 6 }] }), 6],
    ['copilot', success({ data: { percentRemaining: 64.5 } }), 64.5],
    ['meta', success({ data: { windows: [{ usedPercent: 100 }, { usedPercent: null }] } }), 0],
    ['plugin', success({ groups: [{ buckets: [{ remainingFraction: 0.5 }] }] }), 50],
  ];

  for (const [provider, quota, expected] of cases) {
    test(`reads ${provider} availability in the provider's units`, () => {
      expect(lowestRemaining(provider, quota)).toBe(expected);
    });
  }

  test('distinguishes depleted, unknown, failed and stale readings', () => {
    const claude = entry('claude', 'synthetic-claude.json');
    const codex = entry('codex', 'synthetic-depleted.json');
    const unknown = entry('codex', 'synthetic-unknown.json');
    const failed = entry('codex', 'synthetic-failed.json');
    const quotas = new Map<QuotaFileEntry, QuotaCardState>([
      [claude, success({ stale: true, windows: [{ usedPercent: 0 }] })],
      [codex, success({ windows: [{ usedPercent: 100 }] })],
      [unknown, success({ windows: [{ usedPercent: NaN }] })],
      [failed, { status: 'error' }],
    ]);

    expect(
      summarizeProviderQuotas([claude, codex, unknown, failed], (row) => quotas.get(row))
    ).toEqual([
      { type: 'claude', provider: 'claude', remaining: [null], lowest: null, reported: 0 },
      { type: 'codex', provider: 'codex', remaining: [0, null, null], lowest: 0, reported: 1 },
    ]);
  });

  test('summarizes plugin-backed providers independently', () => {
    const first = entry('plugin', 'first.json');
    const second = entry('plugin', 'second.json');
    first.file.quotaProvider = 'first-provider';
    second.file.quotaProvider = 'second-provider';
    const summaries = summarizeProviderQuotas([first, second], () => undefined);

    expect(summaries.map(({ provider, remaining }) => [provider, remaining])).toEqual([
      ['first-provider', [null]],
      ['second-provider', [null]],
    ]);
  });

  test('does not reinterpret spend caps, reset credits or an empty Kimi window as quota', () => {
    expect(
      lowestRemaining(
        'xai',
        success({ billing: { mode: 'billing', periodType: 'monthly', usedPercent: 90 } })
      )
    ).toBeNull();
    expect(
      lowestRemaining('codex', success({ windows: [], rateLimitResetCreditsAvailableCount: 2 }))
    ).toBeNull();
    expect(lowestRemaining('kimi', success({ rows: [{ used: 0, limit: 0 }] }))).toBeNull();
  });
});
