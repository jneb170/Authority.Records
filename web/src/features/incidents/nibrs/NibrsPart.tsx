// The frame of the incident's NIBRS part (roadmap 4.13, D5): while the report is read it is one line, the heading with
// what the check says, that opens in place to the rest; while the report is edited it is open. NibrsSection.tsx decides
// what stays under the closed line (what is found, what the state sent back, a message) and draws every block once.
import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { isTyping } from '../../../components/focusAfterDialog';
import { OpenToggle } from '../../../components/OpeningRow';
import { declareFolded, goToSection } from '../../../layout/screenSections';
import styles from './nibrs.module.css';
import incidentStyles from '../incidents.module.css';

/** The headings inside the part, each of which a link can name: going to one opens the part (NibrsSection.test.tsx). */
export const nibrsHeadingIds = [
  'nibrs-offenses',
  'nibrs-victims',
  'nibrs-offenders',
  'nibrs-administrative',
  'nibrs-property',
  'nibrs-arrestees',
  'nibrs-family-violence',
  'nibrs-texas-sexual-assault',
  'nibrs-texas-drug-seizure',
  'nibrs-findings',
  'nibrs-report-status',
  'nibrs-last-submission',
] as const;

/** The part's heading or one inside it, when the address names it, and what had the focus when the link was followed. */
const linkedHeading = (headingId: string) => {
  const id = window.location.hash.slice(1);
  return id === headingId || id.startsWith('nibrs-') ? { id, from: document.activeElement } : undefined;
};

/** Somebody went on to something else while the part was being read: they are typing, or on another button or link. */
const movedOn = (from: Element | null) =>
  isTyping() || (document.activeElement !== from && Boolean(document.activeElement?.matches('a[href], button')));

/** Reports whether the control or panel `key` holds something: typed and not saved, a form, a refusal. Stable across renders. */
export type HoldReporter = (key: string, holds: boolean) => void;

/** Tells `report` whether the control or panel holds something, and that it holds nothing once it is gone. */
export function useHold(report: HoldReporter | undefined, key: string, holds: boolean) {
  useEffect(() => {
    report?.(key, holds);
    return () => report?.(key, false);
  }, [report, key, holds]);
}

export interface PartOpening {
  /** Everything is drawn: the report is edited, or the part was opened. */
  shown: boolean;
  /** The part has a button now: it is being read, and nothing in it holds it open. */
  toggles: boolean;
  setOpened: (open: boolean) => void;
  /** Notes that the focus is in the part while the report is edited; for the part's own element. */
  noteFocus: (inside: boolean) => void;
}

/**
 * Whether the part is open. While the report is read it is closed until its button, or a link to one of its headings,
 * opens it, and then it stays open for the visit. What it holds (`held`: something typed, a question, a refusal) keeps it
 * open, and so does the focus in it when editing ends. `settled` once the part was read, or could not be: a link is then
 * followed to its heading.
 */
export function usePartOpening({
  headingId,
  reading,
  held,
  settled,
}: {
  headingId: string;
  reading: boolean;
  held: boolean;
  settled: boolean;
}): PartOpening {
  const [linked, setLinked] = useState(() => linkedHeading(headingId));
  const [opened, setOpened] = useState(linked !== undefined);
  const [focusInside, setFocusInside] = useState(false);
  if (reading && focusInside) setFocusInside(false);
  if (reading && (held || focusInside) && !opened) setOpened(true);
  const shown = !reading || opened;

  useEffect(() => {
    const onHashChange = () => {
      const link = linkedHeading(headingId);
      if (!link) return;
      setOpened(true);
      setLinked(link);
    };
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, [headingId]);
  // The Sections menu, Ctrl+K and the links to the findings go through openFolded, which opens the part on the way. A
  // heading that stands under the closed line already (the findings') is gone to as it is: opening would move them.
  useEffect(() => {
    if (shown) return;
    const inView = (id: string) => id !== headingId && document.getElementById(id) !== null;
    const undo = [headingId, ...nibrsHeadingIds].map((id) =>
      declareFolded(id, () => {
        if (!inView(id)) setOpened(true);
      }),
    );
    return () => undo.forEach((forget) => forget());
  }, [shown, headingId]);
  // The incident's route has no loader, so a link (the work queue's, a submission's) lands before its heading is here.
  const followed = useRef<typeof linked>(undefined);
  useEffect(() => {
    if (!settled || !linked || followed.current === linked) return;
    followed.current = linked;
    if (!movedOn(linked.from)) goToSection(document.getElementById(linked.id) ? linked.id : headingId);
  }, [settled, linked, headingId]);

  return { shown, toggles: reading && !held, setOpened, noteFocus: (inside) => setFocusInside(inside && !reading) };
}

/** The heading's line, and below it whatever of the part is drawn now. The same elements in every state of the part. */
export function NibrsPart({
  headingId,
  opening,
  marks,
  canOpen,
  children,
}: {
  headingId: string;
  opening: PartOpening;
  /** What the line says beside the heading. */
  marks: ReactNode;
  /** There is something to open: the part was read. */
  canOpen: boolean;
  children?: ReactNode;
}) {
  const bodyId = useId();
  return (
    <>
      <div className={styles.partHead}>
        <div className={styles.partWords}>
          <h2
            id={headingId}
            tabIndex={-1}
            className={[incidentStyles.cardTitle, incidentStyles.anchorTarget, styles.partTitle].join(' ')}
          >
            NIBRS
          </h2>
          {marks}
        </div>
        {canOpen && opening.toggles && (
          <OpenToggle about="NIBRS" open={opening.shown} controls={bodyId} onOpenChange={opening.setOpened} />
        )}
      </div>
      {/* It only notes whether the focus is in it: the controls inside are what is worked. */}
      {/* eslint-disable-next-line jsx-a11y/no-static-element-interactions */}
      <div
        id={bodyId}
        className={styles.stack}
        onFocus={() => opening.noteFocus(true)}
        onBlur={() => opening.noteFocus(false)}
      >
        {children}
      </div>
    </>
  );
}
