// One entry of a record's part as a short row that opens in place (roadmap 4.13, D4): a heading, a few facts, one button,
// and below it a slot for what the entry's card holds. The part decides when a row may be closed: a row whose slot holds
// a form, a question or a message is `held` open, so nothing typed is ever behind a closed row. While the record is
// edited the same element is a card that is always open (`opens` false): the entry keeps its place in the tree, so what
// is typed in its slot survives the change of layout.
import { useEffect, useEffectEvent, useId, useState, type ReactNode, type Ref } from 'react';
import { ChevronDown, ChevronUp } from 'lucide-react';
import { Button } from './Button';
import styles from './OpeningRow.module.css';

export interface OpeningRowProps {
  /** The id of the row's heading: tests, links and the focus after a change find the row by it. */
  headingId: string;
  /** The heading's text (or a link): who or what the row is. */
  heading: ReactNode;
  headingRef?: Ref<HTMLHeadingElement> | undefined;
  /** What the button opens, in words: "Victim: Doe, Jane". */
  about: string;
  /** Tags beside the heading: a role, a date, "Pseudonym". */
  marks?: ReactNode;
  /** The short facts of the closed row, as text. Not drawn while the row is open: the slot says them with their terms. */
  facts?: ReactNode;
  /** Lines that never fold: a warning, a withheld note, something that needs doing. */
  always?: ReactNode;
  /** False draws a card that is always open and has no button. */
  opens?: boolean | undefined;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** The slot holds a form, a question or a message: the row stays open and offers no button to close it. */
  held?: boolean | undefined;
  /** The card's own look, used while the row does not open. */
  cardClassName?: string | undefined;
  headClassName?: string | undefined;
  titleClassName?: string | undefined;
  children: ReactNode;
}

/**
 * Whether a row is open. A row that the address links to (`#person-…`) opens, on arrival and when a link is followed
 * later, and a row that was opened stays so for the visit. So does one that something held open while it was a row
 * (`heldAsRow`): what opened its form or question is in the slot, and takes the focus back when that closes.
 */
export function useOpenedRow(headingId: string, heldAsRow: boolean) {
  const [opened, setOpened] = useState(() => isLinkedRow(headingId));
  if (heldAsRow && !opened) setOpened(true);
  useEffect(() => {
    const onHashChange = () => isLinkedRow(headingId) && setOpened(true);
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, [headingId]);
  return [opened, setOpened] as const;
}

const isLinkedRow = (headingId: string) => window.location.hash === `#${headingId}`;

export function OpeningRow({
  headingId,
  heading,
  headingRef,
  about,
  marks,
  facts,
  always,
  opens = true,
  open,
  onOpenChange,
  held = false,
  cardClassName,
  headClassName,
  titleClassName,
  children,
}: OpeningRowProps) {
  const slotId = useId();
  // Where the focus is in the card when the cards become rows (Save or Release by its shortcut, a lapsed lock), the row is
  // open: closed, it would take the button that has the focus off the page.
  const [focusInCard, setFocusInCard] = useState(false);
  const shown = !opens || open || held || focusInCard;
  const keepOpen = useEffectEvent(() => onOpenChange(true));
  useEffect(() => {
    if (opens && focusInCard) keepOpen();
  }, [opens, focusInCard]);
  const title = (
    <h3
      id={headingId}
      ref={headingRef}
      tabIndex={-1}
      className={[titleClassName, opens ? styles.title : ''].filter(Boolean).join(' ')}
    >
      {heading}
    </h3>
  );
  return (
    // It only notes whether the focus is in it: the controls inside are what is worked.
    // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions
    <li
      className={opens ? [styles.row, shown ? styles.open : ''].filter(Boolean).join(' ') : cardClassName}
      aria-labelledby={headingId}
      onFocus={() => setFocusInCard(!opens)}
      onBlur={() => setFocusInCard(false)}
    >
      <div className={opens ? styles.head : headClassName}>
        {/* The heading, its tags and the short facts wrap among themselves; the button keeps the end of the first line. The
            heading has one parent in both looks, so it keeps the focus when the look changes. */}
        <div className={opens ? styles.words : styles.cardWords}>
          {title}
          {marks}
          {!shown && facts != null && <p className={styles.facts}>{facts}</p>}
        </div>
        {opens && !held && (
          <OpenToggle about={about} open={shown} controls={shown ? slotId : undefined} onOpenChange={onOpenChange} />
        )}
      </div>
      {always}
      {shown && (
        <div id={slotId} className={styles.slot}>
          {children}
        </div>
      )}
    </li>
  );
}

/** The button that opens and closes something in place, at the end of its first line: a row, or a whole part of a record. */
export function OpenToggle({
  about,
  open,
  controls,
  onOpenChange,
}: {
  /** What it opens, in words: "Victim: Doe, Jane", "NIBRS". */
  about: string;
  open: boolean;
  /** The id of what it shows, while that is on the page. */
  controls: string | undefined;
  onOpenChange: (open: boolean) => void;
}) {
  return (
    <Button
      variant="quiet"
      className={styles.toggle}
      aria-expanded={open}
      aria-controls={controls}
      aria-label={`${open ? 'Close' : 'Open'} ${about}`}
      onPress={() => onOpenChange(!open)}
    >
      {open ? <ChevronUp aria-hidden="true" /> : <ChevronDown aria-hidden="true" />}
      {open ? 'Close' : 'Open'}
    </Button>
  );
}

/** The class of the list that holds rows: no gaps, a line between two rows. */
export const openingRowList = styles.list;

/** One short fact of a closed row; the app's own words for a missing one stay quiet (`standIn`). */
export function RowFact({ children, standIn, mono }: { children: ReactNode; standIn?: boolean; mono?: boolean }) {
  return (
    <span className={[styles.fact, standIn ? 'standIn' : '', mono ? styles.mono : ''].filter(Boolean).join(' ')}>
      {children}
    </span>
  );
}
