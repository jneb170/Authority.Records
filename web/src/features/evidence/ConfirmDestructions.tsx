// The witness of items destroyed at once confirms them together (roadmap 1.11, D5 and D17; PR 10b): from My evidence, the items
// recorded as destroyed that name the user as witness, those they saw ticked, and one confirmation sent for each (the server takes one
// at a time). What was refused is listed with the server's words, and the rest stand. They are confirmed as of now; a destruction
// seen earlier and confirmed late, with its time and reason, is confirmed on the item's own page.
import { useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { ApiProblem } from '../../api/problems';
import { Button } from '../../components/Button';
import { CheckboxField } from '../../components/fields';
import { StatusMessage } from '../../components/StatusMessage';
import { confirmAct, evidenceKeys, evidenceQuery, type EvidenceListItem } from './api';
import { problemDetail } from './formErrors';
import styles from './evidence.module.css';

interface Outcome {
  confirmed: number;
  refused: { tag: string; why: string }[];
}

export function ConfirmDestructions({ rows }: { rows: EvidenceListItem[] }) {
  const queryClient = useQueryClient();
  const destroyed = rows.filter((r) => r.status === 'InStorage' && r.disposedKind);
  // None is ticked to begin with: the witness says of each that they saw it.
  const [seen, setSeen] = useState<ReadonlySet<string>>(new Set());
  const [progress, setProgress] = useState<string>();
  const [outcome, setOutcome] = useState<Outcome>();
  const outcomeRef = useRef<HTMLDivElement>(null);
  const chosen = destroyed.filter((r) => seen.has(r.id));

  const confirm = async () => {
    const result: Outcome = { confirmed: 0, refused: [] };
    setOutcome(undefined);
    for (const [index, row] of chosen.entries()) {
      setProgress(`Confirming ${index + 1} of ${chosen.length}…`);
      try {
        // Read now, not from a page left open: which act waits, and that it still waits for this user.
        const item = await queryClient.fetchQuery({ ...evidenceQuery(row.id), staleTime: 0 });
        if (!item.pendingWitnessEventId) throw new Error('Nothing on this item waits for a witness any more.');
        if (!item.disposedKind)
          throw new Error('It is no longer recorded as destroyed. Open the item to see what waits for you.');
        await confirmAct(row.id, item.pendingWitnessEventId);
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
    setSeen(new Set());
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
            Tick only what you saw destroyed. Each is on the record as destroyed, for good, once you confirm it.
          </p>
          <div className={styles.itemChoice}>
            {destroyed.map((r) => (
              <CheckboxField
                key={r.id}
                label={r.tagNumber}
                isSelected={seen.has(r.id)}
                isDisabled={progress !== undefined}
                onChange={(on) => {
                  const next = new Set(seen);
                  if (on) next.add(r.id);
                  else next.delete(r.id);
                  setSeen(next);
                }}
              />
            ))}
          </div>
          <div className={styles.actions}>
            <Button
              variant="primary"
              onPress={() => void confirm()}
              isDisabled={chosen.length === 0 || progress !== undefined}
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
                onPress={() => setSeen(all ? new Set() : new Set(destroyed.map((r) => r.id)))}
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
