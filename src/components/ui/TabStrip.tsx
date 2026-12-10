import {
  useCallback,
  useId,
  useLayoutEffect,
  useRef,
  useState,
  type PropsWithChildren,
} from 'react';
import { IconChevronLeft } from '@/components/ui/icons';
import { prefersReducedMotion } from '@/hooks/motion';
import styles from './TabStrip.module.scss';

export type TabStripLabels = { previous: string; next: string };

type TabStripProps = PropsWithChildren<{
  role: 'tablist' | 'group';
  ariaLabel: string;
  labels: TabStripLabels;
  className?: string;
  selectedId?: string;
}>;

const EDGE_TOLERANCE = 1;

export function TabStrip({
  role,
  ariaLabel,
  labels,
  className,
  selectedId,
  children,
}: TabStripProps) {
  const id = useId();
  const viewportRef = useRef<HTMLDivElement>(null);
  const previousRef = useRef<HTMLButtonElement>(null);
  const nextRef = useRef<HTMLButtonElement>(null);
  const scrollTarget = useRef<number | null>(null);
  const outgoingFocus = useRef<HTMLButtonElement | null>(null);
  const [edges, setEdges] = useState({ previous: false, next: false });

  const measure = useCallback(() => {
    const viewport = viewportRef.current;
    if (!viewport) return;

    const { scrollLeft, scrollWidth, clientWidth } = viewport;
    const previous = scrollLeft > EDGE_TOLERANCE;
    const end = scrollWidth - clientWidth;
    const next = end - scrollLeft > EDGE_TOLERANCE;
    if (
      scrollTarget.current !== null &&
      (scrollTarget.current > end || Math.abs(scrollLeft - scrollTarget.current) <= EDGE_TOLERANCE)
    ) {
      scrollTarget.current = null;
    }

    const focused = document.activeElement;
    if ((focused === previousRef.current && !previous) || (focused === nextRef.current && !next)) {
      outgoingFocus.current = focused as HTMLButtonElement;
    }
    setEdges((current) =>
      previous === current.previous && next === current.next ? current : { previous, next }
    );
  }, []);

  const reveal = useCallback(
    (tab: HTMLElement) => {
      const viewport = viewportRef.current;
      if (!viewport || tab.parentElement !== viewport) return;

      const end = viewport.scrollWidth - viewport.clientWidth;
      if (end <= EDGE_TOLERANCE) return;
      const viewportBox = viewport.getBoundingClientRect();
      const tabBox = tab.getBoundingClientRect();
      const left = viewportBox.left + viewport.clientLeft;
      const right = left + viewport.clientWidth;
      const fadeWidth = previousRef.current?.parentElement?.getBoundingClientRect().width ?? 0;
      const previous = viewport.scrollLeft > EDGE_TOLERANCE;
      const next = end - viewport.scrollLeft > EDGE_TOLERANCE;
      const clipped =
        tabBox.left < left + (previous ? fadeWidth : 0) - EDGE_TOLERANCE ||
        tabBox.right > right - (next ? fadeWidth : 0) + EDGE_TOLERANCE;
      if (!clipped && scrollTarget.current === null) return;

      const center = tabBox.left + tabBox.width / 2;
      const viewportCenter = left + viewport.clientWidth / 2;
      const offset = clipped ? viewport.scrollLeft + center - viewportCenter : viewport.scrollLeft;
      scrollTarget.current = null;
      viewport.scrollTo({ left: offset, behavior: 'instant' });
      measure();
    },
    [measure]
  );

  useLayoutEffect(() => {
    const viewport = viewportRef.current;
    if (!viewport) return;

    const onResize = () => {
      const focused = document.activeElement;
      if (focused instanceof HTMLButtonElement && focused.matches(':focus-visible'))
        reveal(focused);
      measure();
    };
    const observer = new ResizeObserver(onResize);
    observer.observe(viewport);
    for (const tab of viewport.children) observer.observe(tab);
    onResize();
    return () => observer.disconnect();
  }, [measure, reveal]);

  useLayoutEffect(() => {
    const tab = selectedId ? document.getElementById(selectedId) : null;
    if (tab) reveal(tab);
  }, [reveal, selectedId]);

  useLayoutEffect(() => {
    const outgoing = outgoingFocus.current;
    if (!outgoing) return;
    outgoingFocus.current = null;
    if (document.activeElement !== outgoing && document.activeElement !== document.body) return;

    const viewport = viewportRef.current;
    const fallback =
      viewport?.querySelector<HTMLButtonElement>(
        'button:is([aria-selected="true"], [aria-pressed="true"]):enabled'
      ) ?? viewport?.querySelector<HTMLButtonElement>('button:enabled');
    const target = edges.previous ? previousRef.current : edges.next ? nextRef.current : fallback;
    target?.focus({ preventScroll: true });
  }, [edges]);

  const advance = (direction: -1 | 1) => {
    const viewport = viewportRef.current;
    const first = viewport?.firstElementChild;
    if (!viewport || !first) return;

    const from = scrollTarget.current ?? viewport.scrollLeft;
    const end = viewport.scrollWidth - viewport.clientWidth;
    const firstLeft = first.getBoundingClientRect().left;
    const positions = Array.from(viewport.children, (tab) =>
      Math.min(tab.getBoundingClientRect().left - firstLeft, end)
    );
    const left =
      direction === 1
        ? (positions.find((position) => position > from + EDGE_TOLERANCE) ?? end)
        : (positions.reverse().find((position) => position < from - EDGE_TOLERANCE) ?? 0);
    scrollTarget.current = left;
    viewport.scrollTo({ left, behavior: prefersReducedMotion() ? 'instant' : 'smooth' });
    measure();
  };

  return (
    <div className={styles.strip}>
      <div
        id={id}
        ref={viewportRef}
        className={className ? `${className} ${styles.viewport}` : styles.viewport}
        role={role}
        aria-label={ariaLabel}
        onScroll={measure}
        onFocus={(event) => {
          if (event.target.matches(':focus-visible')) reveal(event.target);
        }}
      >
        {children}
      </div>
      <div className={styles.previous} data-visible={edges.previous || undefined}>
        <button
          ref={previousRef}
          type="button"
          className={styles.arrow}
          aria-label={labels.previous}
          aria-controls={id}
          onClick={() => advance(-1)}
        >
          <IconChevronLeft size={20} aria-hidden="true" />
        </button>
      </div>
      <div className={styles.next} data-visible={edges.next || undefined}>
        <button
          ref={nextRef}
          type="button"
          className={styles.arrow}
          aria-label={labels.next}
          aria-controls={id}
          onClick={() => advance(1)}
        >
          <IconChevronLeft size={20} aria-hidden="true" />
        </button>
      </div>
    </div>
  );
}
