// The arrest's charges. Read mode lists them; edit mode stages adds (the shared catalogue search, filtered to the arrest
// date) and removes, with undo, sent with the arrest's Save (links.ts). Shown only to a user who may read charges
// (ArrestScreen decides); what a row says comes from the server's catalogue, never a state's code list of our own.
// As with the incidents, each staging button replaces itself, so focus moves to the row it acted on, or to the search
// when the row is gone, and a polite status says what changed.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Trash2, Undo2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { ChargePicker, chargeSummary } from '../../components/ChargePicker';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { useChargesInEffect } from '../../api/useChargesInEffect';
import { arrestChargesQuery, unlessDeleted, type Arrest } from './api';
import { chargeOnArrest, stageChargeAdd, stageChargeRemove, undoChargeRemove, type StagedLinks } from './links';
import { useAnnouncement } from './useAnnouncement';
import { formatWallDate } from './wallClock';
import styles from './arrests.module.css';
import { focusWhenPresent } from '../../components/focusAfterDialog';

export interface ArrestChargesProps {
  arrest: Arrest;
  time: { zone: string; clock: string };
  editing: boolean;
  staged: StagedLinks;
  onStage: (next: StagedLinks) => void;
  /** The arrest date (yyyy-mm-dd, as typed): the search's effectiveOn and the "not in effect" warning. */
  arrestedOn: string | undefined;
  /** Typing in the search is the user's input: it renews the lock. */
  onActivity?: () => void;
}

const rowId = (id: string) => `arrest-charge-${id}`;
/** The shared one-line summary, with the server's statute label (code and citation, ChargeLabels.Statute). */
const summary = (c: Parameters<typeof chargeSummary>[0] & { statuteLabel?: string | null | undefined }) =>
  chargeSummary({ ...c, statuteCitation: c.statuteLabel || c.statuteCitation });
const searchId = 'arrest-charge-search';

function focusRow(id: string) {
  focusWhenPresent(() => document.getElementById(rowId(id)) ?? document.getElementById(searchId));
}

interface Row {
  chargeId: string;
  offenseName: string;
  summary: string;
  isActive: boolean;
  isCitationEligible: boolean;
  linkedAtUtc?: string | undefined;
}

