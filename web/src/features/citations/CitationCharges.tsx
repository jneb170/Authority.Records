// The citation's charges (Documents/specs/web-citations.md, "Record", "Charges"). Read mode lists them with the server's
// labels; in Modify the shared catalogue search (citation-eligible charges, as in effect on the issue date) stages adds
// and each row stages its removal, with Undo, sent with the citation's Save (citationLinks.ts). Shown only to a user who
// may read charges (CitationScreen decides). Whether a charge is in effect on the issue date is the server's answer
// (GET /charges/in-effect), never a comparison on screen; the save refuses a new one that is not
// (`charge.not-in-effect`), shown here with everything staged kept. As on the arrest, each staging button replaces
// itself, so focus moves to the row it acted on, or to the search when the row is gone, and a polite status says what
// changed.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Trash2, Undo2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { ChargePicker } from '../../components/ChargePicker';
import { ProblemMessage } from '../../components/ProblemMessage';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { useChargesInEffect } from '../../api/useChargesInEffect';
import { useAnnouncement } from '../arrests/useAnnouncement';
import { formatWallDate } from '../arrests/wallClock';
import { citationChargesQuery, unlessDeleted } from './api';
import {
  chargeOnCitation,
  stageChargeAdd,
  stageChargeRemove,
  undoChargeRemove,
  type StagedCitationLinks,
} from './citationLinks';
import styles from './citations.module.css';

export interface CitationChargesProps {
  citationId: string;
  /** Formats a UTC instant in the agency's zone and clock. */
  when: (utc: string) => string;
  editing: boolean;
  staged: StagedCitationLinks;
  onStage: (next: StagedCitationLinks) => void;
  /** The issue date (yyyy-mm-dd, as typed while editing): the search's effectiveOn and the "not in effect" warning. */
  issuedOn: string | undefined;
  /** A save refused for a charge (`charge.not-in-effect`), in the server's words. */
  refusal: unknown;
  /** Typing in the search is the user's input: it renews the lock. */
  onActivity?: () => void;
}

export const chargeSearchId = 'citation-charge-search';
const rowId = (id: string) => `citation-charge-${id}`;

function focusRow(id: string) {
  focusWhenPresent(() => document.getElementById(rowId(id)) ?? document.getElementById(chargeSearchId));
}

/**
 * The server's labels, the same for a linked row and a staged one: the level, the statute (code and citation), the
 * state's offence code only where the server gives one (never a DPS code outside Texas), the NIBRS label, said
 * to be one (it may read "not reportable").
 */
const chargeMeta = (c: {
  levelLabel?: string | null | undefined;
  statuteLabel?: string | null | undefined;
  statuteCitation?: string | null | undefined;
  dpsOffenseCode?: string | null | undefined;
  nibrsLabel?: string | null | undefined;
}) =>
  [
    c.levelLabel,
    c.statuteLabel || c.statuteCitation,
    c.dpsOffenseCode ? `Offense code ${c.dpsOffenseCode}` : undefined,
    c.nibrsLabel ? `NIBRS ${c.nibrsLabel}` : undefined,
  ]
    .filter(Boolean)
    .join(' · ');

interface Row {
  chargeId: string;
  offenseName: string;
  summary: string;
  isActive: boolean;
  isCitationEligible: boolean;
  linkedAtUtc?: string | undefined;
}

export function CitationCharges({
  citationId,
  when,
  editing,
  staged,
  onStage,
  issuedOn,
  refusal,
  onActivity,
}: CitationChargesProps) {
  const queryClient = useQueryClient();
  const { data, error, isPending } = useQuery({
    ...citationChargesQuery(citationId),
    enabled: unlessDeleted(queryClient, citationId),
  });
  const [announcement, say] = useAnnouncement();
  const linked = data ?? [];
  const linkedIds = linked.map((c) => c.chargeId);
  const rows: Row[] = [
    ...linked.map((c) => ({
      chargeId: c.chargeId,
      offenseName: c.offenseName,
      summary: chargeMeta(c),
      isActive: c.isActive,
      isCitationEligible: c.isCitationEligible,
      linkedAtUtc: c.linkedAtUtc,
    })),
    // A staged add someone else linked meanwhile is shown once, as linked (the save drops it too).
    ...staged.addCharges
      .filter((c) => !linkedIds.includes(c.id))
      .map((c) => ({
        chargeId: c.id,
        offenseName: c.offenseName,
        summary: chargeMeta(c),
        isActive: c.isActive,
        isCitationEligible: c.isCitationEligible,
      })),
  ];
  // The server's answer for every row, linked or staged; none while the date or the answer is unknown. A row being
  // removed is still asked about (so staging a removal does not ask again) but shows no warning.
  const effect = useChargesInEffect(
    issuedOn,
    rows.map((r) => r.chargeId),
  );

  const act = (next: StagedCitationLinks, id: string, said: string) => {
    onStage(next);
    say(said);
    focusRow(id);
  };

  return (
    <section className={styles.card} aria-labelledby="citation-charges-title">
      <h2 id="citation-charges-title" className={styles.cardTitle} tabIndex={-1}>
        Charges
      </h2>
      {refusal !== undefined && refusal !== null && (
        <ProblemMessage error={refusal} action="The charges were not saved" />
      )}
      {/* When the charges cannot be read, what is staged is still listed: it is sent with the save. */}
      {error && <ProblemMessage error={error} action="Could not load the charges" />}
      {/* While the list loads, what is staged already shows under this line. */}
      {isPending && !error && <p aria-busy="true">Loading the charges…</p>}
      {rows.length === 0 ? (
        !isPending && !error && <p className={styles.muted}>No charges on this citation.</p>
      ) : (
        <>
          {effect.checkFailed && <p className={styles.muted}>Could not check the charges against the issue date.</p>}
          <ul className={styles.rows} aria-label="Charges on this citation">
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
                  </span>
                  <span className={styles.rowMeta}>
                    {[
                      row.summary,
                      row.isCitationEligible ? 'Citation eligible' : undefined,
                      row.isActive ? undefined : 'Inactive',
                      row.linkedAtUtc ? `Linked ${when(row.linkedAtUtc)}` : undefined,
                    ]
                      .filter(Boolean)
                      .join(' · ') || '—'}
                  </span>
                  {/* The save refuses a new charge not in effect on the issue date; one already linked stays. */}
                  {inEffect === false && issuedOn && (
                    <span className={styles.rowMeta}>
                      Not in effect on {formatWallDate(issuedOn)}. Check the charge.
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
            id={chargeSearchId}
            label="Add a charge"
            effectiveOn={issuedOn}
            citationEligibleOnly
            description="Citation-eligible charges in effect on the issue date."
            isChosen={(chargeId) => chargeOnCitation(chargeId, linkedIds, staged)}
            onChoose={(charge) => {
              const kept = staged.removeChargeIds.includes(charge.id) && linkedIds.includes(charge.id);
              const already = chargeOnCitation(charge.id, linkedIds, staged);
              onStage(stageChargeAdd(staged, charge, linkedIds));
              say(
                kept
                  ? `${charge.offenseName} stays.`
                  : already
                    ? `${charge.offenseName} is already on the citation.`
                    : `${charge.offenseName} will be added on save.`,
              );
            }}
          />
        </div>
      )}
      {editing && <p className={styles.asideNote}>Charges are added and removed with the citation&rsquo;s Save.</p>}
    </section>
  );
}
