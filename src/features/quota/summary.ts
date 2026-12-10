import type {
  AntigravityQuotaState,
  ClaudeQuotaState,
  CodexQuotaState,
  CopilotQuotaState,
  DevinQuotaState,
  KimiQuotaState,
  MetaQuotaState,
  XaiQuotaState,
} from '@/types';
import { quotaProviderLabelType, type QuotaFileEntry } from './logic';
import type { QuotaCardState } from './providers';
import type { QuotaProviderType } from './providers/types';

const remainingFromUsed = (used: number | null | undefined) => (used == null ? null : 100 - used);

/** The most constrained reported rate limit on one credential. Spend limits and reset
 * credits live in the provider details, since neither measures remaining rate-limit quota. */
export function lowestRemaining(
  provider: QuotaProviderType,
  quota: QuotaCardState | undefined
): number | null {
  if (quota?.status !== 'success') return null;
  const percentages = (() => {
    switch (provider) {
      case 'claude': {
        const state = quota as ClaudeQuotaState;
        return state.stale
          ? []
          : state.windows.map((window) => remainingFromUsed(window.usedPercent));
      }
      case 'codex':
        return (quota as CodexQuotaState).windows.map((window) =>
          remainingFromUsed(window.usedPercent)
        );
      case 'antigravity':
      case 'plugin':
        return (quota as AntigravityQuotaState).groups.flatMap((group) =>
          group.buckets.map((bucket) => bucket.remainingFraction * 100)
        );
      case 'devin':
        return (quota as DevinQuotaState).windows.map((window) => window.remainingPercent);
      case 'copilot':
        return [(quota as CopilotQuotaState).data?.percentRemaining];
      case 'meta':
        return ((quota as MetaQuotaState).data?.windows ?? []).map((window) =>
          remainingFromUsed(window.usedPercent)
        );
      case 'kimi':
        return (quota as KimiQuotaState).rows.map(({ limit, used }) => {
          if (!Number.isFinite(limit) || !Number.isFinite(used)) return null;
          return limit > 0 ? Math.round(((limit - used) / limit) * 100) : used > 0 ? 0 : null;
        });
      case 'xai': {
        const billing = (quota as XaiQuotaState).billing;
        return billing?.mode === 'billing' && billing.periodType === 'weekly'
          ? [remainingFromUsed(billing.usagePercent)]
          : [];
      }
    }
  })();

  let lowest: number | null = null;
  for (const percent of percentages) {
    if (typeof percent !== 'number' || !Number.isFinite(percent)) continue;
    const bounded = Math.max(0, Math.min(100, percent));
    lowest = lowest === null ? bounded : Math.min(lowest, bounded);
  }
  return lowest;
}

export interface ProviderQuotaSummary {
  type: QuotaProviderType;
  provider: string;
  remaining: (number | null)[];
  lowest: number | null;
  reported: number;
}

export function summarizeProviderQuotas(
  entries: QuotaFileEntry[],
  quotaFor: (entry: QuotaFileEntry) => QuotaCardState | undefined
): ProviderQuotaSummary[] {
  const summaries = new Map<string, ProviderQuotaSummary>();
  for (const entry of entries) {
    const provider = quotaProviderLabelType(entry);
    const key = `${entry.type}:${provider}`;
    let summary = summaries.get(key);
    if (!summary) {
      summary = { type: entry.type, provider, remaining: [], lowest: null, reported: 0 };
      summaries.set(key, summary);
    }
    const remaining = lowestRemaining(entry.type, quotaFor(entry));
    summary.remaining.push(remaining);
    if (remaining !== null) {
      summary.reported += 1;
      summary.lowest = summary.lowest === null ? remaining : Math.min(remaining, summary.lowest);
    }
  }
  return [...summaries.values()];
}