export function ArrestCharges({ arrest, time, editing, staged, onStage, arrestedOn, onActivity }: ArrestChargesProps) {
  const queryClient = useQueryClient();
  const { data, error, isPending } = useQuery({
    ...arrestChargesQuery(arrest.id),
    enabled: unlessDeleted(queryClient, arrest.id),
  });
  const [announcement, say] = useAnnouncement();
  const linked = data ?? [];
  const linkedIds = linked.map((c) => c.chargeId);
  const rows: Row[] = [
    ...linked.map((c) => ({
      chargeId: c.chargeId,
      offenseName: c.offenseName,
      summary: summary(c),
      isActive: c.isActive,
      isCitationEligible: c.isCitationEligible,
      linkedAtUtc: c.linkedAtUtc,
    })),
    // A staged add someone else linked meanwhile is shown once, as linked.
    ...staged.addCharges
      .filter((c) => !linkedIds.includes(c.id))
      .map((c) => ({
        chargeId: c.id,
        offenseName: c.offenseName,
        summary: summary(c),
        isActive: c.isActive,
        isCitationEligible: c.isCitationEligible,
      })),
  ];
  // The server's answer for every row, linked or staged; none while the date or the answer is unknown. A row being
  // removed is still asked about (so staging a removal does not ask again) but shows no warning.
  const effect = useChargesInEffect(
    arrestedOn,
    rows.map((r) => r.chargeId),
  );

  const act = (next: StagedLinks, id: string, said: string) => {
    onStage(next);
    say(said);
    focusRow(id);
  };

  return (
    <section className={styles.card} aria-labelledby="arrest-sec-charges">
      <h2 id="arrest-sec-charges" className={styles.cardTitle}>
        Charges
      </h2>
      {/* When the charges cannot be read, what is staged is still listed: it is sent with the save. */}
      {error && <ProblemMessage error={error} action="Could not load the charges" />}
      {isPending && !error ? (
        <p aria-busy="true">Loading the charges…</p>
      ) : rows.length === 0 ? (
        !error && <p className={styles.muted}>No charges linked.</p>
      ) : (
        <>
          {effect.checkFailed && <p className={styles.muted}>Could not check the charges against the arrest date.</p>}
          <ul className={styles.rows} aria-label="Charges on this arrest">
            {rows.map((row) => {
              const removed = staged.removeChargeIds.includes(row.chargeId);
              const added = row.linkedAtUtc === undefined;
              const inEffect = removed ? undefined : effect.inEffect(row.chargeId);
              return (
                <li
                  key={row.chargeId}
                  id={rowId(row.chargeId)}
                  tabIndex={-1}
                  className={removed || !row.isActive ? styles.inactive : undefined}
                >
                  <span className={styles.rowTitle}>
                    {removed ? <del>{row.offenseName}</del> : row.offenseName}
                    {added && <span className={styles.tag}>To be added on save</span>}
                    {removed && <span className={styles.tag}>To be removed on save</span>}
                    {!row.isActive && <span className={styles.tag}>Inactive</span>}
                    {row.isCitationEligible && <span className={styles.tag}>Citation eligible</span>}
                  </span>
                  <span className={styles.rowMeta}>{row.summary || '—'}</span>
                  {row.linkedAtUtc && (
                    <span className={styles.rowMeta}>
                      Linked {formatInstant(utcInstant(row.linkedAtUtc), time.zone, time.clock)}
                    </span>
                  )}
                  {/* The save does not check effective dates, so this warns and does not block. */}
                  {inEffect === false && arrestedOn && (
                    <span className={styles.rowMeta}>
                      Not in effect on {formatWallDate(arrestedOn)}. Check the charge.
                    </span>
                  )}
                  {editing && (
                    <span className={styles.linkRow}>
                      {removed ? (
                        <Button
                          variant="quiet"
                          onPress={() =>
                            act(undoChargeRemove(staged, row.chargeId), row.chargeId, `${row.offenseName} stays.`)
                          }
                        >
                          <Undo2 aria-hidden="true" />
                          Undo removal of {row.offenseName}
                        </Button>
                      ) : (
                        <Button
                          variant="quiet"
                          onPress={() =>
                            act(
                              stageChargeRemove(staged, row.chargeId, linkedIds),
                              row.chargeId,
                              added
                                ? `${row.offenseName} will not be added.`
                                : `${row.offenseName} will be removed on save.`,
                            )
                          }
                        >
                          <Trash2 aria-hidden="true" />
                          Remove {row.offenseName}
                        </Button>
                      )}
                    </span>
                  )}
                </li>
              );
            })}
          </ul>
        </>
      )}
      <p role="status" className="sr-only">
        {announcement}
      </p>
      {editing && (
        // Typing in the shared search renews the lock: the search box is the only input here.
        <div onInputCapture={onActivity}>
          <ChargePicker
            id={searchId}
            label="Add a charge"
            effectiveOn={arrestedOn}
            isChosen={(chargeId) => chargeOnArrest(chargeId, linkedIds, staged)}
            onChoose={(charge) => {
              const kept = staged.removeChargeIds.includes(charge.id) && linkedIds.includes(charge.id);
              const already = chargeOnArrest(charge.id, linkedIds, staged);
              onStage(stageChargeAdd(staged, charge, linkedIds));
              say(
                kept
                  ? `${charge.offenseName} stays.`
                  : already
                    ? `${charge.offenseName} is already on the arrest.`
                    : `${charge.offenseName} will be added on save.`,
              );
            }}
          />
        </div>
      )}
      {editing && <p className={styles.asideNote}>Charges are added and removed with the arrest&rsquo;s Save.</p>}
    </section>
  );
}
