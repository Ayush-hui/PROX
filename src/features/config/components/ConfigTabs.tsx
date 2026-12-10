import { useRef, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { TabStrip } from '@/components/ui/TabStrip';
import {
  CONFIG_TAB_ICONS,
  CONFIG_TAB_IDS,
  configPanelDomId,
  configTabDomId,
  type ConfigTabId,
} from '../constants';
import styles from './ConfigTabs.module.scss';

export type ConfigTabsProps = {
  active: ConfigTabId;
  /** 每 tab 校验错误数（uiState.countSectionErrors 的产物），>0 显示失败色徽章。 */
  errorCounts: Partial<Record<ConfigTabId, number>>;
  /** 有待保存修改的 tabs（uiState.resolveDirtyTabs 的产物），显示琥珀脏点。 */
  dirtyTabs: ReadonlySet<ConfigTabId>;
  disabled?: boolean;
  onChange: (id: ConfigTabId) => void;
};

/**
 * 分区 tabs：安静的下划线式（与提供商 tabs 同语汇），图标 + 标签 + 错误徽章 + 脏点。
 * 「常用」是首 tab；tab 切换是高频操作，零动画。
 */
export function ConfigTabs({
  active,
  errorCounts,
  dirtyTabs,
  disabled = false,
  onChange,
}: ConfigTabsProps) {
  const { t } = useTranslation();
  const buttonRefs = useRef<Partial<Record<ConfigTabId, HTMLButtonElement | null>>>({});

  const handleKeyDown = (event: KeyboardEvent<HTMLButtonElement>) => {
    const count = CONFIG_TAB_IDS.length;
    const currentIndex = CONFIG_TAB_IDS.indexOf(active);
    let nextIndex = -1;
    if (event.key === 'ArrowRight') nextIndex = (currentIndex + 1) % count;
    else if (event.key === 'ArrowLeft') nextIndex = (currentIndex - 1 + count) % count;
    else if (event.key === 'Home') nextIndex = 0;
    else if (event.key === 'End') nextIndex = count - 1;
    if (nextIndex < 0) return;
    event.preventDefault();
    const nextId = CONFIG_TAB_IDS[nextIndex];
    onChange(nextId);
    buttonRefs.current[nextId]?.focus({ preventScroll: true });
  };

  return (
    <TabStrip
      className={styles.tabs}
      role="tablist"
      ariaLabel={t('config_management.title')}
      labels={{
        previous: t('config_management.scroll_previous_section'),
        next: t('config_management.scroll_next_section'),
      }}
      selectedId={configTabDomId(active)}
    >
      {CONFIG_TAB_IDS.map((id) => {
        const Icon = CONFIG_TAB_ICONS[id];
        const isActive = active === id;
        const errorCount = errorCounts[id] ?? 0;
        const isDirty = dirtyTabs.has(id);
        const tabLabel = t(`config_management.visual.sections.${id}.title`);
        const accessibleLabel = [
          tabLabel,
          errorCount > 0 ? t('config_management.meta_errors', { count: errorCount }) : null,
          isDirty ? t('config_management.status_dirty_short') : null,
        ]
          .filter(Boolean)
          .join(', ');

        return (
          <button
            key={id}
            ref={(node) => {
              buttonRefs.current[id] = node;
            }}
            type="button"
            role="tab"
            id={configTabDomId(id)}
            aria-selected={isActive}
            aria-controls={configPanelDomId(id)}
            aria-label={accessibleLabel}
            tabIndex={isActive ? 0 : -1}
            className={`${styles.tab} ${isActive ? styles.tabActive : ''}`}
            disabled={disabled}
            onClick={() => onChange(id)}
            onKeyDown={handleKeyDown}
          >
            <Icon size={15} className={styles.tabGlyph} />
            <span className={styles.tabLabel}>{tabLabel}</span>
            {errorCount > 0 ? (
              <span className={styles.tabBadge} aria-hidden="true">
                {errorCount}
              </span>
            ) : null}
            {isDirty ? <span className={styles.tabDirtyDot} aria-hidden="true" /> : null}
          </button>
        );
      })}
    </TabStrip>
  );
}
