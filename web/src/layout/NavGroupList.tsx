import { Fragment, useId, type ReactNode } from 'react';
import { ChevronDown } from 'lucide-react';
import { frameStyles as styles } from './AppFrame';
import type { NavEntry, NavGroup } from './navigation';

export interface NavGroupListProps {
  group: NavGroup;
  open: boolean;
  onToggle: () => void;
  isCurrent: (entry: NavEntry) => boolean;
  /** Draws one entry's link. */
  children: (entry: NavEntry) => ReactNode;
}

/**
 * One group of the menu under a heading that folds it. Folded, it still shows the entry of the page the user is on, so the
 * menu always says where they are, and beside its heading how much waits in the entries it hides.
 */
export function NavGroupList({ group, open, onToggle, isCurrent, children }: NavGroupListProps) {
  const id = useId();
  const parts = open
    ? group.parts
    : group.parts.map((part) => ({ ...part, entries: part.entries.filter(isCurrent) })).filter((p) => p.entries.length);
  const hidden = open ? [] : group.parts.flatMap((part) => part.entries).filter((e) => e.count && !isCurrent(e));
  return (
    <div className={styles.navGroup}>
      <h2 className={styles.navTitle}>
        <button type="button" className={styles.navFold} aria-expanded={open} aria-controls={id} onClick={onToggle}>
          <span>{group.title}</span>
          {hidden.map((entry) => (
            <Fragment key={entry.label}>{entry.count}</Fragment>
          ))}
          <ChevronDown aria-hidden="true" />
        </button>
      </h2>
      <div id={id}>
        {parts.map((part) => (
          <Fragment key={part.title}>
            {open && part.group && <h3 className={styles.navPart}>{part.title}</h3>}
            <ul className={styles.navList}>
              {part.entries.map((entry) => (
                <li key={entry.label}>{children(entry)}</li>
              ))}
            </ul>
          </Fragment>
        ))}
      </div>
    </div>
  );
}
