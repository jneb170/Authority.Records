// A free text on the workbench (D15): the record's own words, for review, never the copy. What the copy will withhold
// is struck through and shaded, the system's parts outlined in solid and the clerk's in dashes, each followed by what
// the copy prints in its place (the pseudonym in brackets, or "[Withheld: citation]"). The clerk withholds more by
// selecting text or by typing the words to withhold, and includes the text only after confirming the review.
import { useRef, useState } from 'react';
import { Plus, Trash2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import type { ReleaseCopyElement, ReleaseReason, ReleaseSpanInput } from './api';
import { findOccurrences, pieces, placeholderOf, spansOf } from './copyText';
import styles from './release.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';

/** What stands in, character for character, for a victim's details a preparer may not see (`PseudonymText.MaskCharacter`). */
const victimMask = '\u2588';

/** The record text with the copy's runs marked. `data-skip` marks what is not the record's text (for selection offsets). */
export function MarkedText({
  element,
  reasons,
  clerkSpans,
  textRef,
  id,
}: {
  element: ReleaseCopyElement;
  reasons: readonly ReleaseReason[];
  clerkSpans: readonly ReleaseSpanInput[];
  textRef?: React.Ref<HTMLDivElement>;
  id?: string;
}) {
  const text = element.value ?? '';
  const spans = spansOf({ ...element, clerkSpans: [...clerkSpans] }, reasons);
  return (
    <div ref={textRef} id={id} className={styles.recordText}>
      {pieces(text, spans).map((p) =>
        p.kind === 'text' ? (
          <span key={p.start}>{p.text}</span>
        ) : (
          <span key={p.start}>
            <span data-skip="" className="sr-only">
              {p.span.replacement !== null
                ? `Replaced on the copy by ${p.span.replacement}: `
                : 'Withheld from the copy: '}
            </span>
            <span className={p.span.mandatory ? styles.systemSpan : styles.clerkSpan}>{p.text}</span>
            <span data-skip="" className={styles.replacement} aria-hidden="true">
              {placeholderOf(p.span)}
            </span>
            <span data-skip="" className="sr-only">
              {' '}
              (end)
            </span>
          </span>
        ),
      )}
    </div>
  );
}

/** The offset of a point in the container's record text, leaving out the marks (`data-skip`). */
function offsetIn(container: HTMLElement, node: Node, offset: number): number | undefined {
  if (!container.contains(node)) return undefined;
  const range = document.createRange();
  range.setStart(container, 0);
  range.setEnd(node, offset);
  const fragment = range.cloneContents();
  fragment.querySelectorAll('[data-skip]').forEach((n) => n.remove());
  return fragment.textContent?.length ?? 0;
}

export function FreeTextReview({
  element,
  reasons,
  hasRulingStep,
  canDecide,
  confirmFirst,
  isSaving,
  onInclude,
  onWithhold,
}: {
  element: ReleaseCopyElement;
  reasons: readonly ReleaseReason[];
  /** The agency's state has a ruling step (Texas: an Attorney General decision); only then is one mentioned. */
  hasRulingStep: boolean;
  canDecide: boolean;
  /** What the clerk has yet to confirm about the element: the server includes nothing before that (release.confirmation-needed). */
  confirmFirst?: 'age' | 'location';
  isSaving: boolean;
  onInclude: (spans: ReleaseSpanInput[], reviewed: boolean, note: string | undefined) => Promise<void>;
  onWithhold: () => void;
}) {
  const text = element.value ?? '';
  // A text changed since it was decided starts over: its earlier parts were at offsets in the old text.
  const [spans, setSpans] = useState<ReleaseSpanInput[]>(element.changedSinceDecided ? [] : element.clerkSpans);
  // Never ticked on opening: each inclusion is confirmed by whoever reads the text now (D15), and a text that changed
  // keeps its earlier "reviewed" on the server until it is decided again.
  const [reviewed, setReviewed] = useState(false);
  // No default: the clerk chooses the exception for what they withhold.
  const [reason, setReason] = useState('');
  const [words, setWords] = useState('');
  const [note, setNote] = useState(element.note ?? '');
  const [message, setMessage] = useState<string>();
  // What the clerk typed counts as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(reason !== '' || words !== '' || note !== (element.note ?? ''));
  const textRef = useRef<HTMLDivElement>(null);
  const chosen = reasons.find((r) => r.code === reason);
  const needsNote = spans.some((s) => reasons.find((r) => r.code === s.reasonCode)?.needsNote);
  const textId = `release-text-${element.key}`;

  const add = (found: { start: number; length: number }[]) => {
    const fresh = found.filter((f) => !spans.some((s) => s.start === f.start && s.length === f.length));
    if (fresh.length === 0) {
      setMessage('Nothing new to withhold there.');
      return;
    }
    setSpans((s) => [...s, ...fresh.map((f) => ({ ...f, reasonCode: reason }))].sort((a, b) => a.start - b.start));
    setReviewed(false);
    setMessage(fresh.length === 1 ? 'One part marked to withhold.' : `${fresh.length} parts marked to withhold.`);
  };

  const addSelection = () => {
    const container = textRef.current;
    const selection = window.getSelection();
    if (!container || !selection || selection.rangeCount === 0 || selection.isCollapsed) {
      setMessage('Select part of the text first, or type the words to withhold.');
      return;
    }
    const range = selection.getRangeAt(0);
    // A selection that runs past either edge of the text (a triple-click, a drag from outside) is cut at the edge.
    if (!range.intersectsNode(container)) {
      setMessage('Select part of this text, then press the button.');
      return;
    }
    const a = container.contains(range.startContainer)
      ? offsetIn(container, range.startContainer, range.startOffset)
      : 0;
    const b = container.contains(range.endContainer)
      ? offsetIn(container, range.endContainer, range.endOffset)
      : text.length;
    if (a === undefined || b === undefined || b <= a) {
      setMessage('Select part of this text, then press the button.');
      return;
    }
    add([{ start: a, length: Math.min(b, text.length) - a }]);
  };

  return (
    <div className={styles.reviewPanel}>
      {element.changedSinceDecided && (
        <p className={styles.refusal}>
          This text changed since it was decided. Read it again: the parts withheld before are cleared.
        </p>
      )}
      <ul className={styles.legend} aria-label="Key">
        <li>
          <span className={styles.systemSpan}>struck, solid outline</span> withheld by the system (cannot be removed)
        </li>
        <li>
          <span className={styles.clerkSpan}>struck, dashed outline</span> withheld by you
        </li>
        <li>
          <span className={styles.replacement}>[…]</span> what the copy prints instead
        </li>
        {(element.value ?? '').includes(victimMask) && (
          // Roadmap 1.27: the server masks, character for character, a victim's details you may not see.
          <li>
            <span aria-hidden="true">{victimMask.repeat(3)}</span> a victim’s details you may not see (a pseudonym is on
            file): the copy prints what is not withheld, so withhold them or ask a user who may see the victim’s name to
            decide this item
          </li>
        )}
      </ul>
      <MarkedText element={element} reasons={reasons} clerkSpans={spans} textRef={textRef} id={textId} />
      {canDecide && (
        <>
          <div className={styles.grid}>
            <SelectField
              label="Reason for the parts you withhold"
              options={reasons.map((r) => ({ id: r.code, label: r.label }))}
              selectedKey={reason || undefined}
              onSelectionChange={setReason}
              placeholder="Choose…"
              description={
                hasRulingStep && chosen?.needsRuling
                  ? 'Withholding under this exception needs an Attorney General decision.'
                  : undefined
              }
            />
            <div className={styles.actions}>
              <Button onPress={addSelection} isDisabled={!reason}>
                <Plus aria-hidden="true" />
                Withhold the selected text
              </Button>
            </div>
            <TextField
              label="Or withhold every occurrence of"
              description="Whole words, any case."
              help="A nickname, a relative's name, a description that identifies someone."
              value={words}
              onChange={setWords}
              autoComplete="off"
              maxLength={200}
            />
            <div className={styles.actions}>
              <Button
                onPress={() => {
                  const found = findOccurrences(text, words);
                  if (found.length === 0) setMessage(`"${words.trim()}" is not in the text.`);
                  else {
                    add(found);
                    setWords('');
                  }
                }}
                isDisabled={!reason || !words.trim()}
              >
                <Plus aria-hidden="true" />
                Withhold these words
              </Button>
            </div>
          </div>
          <p role="status" className={styles.muted}>
            {message}
          </p>
          {spans.length > 0 && (
            <ul className={styles.spanList} aria-label="Parts you withhold">
              {spans.map((s) => (
                <li key={`${s.start}-${s.length}`}>
                  <span>
                    &ldquo;{text.slice(s.start, s.start + s.length)}&rdquo; under{' '}
                    {reasons.find((r) => r.code === s.reasonCode)?.label ?? s.reasonCode}
                  </span>
                  <Button
                    variant="quiet"
                    onPress={() => {
                      setSpans((all) => all.filter((x) => x !== s));
                      setReviewed(false);
                    }}
                    aria-label={`Stop withholding "${text.slice(s.start, s.start + s.length)}"`}
                  >
                    <Trash2 aria-hidden="true" />
                    Remove
                  </Button>
                </li>
              ))}
            </ul>
          )}
          {needsNote && (
            <TextField
              label="The law relied on for the parts withheld"
              isRequired
              value={note}
              onChange={setNote}
              maxLength={500}
            />
          )}
          <CheckboxField
            label="I have read this text and withheld what the law requires. The system catches only what the record holds and the patterns it knows."
            isSelected={reviewed}
            onChange={setReviewed}
          />
          {confirmFirst && (
            <p className={styles.reasonText}>Confirm the {confirmFirst} before you include this text.</p>
          )}
          <div className={styles.actions}>
            <Button
              variant="primary"
              // A part withheld under a reason that names its law needs the note (ReleaseCopy.Decide, release.note).
              isDisabled={Boolean(confirmFirst) || !reviewed || (needsNote && !note.trim())}
              isPending={isSaving}
              onPress={() => void onInclude(spans, reviewed, needsNote ? note.trim() : undefined)}
            >
              Include, with the marked parts withheld
            </Button>
            <Button onPress={onWithhold} isDisabled={isSaving}>
              Withhold all of it…
            </Button>
          </div>
        </>
      )}
    </div>
  );
}
