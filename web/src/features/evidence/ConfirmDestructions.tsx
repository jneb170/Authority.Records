// The witness of items destroyed at once confirms them together (roadmap 1.11, D5 and D17; PR 10b): from My evidence, the items
// recorded as destroyed that name the user as witness. Ticking one reads and shows what was recorded, and that very act is what is
// confirmed, one at a time as the server takes them: one recorded again since is refused and read again. What was refused is listed with the server's words, and the rest stand. They are confirmed as of now; a destruction
// seen earlier and confirmed late, with its time and reason, is confirmed on the item's own page.
import { useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ApiProblem } from '../../api/problems';
import { Button } from '../../components/Button';
import { CheckboxField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { chainQuery, confirmAct, evidenceKeys, evidenceQuery, type CustodyEvent, type EvidenceListItem } from './api';
import { personText } from './display';
import { DispositionDetails } from './DispositionDetails';
import { problemDetail } from './formErrors';
import styles from './evidence.module.css';

/** What was recorded of a destruction, as the witness reads it: being read when it holds nothing yet. */
interface Shown {
  event?: CustodyEvent;
  isGone?: boolean;
  error?: unknown;
}

interface Outcome {
  confirmed: number;
  refused: { tag: string; why: string }[];
}

export function ConfirmDestructions({ rows, when }: { rows: EvidenceListItem[]; when: (utc: string) => string }) {
  const queryClient = useQueryClient();
  const destroyed = rows.filter((r) => r.status === 'InStorage' && r.disposedKind);
  // None is ticked to begin with: the witness says of each that they saw it.
  const [seen, setSeen] = useState<ReadonlyMap<string, Shown>>(new Map());
  const [progress, setProgress] = useState<string>();
  const [outcome, setOutcome] = useState<Outcome>();
  const outcomeRef = useRef<HTMLDivElement>(null);
  const chosen = destroyed.filter((r) => seen.has(r.id));
  const areRead = chosen.every((r) => seen.get(r.id)?.event);

  const show = async (row: EvidenceListItem) => {
    setSeen((prev) => new Map(prev).set(row.id, {}));
    let shown: Shown;
    try {
      const { events } = await queryClient.fetchQuery({ ...chainQuery(row.id), staleTime: 0 });
      const item = await queryClient.fetchQuery({ ...evidenceQuery(row.id), staleTime: 0 });
      const event = item.tagOnly
        ? undefined
        : events.find((e) => e.id === item.pendingWitnessEventId && e.kind === 'Destroyed');
      shown = event ? { event } : { isGone: true };
    } catch (error) {
      shown = { error };
    }
    // Unticked meanwhile: it stays so.
    setSeen((prev) => (prev.has(row.id) ? new Map(prev).set(row.id, shown) : prev));
  };
  const hide = (row: EvidenceListItem) => setSeen((prev) => new Map([...prev].filter(([id]) => id !== row.id)));

  const confirm = async () => {
    const result: Outcome = { confirmed: 0, refused: [] };
    setOutcome(undefined);
    for (const [index, row] of chosen.entries()) {
      setProgress(`Confirming ${index + 1} of ${chosen.length}…`);
      try {
        // The act that was shown, and no other: it may have been set aside and recorded again since.
        const eventId = seen.get(row.id)?.event?.id;
        const item = await queryClient.fetchQuery({ ...evidenceQuery(row.id), staleTime: 0 });
        if (item.tagOnly || !item.pendingWitnessEventId)
          throw new Error('Nothing on this item waits for a witness any more.');
        if (!eventId || item.pendingWitnessEventId !== eventId)
          throw new Error('What was recorded has changed since you read it. Tick it again to read it as it is now.');
        await confirmAct(row.id, eventId);
        result.confirmed += 1;
      } catch (e) {
        result.refused.push({
          tag: row.tagNumber,
          why:
            problemDetail(e) ??
            (e instanceof Error && !(e instanceof ApiProblem) ? e.message : 'It could not be confirmed.'),
        });
      }
    }
    await queryClient.invalidateQueries({ queryKey: evidenceKeys.all });
    setSeen(new Map());
    setProgress(undefined);
    setOutcome(result);
    requestAnimationFrame(() => outcomeRef.current?.focus());
  };

  if (destroyed.length === 0 && !outcome) return null;
  const all = chosen.length === destroyed.length;
  return (
    <div className={styles.stack}>
      <div ref={outcomeRef} tabIndex={-1}>
        {outcome && (
          <StatusMessage
            kind={outcome.refused.length > 0 ? 'error' : 'success'}
            title={`${outcome.confirmed.toLocaleString()} ${outcome.confirmed === 1 ? 'destruction' : 'destructions'} confirmed`}
            dismissible
            onDismiss={() => setOutcome(undefined)}
          >
            {outcome.refused.length > 0 && (
              <>
                <p>Not confirmed:</p>
                <ul>
                  {outcome.refused.map((r) => (
                    <li key={r.tag}>
                      <span className={styles.mono}>{r.tag}</span>: {r.why}
                    </li>
                  ))}
                </ul>
              </>
            )}
          </StatusMessage>
        )}
      </div>
      {destroyed.length > 0 && (
        <fieldset className={styles.fieldset} disabled={progress !== undefined}>
          <legend>Destructions you watched</legend>
          <p className={styles.muted}>
            Tick only what you saw destroyed, and read what was recorded of it. Each is on the record as destroyed, for
            good, once you confirm it.
          </p>
          <div className={styles.itemChoice}>
            {destroyed.map((r) => (
              <div key={r.id} className={seen.has(r.id) ? styles.itemChoiceOpen : undefined}>
                <CheckboxField
                  label={r.tagNumber}
                  isSelected={seen.has(r.id)}
                  isDisabled={progress !== undefined}
                  onChange={(on) => (on ? void show(r) : hide(r))}
                />
                <WhatWasRecorded tag={r.tagNumber} shown={seen.get(r.id)} when={when} />
              </div>
            ))}
          </div>
          <div className={styles.actions}>
            <Button
              variant="primary"
              onPress={() => void confirm()}
              isDisabled={chosen.length === 0 || !areRead || progress !== undefined}
              isPending={progress !== undefined}
            >
              {chosen.length === 0
                ? 'Confirm as witness'
                : `Confirm ${chosen.length} ${chosen.length === 1 ? 'destruction' : 'destructions'} as witness`}
            </Button>
            {destroyed.length > 1 && (
              <Button
                variant="quiet"
                isDisabled={progress !== undefined}
                onPress={() => {
                  if (all) setSeen(new Map());
                  else for (const r of destroyed) if (!seen.has(r.id)) void show(r);
                }}
              >
                {all ? 'Choose none' : 'I saw all of them'}
              </Button>
            )}
          </div>
          <p role="status" className={styles.muted}>
            {progress}
          </p>
        </fieldset>
      )}
    </div>
  );
}

function WhatWasRecorded({
  tag,
  shown,
  when,
}: {
  tag: string;
  shown: Shown | undefined;
  when: (utc: string) => string;
}) {
  if (!shown) return null;
  if (shown.error) return <ProblemMessage error={shown.error} action={`Could not read what was recorded of ${tag}`} />;
  if (shown.isGone)
    return <p className={styles.refusal}>Its destruction no longer waits for you. Open the item to see why.</p>;
  if (!shown.event)
    return (
      <p aria-busy="true" className={styles.muted}>
        Reading what was recorded…
      </p>
    );
  const e = shown.event;
  return (
    <div role="group" aria-label={`What was recorded of ${tag}`} className={styles.lines}>
      <p>
        Destroyed {when(e.occurredAtUtc)}, recorded by {personText(e.recordedByName, e.recordedByNumber)}
      </p>
      <DispositionDetails event={e} />
      {e.reason && <p className={styles.prewrap}>Reason: {e.reason}</p>}
    </div>
  );
}
