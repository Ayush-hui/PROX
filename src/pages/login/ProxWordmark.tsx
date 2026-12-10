import proxLogo from '@/assets/PROX-logo.png';
import styles from './ProxWordmark.module.scss';

export function ProxWordmark({ name = 'PROX' }: { name?: string }) {
  return (
    <span className={styles.wordmark}>
      <img className={styles.logo} src={proxLogo} alt="" />
      {name}
    </span>
  );
}
