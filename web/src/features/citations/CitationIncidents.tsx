// The incidents the citation is linked to (Documents/specs/web-citations.md, "Record", "Incidents"). Read mode lists
// them; in Modify the shared incident search (no voided or archived incident offered) stages links and each row stages
// its unlink, with Undo, sent with the citation's Save (citationLinks.ts). A citation has no primary incident. Shown only
// to a user who may read incidents (CitationScreen decides). A save refused for a link (an incident waiting for review,
// or a link added to or removed from a voided or archived one, #317) is shown here, naming the incident, with everything
// staged kept. Each staging button replaces itself, so focus moves to the row it acted on, or to the search when the
// row is gone, and a polite status says what changed.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Trash2, Undo2 } from 'lucide-react';
import { ApiProblem } from '../../api/problems';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { IncidentSearch } from '../arrests/IncidentLinks';
import { useAnnouncement } from '../arrests/useAnnouncement';
import { citationIncidentsQuery, unlessDeleted } from './api';
import { stageAdd, stageRemove, undoRemove, type StagedCitationLinks } from './citationLinks';
import styles from './citations.module.css';

export interface CitationIncidentsProps {
  citationId: string;
  /** Formats a UTC instant in the agency's zone and clock. */
  when: (utc: string) => string;
  editing: boolean;
  staged: StagedCitationLinks;
  onStage: (next: StagedCitationLinks) => void;
  /** A save refused because of a link (one of `incidentLinkCodes`). */
  refusal: unknown;
  /** Typing in the search is the user's input: it renews the lock. */
  onActivity?: () => void;
}

/**
 * The save's refusals about one of its incident links, shown here rather than as the save's own error. The last is the
 * citation taken off an incident whose pseudonym hides a victim on a field contact linked to it (roadmap 1.17).
 */
export const incidentLinkCodes = [
  'incident.review.pending',
  'incident.link.voided',
  'incident.link.archived',
  'citation.pseudonym',
];

export const incidentSearchId = 'citation-incident-search';
const label = (i: { incidentNum: string; recordNumber: number }) => i.incidentNum || `Incident ${i.recordNumber}`;
const rowId = (id: string) => `citation-incident-${id}`;

function focusRow(id: string) {
  focusWhenPresent(() => document.getElementById(rowId(id)) ?? document.getElementById(incidentSearchId));
}

