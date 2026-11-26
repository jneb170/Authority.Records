import { useState, type ReactNode } from 'react';
import { AlertTriangle, CheckCircle2, Info, X } from 'lucide-react';
import styles from './StatusMessage.module.css';

export type StatusKind = 'error' | 'warning' | 'success' | 'info';

export interface StatusMessageProps {
  kind: StatusKind;
  title?: ReactNode;
  children?: ReactNode;
  /** Shows a Dismiss button. Messages never hide by themselves. */
  dismissible?: boolean;
  onDismiss?: () => void;
  actions?: ReactNode;
}

/**
 * A message about the page or an action. Errors are an assertive alert, everything else a polite status, as
 * StatusMessage.razor does. Colour repeats what the icon and text already say.
 */
export function StatusMessage({ kind, title, children, dismissible, onDismiss, actions }: StatusMessageProps) {
  const [hidden, setHidden] = useState(false);
  if (hidden) return null;
  const Icon = kind === 'error' || kind === 'warning' ? AlertTriangle : kind === 'success' ? CheckCircle2 : Info;
  return (
    <div
      className={`${styles.message} ${styles[kind]}`}
      role={kind === 'error' ? 'alert' : 'status'}
      aria-live={kind === 'error' ? 'assertive' : 'polite'}
    >
      <Icon aria-hidden="true" className={styles.icon} />
      <div className={styles.body}>
        {title && <p className={styles.title}>{title}</p>}
        {children && <div className={styles.text}>{children}</div>}
        {actions && <div className={styles.actions}>{actions}</div>}
      </div>
      {dismissible && (
        <button
          type="button"
          className={styles.dismiss}
          aria-label="Dismiss message"
          onClick={() => {
            setHidden(true);
            onDismiss?.();
          }}
        >
          <X aria-hidden="true" />
        </button>
      )}
    </div>
  );
}
