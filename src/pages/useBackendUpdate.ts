import { useEffect, useState } from 'react';
import { apiClient } from '@/services/api';
import { useAuthStore, useNotificationStore } from '@/stores';
import { useTranslation } from 'react-i18next';
import { useDesktopBackend } from '@/features/dashboard/desktopBackend';
import { useReleaseUpdates } from '@/features/dashboard/releaseUpdatesContext';
import {
  appIsUpdating,
  backendIsBusy,
  backendIsUpdating,
  isManagedBackendTarget,
} from '@/features/dashboard/desktopBackendBridge';

export function useBackendUpdate() {
  const { t } = useTranslation();
  const { apiBase, managementKey, connectionStatus } = useAuthStore();
  const showNotification = useNotificationStore((state) => state.showNotification);
  const desktop = useDesktopBackend();
  const managed = isManagedBackendTarget(apiBase) ? desktop : null;
  const release = useReleaseUpdates().backend;
  const [changing, setChanging] = useState(false);
  const state = managed?.status;
  const busy = changing || backendIsUpdating(state);
  const appBusy = appIsUpdating(state);
  const isSameCredentials = () => {
    const auth = useAuthStore.getState();
    return auth.apiBase === apiBase && auth.managementKey === managementKey;
  };

  useEffect(() => {
    setChanging(false);
  }, [apiBase, managementKey]);

  const check = async () => {
    try {
      await release.check();
    } catch {
      if (isSameCredentials()) showNotification(t('system_info.version_check_error'), 'error');
    }
  };

  const change = async (action: 'install' | 'restore') => {
    if (
      !managed ||
      !state?.available ||
      !managementKey ||
      connectionStatus !== 'connected' ||
      backendIsBusy(state) ||
      appBusy ||
      busy
    )
      return;
    const revision = apiClient.getConnectionRevision();
    const isCurrent = () => revision === apiClient.getConnectionRevision();
    setChanging(true);
    try {
      await managed.changeBuild(action, action === 'install' ? release.available : undefined);
    } catch {
      if (isCurrent()) showNotification(t('system_info.backend_update_failed'), 'error');
    } finally {
      // A fast transition can refresh the same session's API revision before the bridge responds.
      if (isSameCredentials()) setChanging(false);
    }
  };

  return {
    current: release.current,
    available: release.available,
    state,
    checkState: release.state,
    check,
    busy,
    canInstall: Boolean(
      state?.available && !backendIsBusy(state) && !appBusy && connectionStatus === 'connected'
    ),
    change,
  };
}
