import { ProviderArtwork } from '@/components/common/ProviderArtwork';
import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { IconFilterAll } from '@/components/ui/icons';
import { TabStrip, type TabStripLabels } from '@/components/ui/TabStrip';
import {
  getAuthFileIcon,
  getThemeSurfaceIconBackground,
  getTypeLabel,
  isThemeSurfaceIconProvider,
  type ResolvedTheme,
} from '@/features/authFiles/constants';
import { scrollProviderTabs } from './providerTabsWheel';
import styles from './ProviderTabs.module.scss';

export type ProviderTabsProps = {
  types: string[];
  counts: Record<string, number>;
  active: string;
  resolvedTheme: ResolvedTheme;
  onChange: (type: string) => void;
  ariaLabel?: string;
  scrollLabels?: TabStripLabels;
};

/**
 * 提供商过滤 tabs：水平排布，支持鼠标滚轮与触屏横向滚动。
 * 品牌色只出现在图标上，激活态是文字 + 2px 墨色下划线。
 */
export function ProviderTabs({
  types,
  counts,
  active,
  resolvedTheme,
  onChange,
  ariaLabel,
  scrollLabels,
}: ProviderTabsProps) {
  const { t } = useTranslation();
  const tabsRef = useRef<HTMLDivElement>(null);
  const usesArrows = Boolean(scrollLabels);

  useEffect(() => {
    const strip = tabsRef.current;
    if (!strip) return;
    const onWheel = (event: WheelEvent) => scrollProviderTabs(strip, event);
    // React delegates wheel events passively; use a local listener to prevent page scrolling.
    strip.addEventListener('wheel', onWheel, { passive: false });
    return () => strip.removeEventListener('wheel', onWheel);
  }, [usesArrows]);

  const label = ariaLabel ?? t('auth_files.filter_all');
  const tabs = types.map((type) => {
    const isActive = active === type;
    const label = type === 'all' ? t('auth_files.filter_all') : getTypeLabel(t, type);
    const iconSrc = type === 'all' ? null : getAuthFileIcon(type, resolvedTheme);

    return (
      <button
        key={type}
        type="button"
        className={`${styles.tab} ${isActive ? styles.tabActive : ''}`}
        aria-pressed={isActive}
        onClick={() => onChange(type)}
      >
        {type === 'all' ? (
          <IconFilterAll className={styles.tabGlyph} size={15} />
        ) : (
          <span
            className={styles.tabIconWrap}
            style={
              // 与 AI 提供商界面一致：Kimi 图标底座随主题切换颜色
              isThemeSurfaceIconProvider(type)
                ? { background: getThemeSurfaceIconBackground(resolvedTheme) }
                : undefined
            }
          >
            <ProviderArtwork provider={type} src={iconSrc} className={styles.tabIcon}>
              <span className={styles.tabIconFallback}>{label.slice(0, 1).toUpperCase()}</span>
            </ProviderArtwork>
          </span>
        )}
        <span className={styles.tabLabel}>{label}</span>
        <span className={styles.tabCount}>{counts[type] ?? 0}</span>
      </button>
    );
  });

  if (scrollLabels) {
    return (
      <TabStrip role="group" ariaLabel={label} labels={scrollLabels} className={styles.tabs}>
        {tabs}
      </TabStrip>
    );
  }

  return (
    <div ref={tabsRef} className={styles.tabs} role="group" aria-label={label}>
      {tabs}
    </div>
  );
}
