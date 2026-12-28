// A record's optional parts that hold nothing (roadmap 4.13, D3): one card, "Not on this report", with a button to add
// each, in place of a card for each that says it is empty. A folded part keeps its heading's id here, so whatever goes to
// the part (the Sections menu, the command palette, a link) still finds it, and it opens on the way.
import { Fragment, useEffect, useEffectEvent, type ReactNode } from 'react';
import { Plus } from 'lucide-react';
import { declareFolded } from '../layout/screenSections';
import type { RecentRecord } from '../features/recent/api';
import { useRecordField, type RecordKind } from '../features/recent/recordFields';
import { Button } from './Button';
import styles from './EmptyParts.module.css';

type AddAction = { label: string; onPress: () => void } | { link: ReactNode };

export interface EmptyPart {
  /** The id of the part's heading, on its line here while it is folded. */
  headingId: string;
  /** The part's name: "Narratives". What the line says when this user may not add to it. */
  label: string;
  /** What adds to it, in the words of the part's own buttons: "Add a narrative". Empty where this user may not. */
  add: readonly AddAction[];
  /** Shows the part without starting to add: what going to it from elsewhere does. */
  onOpen: () => void;
  /** What of the Recent panel goes straight into the part, which opens with it (roadmap 5.1). None where nothing can be added now. */
  takes?: { kind: RecordKind; take: (record: RecentRecord) => void } | undefined;
}

export function EmptyParts({ id, title, parts }: { id: string; title: string; parts: readonly EmptyPart[] }) {
  if (parts.length === 0) return null;
  return (
    <section className={styles.card} aria-labelledby={id}>
      <h2 id={id} tabIndex={-1} className={styles.title}>
        {title}
      </h2>
      <ul className={styles.parts}>
        {parts.map((part) => (
          <FoldedPart key={part.headingId} part={part} />
        ))}
      </ul>
    </section>
  );
}

function FoldedPart({ part }: { part: EmptyPart }) {
  const open = useEffectEvent(() => part.onOpen());
  useEffect(() => declareFolded(part.headingId, () => open()), [part.headingId]);
  const { takes } = part;
  const recent = useRecordField({
    kind: takes?.kind ?? 'person',
    label: part.label,
    enabled: takes !== undefined,
    passesOn: true,
    value: undefined,
    take: (record) => {
      takes?.take(record);
      return undefined;
    },
  });
  return (
    <li id={part.headingId} tabIndex={-1}>
      <div {...recent.fieldProps} className={`${styles.part} ${recent.fieldProps.className}`}>
        <AddControl add={part.add} className={styles.add}>
          <span className={styles.name}>{part.label}</span>
        </AddControl>
        {recent.note}
      </div>
    </li>
  );
}

/** A part the agency requires that is not on the record yet: one line where the part goes, with its button. */
export function MissingPart({
  headingId,
  label,
  note,
  add,
}: Pick<EmptyPart, 'headingId' | 'label' | 'add'> & { note: string }) {
  return (
    <section className={`${styles.card} ${styles.missing}`} aria-labelledby={headingId}>
      <h2 id={headingId} tabIndex={-1} className={styles.title}>
        {label}
      </h2>
      <p className={styles.note}>{note}</p>
      <AddControl add={add} />
    </section>
  );
}

/** The buttons or links that add; `children` where there is none. */
function AddControl({
  add,
  className,
  children,
}: {
  add: EmptyPart['add'];
  className?: string | undefined;
  children?: ReactNode;
}) {
  if (add.length === 0) return children;
  return add.map((action, i) =>
    'link' in action ? (
      <Fragment key={i}>{action.link}</Fragment>
    ) : (
      <Button key={action.label} onPress={action.onPress} className={className ?? ''}>
        <Plus aria-hidden="true" />
        {action.label}
      </Button>
    ),
  );
}
