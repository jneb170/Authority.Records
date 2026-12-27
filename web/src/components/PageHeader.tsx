import { useEffect, useRef, type ReactNode } from 'react';
import { takePendingHeadingFocus } from '../layout/focusHeading';
import { PinButton } from '../features/pins/PinButton';
import type { PinRecordType } from '../features/pins/api';
import { NoteOpened } from '../features/recent/NoteOpened';
import { RecordSummary, type SummaryCell } from './RecordSummary';
import styles from './PageHeader.module.css';

export interface PageHeaderProps {
  title: ReactNode;
  /** A short line above the title: the module or record type. */
  eyebrow?: ReactNode;
  /** A line under the title: counts, status, who and when. */
  meta?: ReactNode;
  /** The page's actions, primary last. */
  actions?: ReactNode;
  /**
   * On a record's own page: the record to offer a Pin button for (roadmap 5.5), first among the actions, and to put at the
   * top of the user's recent records (5.1).
   */
  pin?: { recordType: PinRecordType; recordId: string };
  /**
   * What a record is, and its who, what, when and where (roadmap 4.13, D1): the title, its number, becomes the small
   * line above the headline, both in the h1, so a search for the number still finds it.
   */
  summary?: {
    headline: ReactNode;
    sentence?: ReactNode;
    cells: readonly SummaryCell[];
  };
  /** With a `summary`: the record's notices (its lock, void, seal, review), between its name and the four cells. */
  notices?: ReactNode;
}

/**
 * The page's one h1. The router moves focus here after every navigation (as FocusOnNavigate does in Blazor), so it
 * is focusable but not in the tab order.
 */
export function PageHeader({ title, eyebrow, meta, actions, pin, summary, notices }: PageHeaderProps) {
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => takePendingHeadingFocus(heading.current), []);
  if (summary)
    return (
      <div className={styles.record}>
        <div className={styles.header}>
          <div className={styles.text}>
            <h1 ref={heading} tabIndex={-1} data-page-heading="">
              <span className={styles.number}>
                {eyebrow} {title}
              </span>{' '}
              <span className={styles.headline}>{summary.headline}</span>
            </h1>
            {summary.sentence && <p className={styles.sentence}>{summary.sentence}</p>}
            {meta && <div className={styles.meta}>{meta}</div>}
          </div>
          <HeaderActions actions={actions} pin={pin} />
        </div>
        <div className={styles.notices}>{notices}</div>
        <RecordSummary cells={summary.cells} />
      </div>
    );
  return (
    <div className={styles.header}>
      <div className={styles.text}>
        {eyebrow && <p className={styles.eyebrow}>{eyebrow}</p>}
        <h1 ref={heading} tabIndex={-1} data-page-heading="">
          {title}
        </h1>
        {meta && <div className={styles.meta}>{meta}</div>}
      </div>
      <HeaderActions actions={actions} pin={pin} />
    </div>
  );
}

function HeaderActions({ actions, pin }: Pick<PageHeaderProps, 'actions' | 'pin'>) {
  if (!actions && !pin) return null;
  return (
    <div className={styles.actions}>
      {pin && (
        <>
          <NoteOpened recordType={pin.recordType} recordId={pin.recordId} />
          <PinButton recordType={pin.recordType} recordId={pin.recordId} />
        </>
      )}
      {actions}
    </div>
  );
}
