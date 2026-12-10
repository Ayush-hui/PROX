import { useTranslation } from 'react-i18next';
import { googleAccountsUrl } from '@/services/api/antigravityValidation';
import { resolveQuotaErrorMessage } from '@/utils/quota';
import type { QuotaCardState } from '../providers';

export function QuotaErrorMessage({
  quota,
  i18nPrefix,
  masked = false,
}: {
  quota: QuotaCardState;
  i18nPrefix: string;
  masked?: boolean;
}) {
  const { t } = useTranslation();
  const fallback = (!masked && quota.error) || t('common.unknown_error');
  let message: string;
  if (quota.resetReason) {
    message = t(`codex_quota.${quota.resetReason}`);
  } else if (quota.validation) {
    message = masked ? t('antigravity_quota.verify_account') : fallback;
  } else {
    message = resolveQuotaErrorMessage(t, quota.errorStatus, fallback);
  }
  const href = googleAccountsUrl(quota.validation?.url);
  return (
    <>
      {t(`${i18nPrefix}.load_failed`, { message })}
      {href && (
        <>
          {' '}
          <a
            style={{ textDecoration: 'underline' }}
            href={href}
            target="_blank"
            rel="noopener noreferrer"
          >
            {t('quota_management.open_verification_link')}
          </a>
        </>
      )}
    </>
  );
}
