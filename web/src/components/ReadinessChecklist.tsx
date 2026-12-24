// A completeness checklist (roadmap 2.6): what a record still lacks before it can move on, each item a link that moves
// the focus to the field that supplies it, so there is no disabled button with a hint and no dead end. Presentational:
// the screen asks the server what is missing (the rules are the server's) and says where each item is supplied.
import { forwardRef } from 'react';
import { CheckCircle2, ListTodo } from 'lucide-react';
import { openFolded } from '../layout/screenSections';
import styles from './ReadinessChecklist.module.css';

export interface ReadinessItem {
  /** The server's code for the item: the list's key. */
  code: string;
  /** What is missing, as a phrase after the heading: "a linked name". */
  label: string;
  /** Element ids where it is supplied; the first that exists on the page wins. */
  targets: string[];
}

export const ReadinessChecklist = forwardRef<
  HTMLDivElement,
  {
    /** Unique on the page: names the region. */
    id: string;
    /** Said above the list: "Before you close this arrest, add:". */
    heading: string;
    /** Said when nothing is missing; omit to show nothing then. */
    ready?: string;
    items: ReadinessItem[];
  }
>(function ReadinessChecklist({ id, heading, ready, items }, ref) {
  if (items.length === 0)
    return ready ? (
      <div ref={ref} tabIndex={-1} id={id} className={styles.readiness} role="status">
        <CheckCircle2 aria-hidden="true" />
        <p>{ready}</p>
      </div>
    ) : null;
  const titleId = `${id}-title`;
  return (
    <div ref={ref} tabIndex={-1} id={id} className={styles.readiness} role="region" aria-labelledby={titleId}>
      <ListTodo aria-hidden="true" />
      <div>
        <h2 id={titleId} className={styles.title}>
          {heading}
        </h2>
        <ul>
          {items.map((item) => (
            <li key={item.code}>
              <FieldLink targets={item.targets} standsAlone>
                {item.label}
              </FieldLink>
            </li>
          ))}
        </ul>
      </div>
    </div>
  );
});

/** A link that moves the focus to the field that supplies what is missing: the first of `targets` on the page. */
export function FieldLink({
  targets,
  children,
  standsAlone = false,
}: {
  targets: string[];
  children: React.ReactNode;
  /** The link is a line of its own, not part of a sentence: it gets the target size (roadmap 1.23, R2). */
  standsAlone?: boolean;
}) {
  // An item the screen has no field for (a code the server added) is text, never a link that goes nowhere.
  if (targets.length === 0) return <>{children}</>;
  return (
    <a
      href={`#${firstExisting(targets)}`}
      onClick={focusTarget(targets)}
      {...(standsAlone ? { className: 'standaloneLink' } : {})}
    >
      {children}
    </a>
  );
}

function firstExisting(ids: string[]): string {
  return ids.find((id) => typeof document !== 'undefined' && document.getElementById(id)) ?? ids[0] ?? '';
}

const focusTarget = (ids: string[]) => (event: React.MouseEvent<HTMLAnchorElement>) => {
  // A part folded away opens first; what it then shows may hold an earlier target than its heading.
  openFolded(firstExisting(ids));
  const target = document.getElementById(firstExisting(ids));
  if (!target) return;
  event.preventDefault();
  target.focus();
  target.scrollIntoView?.({ block: 'center' });
};
