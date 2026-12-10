import styles from './ProxWordmark.module.scss';

export function ProxWordmark({ name = 'PROX' }: { name?: string }) {
  return (
    <span className={styles.wordmark}>
      <span className={styles.logo} aria-hidden="true" />
      {name}
    </span>
  );
}
