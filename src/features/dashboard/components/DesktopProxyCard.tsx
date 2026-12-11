import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '@/components/ui/Button';
import { optionalLocalStorage } from '@/services/storage/optionalLocalStorage';
import { useDesktopBackend } from '../desktopBackend';
import {
  appIsUpdating,
  backendIsBusy,
  backendIsUpdating,
  isManagedBackendTarget,
} from '../desktopBackendBridge';
import styles from './DesktopProxyCard.module.scss';

const guideStorageKey = 'prox-desktop-first-run-seen';

export function DesktopProxyCard({
  apiBase,
  onLoginScreen = false,
}: {
  apiBase: string;
  onLoginScreen?: boolean;
}) {
  const { t } = useTranslation();
  const desktop = useDesktopBackend();
  const titleId = useId();
  const [seenGuide, setSeenGuide] = useState(
    () => optionalLocalStorage.getItem(guideStorageKey) === 'true'
  );
  const state = desktop?.status;
  if (!desktop || !state || !isManagedBackendTarget(apiBase)) return null;
  if (onLoginScreen && state.available && !state.lifecycleError) return null;

  const busy = backendIsBusy(state) || appIsUpdating(state);
  const quitting = state.running || state.phase === 'stopping';
  const showGuide = !onLoginScreen && !seenGuide;
  const statusLabel =
    state.phase === 'starting'
      ? t('dashboard.desktop_proxy_starting')
      : state.phase === 'stopping'
        ? t('dashboard.desktop_proxy_stopping')
        : backendIsUpdating(state)
          ? t('dashboard.desktop_proxy_updating')
          : state.available
            ? t('dashboard.desktop_proxy_running')
            : state.running
              ? t('dashboard.desktop_proxy_unavailable')
              : t('dashboard.desktop_proxy_stopped');

  return (
    <section className={styles.card} aria-labelledby={titleId}>
      <div className={styles.section}>
        <div className={styles.row}>
          <div>
            <h2 id={titleId} className={styles.title}>
              CLIProxyAPI
            </h2>
            <p className={styles.status} role="status">
              {statusLabel}
            </p>
          </div>
          <Button
            className={styles.control}
            disabled={busy || desktop.sending}
            variant={quitting ? 'secondary' : 'primary'}
            onClick={() => void desktop.command(quitting ? 'quit' : 'start')}
          >
            {t(quitting ? 'dashboard.desktop_proxy_quit' : 'dashboard.desktop_proxy_start')}
          </Button>
        </div>
        {state.lifecycleError && (
          <p className={styles.error} role="alert">
            {state.lifecycleError}
          </p>
        )}
      </div>
      {showGuide && (
        <div className={styles.section}>
          <h3 className={styles.title}>{t('dashboard.desktop_guide_title')}</h3>
          <ul className={styles.guide}>
            <li>{t('dashboard.desktop_guide_start')}</li>
            <li>{t('dashboard.desktop_guide_open')}</li>
            <li>{t('dashboard.desktop_guide_hide')}</li>
            <li>{t('dashboard.desktop_guide_quit')}</li>
          </ul>
          <Button
            className={styles.control}
            variant="secondary"
            onClick={() => {
              optionalLocalStorage.setItem(guideStorageKey, 'true');
              setSeenGuide(true);
            }}
          >
            {t('dashboard.desktop_guide_done')}
          </Button>
        </div>
      )}
    </section>
  );
}