export function CitationIncidents({
  citationId,
  when,
  editing,
  staged,
  onStage,
  refusal,
  onActivity,
}: CitationIncidentsProps) {
  const queryClient = useQueryClient();
  const { data, error, isPending } = useQuery({
    ...citationIncidentsQuery(citationId),
    enabled: unlessDeleted(queryClient, citationId),
  });
  const [announcement, say] = useAnnouncement();
  const linked = (data ?? []).map((l) => ({
    id: l.incidentId,
    recordNumber: l.incidentRecordNumber,
    incidentNum: l.incidentNum,
    linkedAtUtc: l.linkedAtUtc as string | undefined,
    awaitingReview: undefined as boolean | undefined,
  }));
  const linkedIds = linked.map((l) => l.id);
  // A staged add someone else linked meanwhile is shown once, as linked (the save drops it too).
  const rows = [
    ...linked,
    ...staged.addIncidents.filter((i) => !linkedIds.includes(i.id)).map((i) => ({ ...i, linkedAtUtc: undefined })),
  ];
  const onCitation = (id: string) => rows.some((r) => r.id === id) && !staged.removeIncidentIds.includes(id);
  // The staged links whose report waits for review: what the server's refusal is about. Linked incidents carry no
  // review status in the API, so the refusal may instead concern one being unlinked.
  const awaiting = rows.filter((r) => r.awaitingReview).map(label);
  // A link refused for a voided or archived incident names it (`incidentId`, #317): the row says so.
  const refusedLink =
    refusal instanceof ApiProblem &&
    (refusal.code === 'incident.link.voided' || refusal.code === 'incident.link.archived')
      ? {
          id: refusal.problem.incidentId,
          recordNumber: refusal.problem.incidentRecordNumber,
          why: refusal.code === 'incident.link.voided' ? 'Voided' : 'Archived',
        }
      : undefined;
  const refusedRow = refusedLink && rows.find((r) => r.id === refusedLink.id);
  // Named from the row, or from the number the refusal carries when the incident is not one of them.
  const refusedName = refusedRow
    ? label(refusedRow)
    : refusedLink?.recordNumber !== undefined && refusedLink.recordNumber !== null
      ? `Incident ${refusedLink.recordNumber}`
      : undefined;

  const act = (next: StagedCitationLinks, id: string, said: string) => {
    onStage(next);
    say(said);
    focusRow(id);
  };

  return (
    <section className={styles.card} aria-labelledby="citation-incidents-title">
      <h2 id="citation-incidents-title" className={styles.cardTitle} tabIndex={-1}>
        Incidents
      </h2>
      {refusal !== undefined && refusal !== null && (
        <ProblemMessage
          error={refusal}
          action={
            refusedLink
              ? `The incident links were not saved${refusedName ? `: ${refusedName} is ${refusedLink.why.toLowerCase()}` : ''}`
              : !(refusal instanceof ApiProblem && refusal.code === 'incident.review.pending')
                ? 'The incident links were not saved'
                : awaiting.length > 0
                  ? `The incident links were not saved. Waiting for review: ${awaiting.join(', ')}`
                  : 'The incident links were not saved. One of the incidents you are linking or unlinking is waiting for review'
          }
        />
      )}
      {/* When the links cannot be read, what is staged is still listed: it is sent with the save. */}
      {error && <ProblemMessage error={error} action="Could not load the linked incidents" />}
      {/* While the list loads, what is staged already shows under this line. */}
      {isPending && !error && <p aria-busy="true">Loading the incidents…</p>}
      {rows.length === 0 ? (
        !isPending && !error && <p className={styles.muted}>Not linked to an incident.</p>
      ) : (
        <ul className={styles.rows} aria-label="Incidents this citation is linked to">
          {rows.map((row) => {
            const removed = staged.removeIncidentIds.includes(row.id);
            const added = row.linkedAtUtc === undefined;
            return (
              <li key={row.id} id={rowId(row.id)} tabIndex={-1} className={removed ? styles.inactive : undefined}>
                <span className={styles.rowTitle}>
                  {removed ? (
                    <del>{label(row)}</del>
                  ) : (
                    <Link to="/incidents/$incidentId" params={{ incidentId: row.id }}>
                      {label(row)}
                    </Link>
                  )}
                  {added && <span className={styles.tag}>To be linked on save</span>}
                  {removed && <span className={styles.tag}>To be unlinked on save</span>}
                  {row.awaitingReview && <span className={styles.tag}>Waiting for review: links cannot change</span>}
                  {refusedLink?.id === row.id && (
                    <span className={styles.tag}>{refusedLink.why}: the link was refused</span>
                  )}
                </span>
                <span className={styles.rowMeta}>
                  Record #{row.recordNumber}
                  {row.linkedAtUtc && ` · Linked ${when(row.linkedAtUtc)}`}
                </span>
                {editing && (
                  <span className={styles.linkRow}>
                    {removed ? (
                      <Button
                        variant="quiet"
                        onPress={() => act(undoRemove(staged, row.id), row.id, `${label(row)} stays linked.`)}
                      >
                        <Undo2 aria-hidden="true" />
                        Undo unlink of {label(row)}
                      </Button>
                    ) : (
                      <Button
                        variant="quiet"
                        onPress={() =>
                          act(
                            stageRemove(staged, row.id, linkedIds),
                            row.id,
                            added ? `${label(row)} will not be linked.` : `${label(row)} will be unlinked on save.`,
                          )
                        }
                      >
                        <Trash2 aria-hidden="true" />
                        Unlink {label(row)}
                      </Button>
                    )}
                  </span>
                )}
              </li>
            );
          })}
        </ul>
      )}
      <p role="status" className="sr-only">
        {announcement}
      </p>
      {editing && (
        <IncidentSearch
          id={incidentSearchId}
          onActivity={onActivity}
          isOnArrest={onCitation}
          onChoose={(i) => {
            const already = onCitation(i.id);
            onStage(stageAdd(staged, i, linkedIds));
            say(already ? `${label(i)} is already linked.` : `${label(i)} will be linked on save.`);
          }}
        />
      )}
      {editing && <p className={styles.asideNote}>Links and unlinks are saved with the citation.</p>}
    </section>
  );
}
