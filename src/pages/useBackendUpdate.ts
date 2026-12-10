import { useEffect, useState } from 'react';
import { apiClient, versionApi } from '@/services/api';
import { useAuthStore, useConfigStore, useNotificationStore } from '@/stores';
import { compareVersions } from '@/utils/compareVersions';
import { useTranslation } from 'react-i18next';

type Phase =
  | 'starting'
  | 'ready'
  | 'downloading'
  | 'restarting'
  | 'updated'
  | 'restored'
  | 'recovered'
  | 'failed'
  | 'offline';

type BackendStatus = {
  phase: Phase;
  version: string | null;
  canRestore: boolean;
  error: string | null;
};

type WebView = Pick<EventTarget, 'addEventListener' | 'removeEventListener'> & {
  postMessage: (message: object) => void;
};

type Action = 'status' | 'install' | 'restore';
const channel = 'prox-backend';

function getBridge(apiBase: string) {
  if (typeof window === 'undefined' || apiBase !== window.location.origin) return;
  const webview = (window as Window & { chrome?: { webview?: WebView } }).chrome?.webview;
  if (webview?.postMessage) return webview;
}

function request(webview: WebView, action: Action, version?: string, key?: string) {
  const id = crypto.getRandomValues(new Uint32Array(1))[0] % 2_147_483_647 || 1;
  return new Promise<BackendStatus>((resolve, reject) => {
    const receive = (event: Event) => {
      const data = (event as MessageEvent).data;
      if (data?.channel !== channel || data.id !== id || !data.state) return;
      cleanup();
      resolve(data.state as BackendStatus);
    };
    const timeout = window.setTimeout(() => {
      cleanup();
      reject(new Error('PROX desktop did not respond.'));
    }, 3000);
    const cleanup = () => {
      window.clearTimeout(timeout);
      webview.removeEventListener('message', receive);
    };
    webview.addEventListener('message', receive);
    try {
      webview.postMessage({ channel, id, action, version, key });
    } catch (error) {
      cleanup();
      reject(error);
    }
  });
}

function isBusy(state?: BackendStatus) {
  return state?.phase === 'downloading' || state?.phase === 'restarting';
}

export function useBackendUpdate() {
  const { t } = useTranslation();
  const { apiBase, managementKey, serverVersion, connectionStatus } = useAuthStore();
  const fetchConfig = useConfigStore((state) => state.fetchConfig);
  const showNotification = useNotificationStore((state) => state.showNotification);
  const [checking, setChecking] = useState(false);
  const [latest, setLatest] = useState('');
  const [state, setState] = useState<BackendStatus>();
  const [changing, setChanging] = useState(false);
  const webview = getBridge(apiBase);
  const busy = changing || isBusy(state);

  useEffect(() => {
    setLatest('');
    setState(undefined);
    setChecking(false);
    setChanging(false);
  }, [apiBase, managementKey]);

  useEffect(() => {
    if (!webview) return;
    let active = true;
    let timer: number;
    let delay = 1000;
    const poll = async () => {
      try {
        const next = await request(webview, 'status');
        if (!active) return;
        setState(next);
        delay = 1000;
        if (!changing && !isBusy(next)) return;
      } catch {
        delay = Math.min(delay * 2, 8000);
      }
      if (active) timer = window.setTimeout(poll, delay);
    };
    void poll();
    return () => {
      active = false;
      window.clearTimeout(timer);
    };
  }, [webview, apiBase, managementKey, changing]);

  const managedVersion = webview ? state?.version : null;
  const current = managedVersion ?? serverVersion;
  // A route reopened after the restart can catch up with the running backend.
  useEffect(() => {
    if (!busy && managedVersion && compareVersions(managedVersion, serverVersion) !== 0) {
      void fetchConfig(true).catch(() => {});
    }
  }, [busy, fetchConfig, managedVersion, serverVersion]);

  const check = async () => {
    const revision = apiClient.getConnectionRevision();
    const isCurrent = () => revision === apiClient.getConnectionRevision();
    setChecking(true);
    setLatest('');
    try {
      const data = await versionApi.checkLatest();
      if (!isCurrent()) return;
      const value = data?.['latest-version'] ?? data?.latest_version ?? data?.latest;
      if (typeof value !== 'string' || !value) {
        showNotification(t('system_info.version_check_error'), 'error');
        return;
      }
      const comparison = compareVersions(value, current);
      if (comparison === null) {
        showNotification(t('system_info.version_current_missing'), 'warning');
      } else if (comparison > 0) {
        setLatest(value);
      } else {
        showNotification(t('system_info.version_is_latest'), 'success');
      }
    } catch {
      if (isCurrent()) showNotification(t('system_info.version_check_error'), 'error');
    } finally {
      if (isCurrent()) setChecking(false);
    }
  };

  const change = async (action: 'install' | 'restore') => {
    if (!webview || !managementKey || connectionStatus !== 'connected' || busy) return;
    const revision = apiClient.getConnectionRevision();
    const isCurrent = () => revision === apiClient.getConnectionRevision();
    setChanging(true);
    try {
      const next = await request(
        webview,
        action,
        action === 'install' ? latest : undefined,
        managementKey
      );
      if (!isCurrent()) return;
      setState(next);
      if (isBusy(next) || next.phase === 'updated' || next.phase === 'restored') setLatest('');
    } catch {
      if (isCurrent()) showNotification(t('system_info.backend_update_failed'), 'error');
    } finally {
      if (isCurrent()) setChanging(false);
    }
  };

  return {
    current,
    available: compareVersions(latest, current) === 1 ? latest : '',
    state,
    checking,
    check,
    busy,
    canInstall: Boolean(
      webview && state && state.phase !== 'offline' && connectionStatus === 'connected'
    ),
    change,
  };
}
