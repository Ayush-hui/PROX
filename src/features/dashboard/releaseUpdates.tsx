import { useEffect, useMemo, useRef, useState, type PropsWithChildren } from 'react';
import { apiClient, versionApi } from '@/services/api';
import { useAuthStore } from '@/stores';
import { compareVersions } from '@/utils/compareVersions';
import { normalizeApiBase } from '@/utils/connection';
import { useDesktopBackend } from './desktopBackend';
import { isManagedBackendTarget, type ReleaseCheck } from './desktopBackendBridge';
import { ReleaseUpdatesContext } from './releaseUpdatesContext';

const checkIntervalMs = 6 * 60 * 60 * 1000;
const emptyCheck: ReleaseCheck = { checking: false, failed: false };

function availableRelease(check: ReleaseCheck, current?: string | null) {
  return compareVersions(check.latest, current) === 1 ? (check.latest ?? '') : '';
}

async function latestProxRelease() {
  const response = await fetch('https://api.github.com/repos/Ayush-hui/PROX/releases/latest', {
    headers: { Accept: 'application/vnd.github+json' },
    signal: AbortSignal.timeout(20_000),
  });
  if (!response.ok) throw new Error('PROX release information is unavailable.');
  const release = (await response.json()) as {
    tag_name?: unknown;
    draft?: boolean;
    prerelease?: boolean;
  };
  if (
    release.draft ||
    release.prerelease ||
    typeof release.tag_name !== 'string' ||
    !/^v\d+\.\d+\.\d+$/.test(release.tag_name)
  )
    throw new Error('The latest stable PROX version is unavailable.');
  return release.tag_name;
}

async function latestBackendRelease() {
  const data = await versionApi.checkLatest();
  const value = data?.['latest-version'] ?? data?.latest_version ?? data?.latest;
  if (typeof value !== 'string' || compareVersions(value, value) !== 0) {
    throw new Error('The latest CLIProxyAPI version is unavailable.');
  }
  return value;
}

function backendCheckScope(apiBase: string) {
  try {
    const url = new URL(normalizeApiBase(apiBase));
    return `${url.origin}${url.pathname.replace(/\/+$/, '')}`;
  } catch {
    return '';
  }
}

function readBrowserCheck(key: string): ReleaseCheck {
  try {
    const saved = JSON.parse(localStorage.getItem(key) || '{}') as Partial<ReleaseCheck>;
    return {
      latest: typeof saved.latest === 'string' ? saved.latest : null,
      lastChecked: typeof saved.lastChecked === 'string' ? saved.lastChecked : null,
      checking: false,
      failed: saved.failed === true,
    };
  } catch {
    return emptyCheck;
  }
}

function useBrowserCheck(product: 'prox' | 'backend', enabled: boolean, scope = '') {
  const key =
    product === 'prox' ? 'prox-release-check-prox' : `prox-release-check-backend:${scope}`;
  const saved = useMemo(() => readBrowserCheck(key), [key]);
  const [states, setStates] = useState<Record<string, ReleaseCheck>>({});
  const pending = useRef(new Map<string, { revision: number | null }>());
  const state = states[key] ?? saved;
  const publish = (next: ReleaseCheck) => setStates((current) => ({ ...current, [key]: next }));
  const check = async (force: boolean) => {
    if (!enabled) return;
    const revision = product === 'backend' ? apiClient.getConnectionRevision() : null;
    if (pending.current.get(key)?.revision === revision) return;
    const age = Date.now() - Date.parse(state.lastChecked ?? '');
    if (!force && age >= 0 && age < checkIntervalMs) return;
    const request = { revision };
    pending.current.set(key, request);
    const previous = { ...state, checking: false };
    publish({ ...previous, checking: true, failed: false });
    let result: ReleaseCheck;
    try {
      const latest = await (product === 'prox' ? latestProxRelease() : latestBackendRelease());
      result = {
        latest,
        lastChecked: new Date().toISOString(),
        checking: false,
        failed: false,
      };
    } catch {
      result = {
        ...previous,
        lastChecked: new Date().toISOString(),
        checking: false,
        failed: true,
      };
    }
    if (pending.current.get(key) !== request) return;
    pending.current.delete(key);
    if (revision !== null && revision !== apiClient.getConnectionRevision()) {
      publish(previous);
      return;
    }
    publish(result);
    try {
      localStorage.setItem(key, JSON.stringify(result));
    } catch {
      // Checking still works when storage is disabled.
    }
  };
  const currentCheck = useRef(check);

  useEffect(() => {
    currentCheck.current = check;
  });
  useEffect(() => {
    if (!enabled) return;
    const checkWhenActive = () => {
      if (document.visibilityState === 'visible') void currentCheck.current(false);
    };
    checkWhenActive();
    const timer = window.setInterval(checkWhenActive, 60_000);
    document.addEventListener('visibilitychange', checkWhenActive);
    return () => {
      window.clearInterval(timer);
      document.removeEventListener('visibilitychange', checkWhenActive);
    };
  }, [enabled, key]);
  return { state, check: () => check(true) };
}

export function ReleaseUpdatesProvider({ children }: PropsWithChildren) {
  const desktop = useDesktopBackend();
  const apiBase = useAuthStore((state) => state.apiBase);
  const serverVersion = useAuthStore((state) => state.serverVersion);
  const connected = useAuthStore((state) => state.connectionStatus === 'connected');
  const managed = Boolean(desktop && isManagedBackendTarget(apiBase));
  const browserBackend = backendCheckScope(apiBase);
  const webApp = useBrowserCheck('prox', !desktop);
  const webBackend = useBrowserCheck(
    'backend',
    !managed && connected && Boolean(browserBackend),
    browserBackend
  );
  const updates = desktop?.status?.updates;
  const appVersion =
    updates?.application.current === 'v0.0.0' || !updates
      ? __APP_VERSION__
      : updates.application.current;
  const backendVersion = (managed ? desktop?.status?.version : null) ?? serverVersion;
  const proxState = desktop ? (updates?.prox ?? emptyCheck) : webApp.state;
  const backendState = managed ? (updates?.backend ?? emptyCheck) : webBackend.state;

  return (
    <ReleaseUpdatesContext.Provider
      value={{
        prox: {
          current: appVersion,
          available: availableRelease(proxState, appVersion),
          state: proxState,
          check: desktop ? () => desktop.updateCommand('check-prox') : webApp.check,
        },
        backend: {
          current: backendVersion,
          available: availableRelease(backendState, backendVersion),
          state: backendState,
          check:
            managed && desktop ? () => desktop.updateCommand('check-backend') : webBackend.check,
        },
      }}
    >
      {children}
    </ReleaseUpdatesContext.Provider>
  );
}
