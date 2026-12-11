import { useEffect, useRef, useState, type PropsWithChildren } from 'react';
import { useTranslation } from 'react-i18next';
import { apiClient } from '@/services/api';
import {
  useAuthStore,
  useConfigStore,
  useModelsStore,
  useNotificationStore,
  useQuotaStore,
} from '@/stores';
import {
  appIsUpdating,
  backendIsBusy,
  getDesktopBridge,
  isManagedBackendTarget,
  requestBackend,
  type BackendStatus,
} from './desktopBackendBridge';
import { DesktopBackendContext, type DesktopBackend } from './desktopBackend';

function useManagedConnection(status: BackendStatus | undefined, local: boolean) {
  const previous = useRef<{ available: boolean; version: string | null } | null>(null);
  const available = status?.available;
  const version = status?.version ?? null;
  useEffect(() => {
    if (!local) {
      previous.current = null;
      return;
    }
    if (available === undefined) return;
    const last = previous.current;
    previous.current = { available, version };
    if (available && (!last || (last.available && last.version === version))) return;
    if (!available && last?.available === false) return;

    // Invalidate outstanding requests and caches without discarding the signed-in desktop session.
    const { apiBase, managementKey } = useAuthStore.getState();
    apiClient.setConfig({ apiBase, managementKey }, { newSession: true });
    useConfigStore.getState().clearCache();
    useModelsStore.getState().clearCache();
    useQuotaStore.getState().clearQuotaCache();
    useQuotaStore.getState().clearCodexCreditOverageOperations();
    useAuthStore.setState({
      connectionStatus: available ? 'connecting' : 'disconnected',
      supportsPlugin: false,
      serverVersion: null,
      serverBuildDate: null,
    });
    if (available) {
      const revision = apiClient.getConnectionRevision();
      const refresh = async () => {
        let connected = false;
        try {
          await useConfigStore.getState().fetchConfig(true);
          connected = true;
        } catch {
          // The API client handles rejected credentials through its usual 401 flow.
        }
        if (revision === apiClient.getConnectionRevision()) {
          useAuthStore.setState({ connectionStatus: connected ? 'connected' : 'error' });
        }
      };
      void refresh();
    }
  }, [available, local, version]);
}

export function DesktopBackendProvider({ children }: PropsWithChildren) {
  const { t } = useTranslation();
  const showNotification = useNotificationStore((state) => state.showNotification);
  const apiBase = useAuthStore((state) => state.apiBase);
  const isAuthenticated = useAuthStore((state) => state.isAuthenticated);
  const key = useAuthStore((state) => state.managementKey);
  const webview = getDesktopBridge();
  const [status, setStatus] = useState<BackendStatus>();
  const [sending, setSending] = useState(false);
  const commandPending = useRef(false);
  const local = Boolean(webview && isAuthenticated && isManagedBackendTarget(apiBase));
  useManagedConnection(status, local);

  useEffect(() => {
    if (!webview) return;
    let active = true;
    let timer: number;
    const poll = async () => {
      try {
        const next = await requestBackend(webview, 'status');
        if (active) setStatus(next);
      } catch {
        // A suspended WebView can resume polling after it is shown again.
      } finally {
        if (active) timer = window.setTimeout(poll, 1000);
      }
    };
    void poll();
    return () => {
      active = false;
      window.clearTimeout(timer);
    };
  }, [webview]);

  const canCompleteSetup = local && status?.setupComplete === false && status.available;
  useEffect(() => {
    if (webview && canCompleteSetup && key) {
      void requestBackend(webview, 'complete-setup', undefined, key).catch(() => undefined);
    }
  }, [webview, canCompleteSetup, key]);

  if (!webview) return children;

  const command = async (action: 'start' | 'quit') => {
    if (commandPending.current || !status || backendIsBusy(status) || appIsUpdating(status)) return;
    commandPending.current = true;
    setSending(true);
    try {
      setStatus(await requestBackend(webview, action));
    } catch {
      showNotification(t('dashboard.desktop_proxy_unavailable'), 'error');
    } finally {
      commandPending.current = false;
      setSending(false);
    }
  };

  const changeBuild: DesktopBackend['changeBuild'] = async (action, version) => {
    if (
      !local ||
      !key ||
      useAuthStore.getState().apiBase !== apiBase ||
      useAuthStore.getState().managementKey !== key
    ) {
      throw new Error('The management connection changed.');
    }
    const next = await requestBackend(webview, action, version, key);
    setStatus(next);
    return next;
  };

  const updateCommand: DesktopBackend['updateCommand'] = async (action, version) => {
    const next = await requestBackend(webview, action, version);
    setStatus(next);
    return next;
  };

  return (
    <DesktopBackendContext.Provider
      value={{ status, sending, command, changeBuild, updateCommand }}
    >
      {children}
    </DesktopBackendContext.Provider>
  );
}
