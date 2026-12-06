import { useEffect, useRef, type ReactNode } from 'react';
import { takePendingHeadingFocus } from '../layout/focusHeading';
import { PinButton } from '../features/pins/PinButton';
import type { PinRecordType } from '../features/pins/api';
import styles from './PageHeader.module.css';

export interface PageHeaderProps {
  title: ReactNode;
  /** A short line above the title: the module or record type. */
  eyebrow?: ReactNode;
  /** A line under the title: counts, status, who and when. */
  meta?: ReactNode;
  /** The page's actions, primary last. */
  actions?: ReactNode;
  /** On a record's own page: the record to offer a Pin button for (roadmap 5.5), first among the actions. */
  pin?: { recordType: PinRecordType; recordId: string };
}

/**
 * The page's one h1. The router moves focus here after every navigation (as FocusOnNavigate does in Blazor), so it
 * is focusable but not in the tab order.
 */
export function PageHeader({ title, eyebrow, meta, actions, pin }: PageHeaderProps) {
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => takePendingHeadingFocus(heading.current), []);
  return (
    <div className={styles.header}>
      <div className={styles.text}>
        {eyebrow && <p className={styles.eyebrow}>{eyebrow}</p>}
        <h1 ref={heading} tabIndex={-1} data-page-heading="">
          {title}
        </h1>
        {meta && <div className={styles.meta}>{meta}</div>}
      </div>
      {(actions || pin) && (
        <div className={styles.actions}>
          {pin && <PinButton recordType={pin.recordType} recordId={pin.recordId} />}
          {actions}
        </div>
      )}
    </div>
  );
}
