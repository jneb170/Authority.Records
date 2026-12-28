import { Fragment, useId, type ReactNode } from 'react';
import { ChevronDown } from 'lucide-react';
import { frameStyles as styles } from './AppFrame';
import type { NavEntry, NavGroup } from './navigation';

export interface MenuFoldProps {
  title: string;
  open: boolean;
  onToggle: () => void;
  /** Said beside the heading: how much waits in what it hides. */
  waiting?: ReactNode;
  children: ReactNode;
}

/** A part of the menu under a heading that folds it. What a folded one still shows is its caller's to say. */
export function MenuFold({ title, open, onToggle, waiting, children }: MenuFoldProps) {
  const id = useId();
  return (
    <div className={styles.navGroup}>
      <h2 className={styles.navTitle}>
        <button type="button" className={styles.navFold} aria-expanded={open} aria-controls={id} onClick={onToggle}>
          <span>{title}</span>
          {waiting}
          <ChevronDown aria-hidden="true" />
        </button>
      </h2>
      <div id={id}>{children}</div>
    </div>
  );
}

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
  const parts = open
    ? group.parts
    : group.parts.map((part) => ({ ...part, entries: part.entries.filter(isCurrent) })).filter((p) => p.entries.length);
  const hidden = open ? [] : group.parts.flatMap((part) => part.entries).filter((e) => e.count && !isCurrent(e));
  return (
    <MenuFold
      title={group.title}
      open={open}
      onToggle={onToggle}
      waiting={hidden.map((entry) => (
        <Fragment key={entry.label}>{entry.count}</Fragment>
      ))}
    >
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
    </MenuFold>
  );
}
