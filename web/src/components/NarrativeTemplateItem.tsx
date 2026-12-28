// One narrative template in a list: its name, whose it is or how it stands, the reports it is offered for and its text. Used by
// the agency's screen, the region's and a person's own (roadmap 3.11, D32). The text is plain text somebody typed: React puts it
// in the page as text, never as markup.
import type { ReactNode } from 'react';
import { useNarrativeKindName } from './NarrativeKind';
import { offeredFor, preview } from './narrativeTemplateForm';
import styles from './NarrativeTemplates.module.css';

export interface NarrativeTemplateItemProps {
  template: { name: string; offenseCodes: string[]; text: string; kind?: string | null | undefined };
  /** How it stands: "On", "Hidden from your list". */
  state: string;
  /** Whose it is, where the list holds more than one's. */
  whose?: string | undefined;
  headingLevel: 2 | 3 | 4;
  /** What else is to say of it, such as who hides it. */
  notes?: ReactNode;
  /** Its buttons; none for a template that can't be changed here. */
  children?: ReactNode;
}

export function NarrativeTemplateItem({
  template,
  state,
  whose,
  headingLevel,
  notes,
  children,
}: NarrativeTemplateItemProps) {
  const Heading = `h${headingLevel}` as const;
  const { start, isCut } = preview(template.text);
  const kind = useNarrativeKindName(template.kind);
  return (
    <li className={styles.item}>
      <Heading className={styles.name}>{template.name}</Heading>
      <p className={styles.codes}>
        {whose && <>{whose} · </>}
        <strong>{state}</strong> · {offeredFor(template.offenseCodes)}
        {kind && <> · Kind: {kind}</>}
      </p>
      {notes}
      <p className={styles.preview}>{start}</p>
      {isCut && (
        <details className={styles.whole}>
          <summary>
            Read the whole text <span className="sr-only">of {template.name}</span>
          </summary>
          <p className={styles.preview}>{template.text}</p>
        </details>
      )}
      {children && <div className={styles.actions}>{children}</div>}
    </li>
  );
}
