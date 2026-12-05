// The preview (Documents/specs/1.19-records-release.md, "UI": "a preview from the decisions (no PDF)"): the copy as its
// decisions would print it today, composed as the issue composes it (copyText.ts mirrors ReleaseCopyReport.Compose).
// Collapsed until asked for. It is not the copy: the issue draws the PDF from the record as it then stands.
import { useState } from 'react';
import { Eye, EyeOff } from 'lucide-react';
import { Button } from '../../components/Button';
import type { ReleaseCopy } from './api';
import { composePreview } from './copyText';
import styles from './release.module.css';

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
                          <dd className={b.undecided ? styles.undecidedText : undefined}>
                            {b.kind === 'field' && <PlaceholderText text={b.value} />}
                          </dd>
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
                        {b.kind === 'text' && <PlaceholderText text={b.text} />}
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

/** The copy's text with each bracketed placeholder ("[Withheld: …]", a pseudonym) set apart, as the PDF prints it. */
function PlaceholderText({ text }: { text: string }) {
  const parts = text.split(/(\[[^\]]*\])/);
  return (
    <>
      {parts.map((part, i) =>
        /^\[[^\]]*\]$/.test(part) ? (
          <span key={i} className={styles.placeholder}>
            {part}
          </span>
        ) : (
          <span key={i}>{part}</span>
        ),
      )}
    </>
  );
}
