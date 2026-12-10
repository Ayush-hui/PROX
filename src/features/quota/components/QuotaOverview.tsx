import { useTranslation } from 'react-i18next';
import { getTypeLabel } from '@/features/authFiles/constants';
import { type ProviderQuotaSummary } from '../summary';
import { QuotaMeter } from './QuotaMeter';
import { bindQuotaClasses } from '../types';
import bodyStyles from './QuotaBody.module.scss';
import styles from './QuotaOverview.module.scss';

const quotaClasses = bindQuotaClasses(bodyStyles, 'QuotaBody.module.scss');

export function QuotaOverview({ summaries }: { summaries: ProviderQuotaSummary[] }) {
  const { t, i18n } = useTranslation();
  if (summaries.length === 0) return null;
  const percent = new Intl.NumberFormat(i18n.resolvedLanguage, {
    style: 'percent',
    maximumFractionDigits: 1,
  });

  return (
    <section className={styles.overview} aria-label={t('quota_management.provider_summary')}>
      {summaries.map((summary) => (
        <article key={`${summary.type}:${summary.provider}`} className={styles.summary}>
          <header className={styles.heading}>
            <h2>{getTypeLabel(t, summary.provider)}</h2>
            <span>
              {t('quota_management.reported_count', {
                reported: summary.reported,
                total: summary.remaining.length,
              })}
            </span>
          </header>
          <div className={styles.reading}>
            <span className={styles.value}>
              {summary.lowest === null
                ? t('quota_management.quota_unreported')
                : percent.format(summary.lowest / 100)}
            </span>
            {summary.lowest !== null && <span>{t('quota_management.lowest_remaining')}</span>}
          </div>
          <div className={styles.segments} aria-hidden="true">
            {summary.remaining.map((value, index) => (
              <div key={index} data-depleted={value === 0 ? '' : undefined}>
                <QuotaMeter percent={value} classes={quotaClasses} />
              </div>
            ))}
          </div>
        </article>
      ))}
    </section>
  );
}
