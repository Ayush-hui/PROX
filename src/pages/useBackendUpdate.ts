import { useEffect, useState } from 'react';
import { apiClient, versionApi } from '@/services/api';
import { useAuthStore, useNotificationStore } from '@/stores';
import { compareVersions } from '@/utils/compareVersions';
import { useTranslation } from 'react-i18next';
import { useDesktopBackend } from '@/features/dashboard/desktopBackend';
import {
  backendIsBusy,
  backendIsUpdating,
  isManagedBackendTarget,
} from '@/features/dashboard/desktopBackendBridge';

export function useBackendUpdate() {
  const { t } = useTranslation();
  const { apiBase, managementKey, serverVersion, connectionStatus } = useAuthStore();
  const showNotification = useNotificationStore((state) => state.showNotification);
  const desktop = useDesktopBackend();
  const managed = isManagedBackendTarget(apiBase) ? desktop : null;
  const [checking, setChecking] = useState(false);
  const [latest, setLatest] = useState('');
  const [changing, setChanging] = useState(false);
  const state = managed?.status;
  const busy = changing || backendIsUpdating(state);
  const isSameCredentials = () => {
    const auth = useAuthStore.getState();
    return auth.apiBase === apiBase && auth.managementKey === managementKey;
  };

  useEffect(() => {
    setLatest('');
    setChecking(false);
    setChanging(false);
  }, [apiBase, managementKey]);

  const current = state?.version ?? serverVersion;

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
      if (isSameCredentials()) setChecking(false);
    }
  };

  const change = async (action: 'install' | 'restore') => {
    if (
      !managed ||
      !state?.available ||
      !managementKey ||
      connectionStatus !== 'connected' ||
      backendIsBusy(state) ||
      busy
    )
      return;
    const revision = apiClient.getConnectionRevision();
    const isCurrent = () => revision === apiClient.getConnectionRevision();
    setChanging(true);
    try {
      const next = await managed.changeBuild(action, action === 'install' ? latest : undefined);
      if (!isCurrent()) return;
      if (backendIsUpdating(next) || next.phase === 'updated' || next.phase === 'restored') {
        setLatest('');
      }
    } catch {
      if (isCurrent()) showNotification(t('system_info.backend_update_failed'), 'error');
    } finally {
      // A fast transition can refresh the same session's API revision before the bridge responds.
      if (isSameCredentials()) setChanging(false);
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
      state?.available && !backendIsBusy(state) && connectionStatus === 'connected'
    ),
    change,
  };
}
