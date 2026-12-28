// The preview (Documents/specs/1.19-records-release.md, "UI": "a preview from the decisions (no PDF)"): the copy as its
// decisions would print it today, composed as the issue composes it (copyText.ts mirrors ReleaseCopyReport.Compose).
// Collapsed until asked for. It is not the copy: the issue draws the PDF from the record as it then stands.
import { useState } from 'react';
import { Eye, EyeOff } from 'lucide-react';
import { Button } from '../../components/Button';
import type { ReleaseCopy } from './api';
import { composePreview, type TextPart } from './copyText';
import styles from './release.module.css';
import { Dd } from '../../components/Value';

export function CopyPreview({ copy }: { copy: ReleaseCopy }) {
  const [open, setOpen] = useState(false);
  const preview = open ? composePreview(copy) : undefined;
  return (
    <section className={styles.card} aria-labelledby="release-preview">
      <h2 id="release-preview" className={styles.cardTitle}>
        Preview
      </h2>
      <p className={styles.note}>
        The copy as these decisions would print it today. The issued PDF adds the agency&apos;s header, the request
        number and its notices, and is drawn from the record as it stands when it is issued.
      </p>
      <Button onPress={() => setOpen((o) => !o)} aria-expanded={open} aria-controls="release-preview-body">
        {open ? <EyeOff aria-hidden="true" /> : <Eye aria-hidden="true" />}
        {open ? 'Hide the preview' : 'Show the preview'}
      </Button>
      <div id="release-preview-body">
        {preview && (
          <article className={styles.preview} aria-label="Preview of the public copy">
            <p>
              <strong>Public release copy</strong> · {preview.heading}
            </p>
            {preview.undecided > 0 && (
              <p className={styles.undecidedText}>
                {preview.undecided} {preview.undecided === 1 ? 'item is' : 'items are'} not decided yet; the copy cannot
                be issued until every item is.
              </p>
            )}
            {preview.sections.map((s) => (
              <div key={s.title}>
                <h3>{s.title}</h3>
                {s.blocks.some((b) => b.kind === 'field') && (
                  <dl>
                    {s.blocks
                      .filter((b) => b.kind === 'field')
                      .map((b) => (
                        <div key={b.label} className={styles.previewRow}>
                          <dt>{b.label}</dt>
                          <Dd className={b.undecided ? styles.undecidedText : undefined}>
                            {b.kind === 'field' && <Printed text={b.value} placeholder={b.placeholder} />}
                          </Dd>
                        </div>
                      ))}
                  </dl>
                )}
                {s.blocks
                  .filter((b) => b.kind === 'text')
                  .map((b) => (
                    <div key={b.label}>
                      <h4>{b.label}</h4>
                      <p className={`${styles.previewText} ${b.undecided ? styles.undecidedText : ''}`}>
                        {b.kind === 'text' && <Printed text={b.text} placeholder={b.placeholder} parts={b.parts} />}
                      </p>
                    </div>
                  ))}
              </div>
            ))}
            <h3>Withheld from this copy</h3>
            {preview.protectedLine && <p>{preview.protectedLine}</p>}
            {preview.withheld.length > 0 && (
              <ul>
                {preview.withheld.map((w, i) => (
                  <li key={`${w.label}-${i}`}>
                    {w.label}: {w.citation}
                  </li>
                ))}
              </ul>
            )}
            {!preview.protectedLine && preview.withheld.length === 0 && <p>Nothing was withheld from this copy.</p>}
          </article>
        )}
      </div>
    </section>
  );
}

/**
 * A value or text as the copy prints it, with only the copy's own placeholders set apart (a pseudonym in brackets,
 * "[Withheld: …]"): brackets the record's own words hold stay plain text.
 */
function Printed({
  text,
  placeholder,
  parts,
}: {
  text: string;
  placeholder?: boolean | undefined;
  parts?: TextPart[] | undefined;
}) {
  if (placeholder) return <span className={styles.placeholder}>{text}</span>;
  if (!parts) return <>{text}</>;
  return (
    <>
      {parts.map((p, i) =>
        p.placeholder ? (
          <span key={i} className={styles.placeholder}>
            {p.text}
          </span>
        ) : (
          <span key={i}>{p.text}</span>
        ),
      )}
    </>
  );
}
