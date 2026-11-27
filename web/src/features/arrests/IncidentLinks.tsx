// The incidents the arrest is linked to. Read mode lists them; edit mode stages links and unlinks, and another
// primary, sent with the arrest's Save (links.ts). The primary has no Unlink: the server refuses to unlink it. Shown
// only to a user who may read incidents (ArrestScreen decides).
// Each staging button replaces itself (Unlink becomes Undo, Make primary disappears), so focus moves to the row it
// acted on, which says what changed, and a polite status announces it.
import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Star, Trash2, Undo2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { ApiProblem } from '../../api/problems';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SearchComboBox } from '../../components/SearchComboBox';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { arrestIncidentsQuery, unlessDeleted, incidentSearchQuery, type Arrest, type IncidentResult } from './api';
import { stageAdd, stagePrimary, stageRemove, undoRemove, type IncidentRef, type StagedLinks } from './links';
import { looksLikeSsn } from './searchTerm';
import { useAnnouncement } from './useAnnouncement';
import { useDebounced } from '../../components/useDebounced';
import styles from './arrests.module.css';

export interface IncidentLinksProps {
  arrest: Arrest;
  time: { zone: string; clock: string };
  editing: boolean;
  staged: StagedLinks;
  onStage: (next: StagedLinks) => void;
  /** Staged unlinks not sent because the incident is the primary (reconcileLinks). */
  conflicts: readonly string[];
  /** A save refused because of a link (an incident waiting for review, `incident.review.pending`), in its words. */
  refusal: unknown;
  /** Typing in the search is the user's input: it renews the lock. */
  onActivity?: () => void;
}

const label = (i: { incidentNum: string; recordNumber: number }) => i.incidentNum || `Incident ${i.recordNumber}`;
const rowId = (id: string) => `arrest-incident-${id}`;
const searchId = 'arrest-incident-search';

/** Focus the row an action changed once it has re-rendered; the search box when the row is gone. */
function focusRow(id: string) {
  requestAnimationFrame(() => (document.getElementById(rowId(id)) ?? document.getElementById(searchId))?.focus());
}

export function IncidentLinks({
  arrest,
  time,
  editing,
  staged,
  onStage,
  conflicts,
  refusal,
  onActivity,
}: IncidentLinksProps) {
  const queryClient = useQueryClient();
  const { data, error, isPending } = useQuery({
    ...arrestIncidentsQuery(arrest.id),
    enabled: unlessDeleted(queryClient, arrest.id),
  });
  const [announcement, setAnnouncement] = useAnnouncement();
  const linked = (data ?? []).map((l) => ({
    id: l.incidentId,
    recordNumber: l.incidentRecordNumber,
    incidentNum: l.incidentNum,
    linkedAtUtc: l.linkedAtUtc as string | undefined,
    awaitingReview: undefined as boolean | undefined,
  }));
  const linkedIds = linked.map((l) => l.id);
  const primaryId = staged.primaryIncidentId ?? arrest.primaryIncidentId ?? undefined;
  // A staged add someone else linked meanwhile is shown once, as linked (the save drops it too: reconcileLinks).
  const rows = [
    ...linked,
    ...staged.addIncidents.filter((i) => !linkedIds.includes(i.id)).map((i) => ({ ...i, linkedAtUtc: undefined })),
  ];
  const onArrest = (id: string) => rows.some((r) => r.id === id) && !staged.removeIncidentIds.includes(id);
  // The staged links whose report waits for review: what the server's refusal is about. Linked incidents carry no
  // review status in the API, so the refusal may instead concern one being unlinked or made primary.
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
    : refusedLink?.recordNumber !== undefined
      ? `Incident ${refusedLink.recordNumber}`
      : undefined;

  const act = (next: StagedLinks, id: string, said: string) => {
    onStage(next);
    setAnnouncement(said);
    focusRow(id);
  };

  return (
    <section className={styles.card} aria-labelledby="arrest-sec-incidents">
      <h2 id="arrest-sec-incidents" className={styles.cardTitle}>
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
                  : 'The incident links were not saved. One of the incidents you are linking, unlinking or making primary is waiting for review'
          }
        />
      )}
      {/* When the links cannot be read, what is staged is still listed: it is sent with the save. */}
      {error && <ProblemMessage error={error} action="Could not load the incidents" />}
      {isPending && !error ? (
        <p aria-busy="true">Loading the incidents…</p>
      ) : rows.length === 0 ? (
        !error && <p className={styles.muted}>Not linked to an incident.</p>
      ) : (
        <ul className={styles.rows} aria-label="Incidents this arrest is linked to">
          {rows.map((row) => {
            const removed = staged.removeIncidentIds.includes(row.id);
            const added = row.linkedAtUtc === undefined;
            const isPrimary = row.id === primaryId;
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
                  {isPrimary && <span className={styles.tag}>Primary</span>}
                  {added && <span className={styles.tag}>To be linked on save</span>}
                  {removed && <span className={styles.tag}>To be unlinked on save</span>}
                  {row.awaitingReview && <span className={styles.tag}>Waiting for review: links cannot change</span>}
                  {refusedLink?.id === row.id && (
                    <span className={styles.tag}>{refusedLink.why}: the link was refused</span>
                  )}
                </span>
                <span className={styles.rowMeta}>
                  ID {row.recordNumber}
                  {row.linkedAtUtc && ` · linked ${formatInstant(utcInstant(row.linkedAtUtc), time.zone, time.clock)}`}
                </span>
                {conflicts.includes(row.id) && (
                  <span className={styles.rowMeta}>
                    This is now the primary incident, so it cannot be unlinked; the unlink was not sent.
                  </span>
                )}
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
                      !isPrimary && (
                        <>
                          <Button
                            variant="quiet"
                            onPress={() =>
                              act(
                                stagePrimary(staged, row.id, arrest.primaryIncidentId),
                                row.id,
                                `${label(row)} will be the primary incident on save.`,
                              )
                            }
                          >
                            <Star aria-hidden="true" />
                            Make {label(row)} primary
                          </Button>
                          <Button
                            variant="quiet"
                            onPress={() =>
                              act(
                                stageRemove(staged, row.id),
                                row.id,
                                added ? `${label(row)} will not be linked.` : `${label(row)} will be unlinked on save.`,
                              )
                            }
                          >
                            <Trash2 aria-hidden="true" />
                            Unlink {label(row)}
                          </Button>
                        </>
                      )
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
          onActivity={onActivity}
          isOnArrest={onArrest}
          onChoose={(i) => {
            const already = onArrest(i.id);
            onStage(stageAdd(staged, i, linkedIds));
            setAnnouncement(already ? `${label(i)} is already linked.` : `${label(i)} will be linked on save.`);
          }}
        />
      )}
      {editing && (
        <p className={styles.asideNote}>Links and unlinks are saved with the arrest. The primary cannot be unlinked.</p>
      )}
    </section>
  );
}

/** The incident search (also the new-arrest screen's). */
export function IncidentSearch({
  onChoose,
  isOnArrest,
  onActivity,
  id = searchId,
}: {
  onChoose: (i: IncidentRef) => void;
  isOnArrest: (id: string) => boolean;
  onActivity?: (() => void) | undefined;
  id?: string;
}) {
  const [text, setText] = useState('');
  // An SSN-shaped term is never sent: it would travel in the search's URL (searchTerm.ts).
  const blocked = looksLikeSsn(text);
  const term = useDebounced(blocked ? '' : text.trim());
  const { data, isFetching, error } = useQuery(incidentSearchQuery(term));
  // No results once the box is cleared (after a choice): the last search's results would reopen the list.
  // A voided or archived incident is not offered: the server refuses a link to one (incident.link.voided,
  // incident.link.archived, #317). Until the search can leave them out itself, this filter does; a refusal still shows
  // on the section, against the incident it names.
  const found = text.trim() && !blocked ? (data?.page.items ?? []) : [];
  const items: IncidentResult[] = found.filter((i) => i.status !== 'Voided' && i.status !== 'Archived');
  const leftOut = found.length - items.length;
  const name = (i: IncidentResult) => i.details.incidentNum || `Incident ${i.recordNumber}`;
  return (
    <>
      <SearchComboBox<IncidentResult>
        id={id}
        label="Link an incident"
        description={
          blocked
            ? 'An SSN is never searched here, because it would be kept in the address.'
            : 'Incident number, ID, description, CFS or local number.'
        }
        inputValue={text}
        onInputChange={(value) => {
          setText(value);
          onActivity?.();
        }}
        items={items}
        getKey={(i) => i.id}
        textValue={(i) =>
          [
            name(i),
            i.details.description ?? '',
            isOnArrest(i.id) ? 'already linked' : '',
            i.reviewStatus === 'Pending' ? 'waiting for review' : '',
          ]
            .filter(Boolean)
            .join(', ')
        }
        renderItem={(i) => (
          <span>
            <strong>{name(i)}</strong>
            <span className={styles.rowMeta}>
              {' '}
              · ID {i.recordNumber} · {i.status}
              {i.details.description ? ` · ${i.details.description}` : ''}
            </span>
            {isOnArrest(i.id) && <span className={styles.tag}>Already linked</span>}
            {/* Report approval (#250): while it waits for review the server refuses changes to its links. Said here so
                the officer knows before choosing; the server still decides. */}
            {i.reviewStatus === 'Pending' && (
              <span className={styles.tag}>Waiting for review: links cannot change</span>
            )}
          </span>
        )}
        onChoose={(i) => {
          onChoose({
            id: i.id,
            recordNumber: i.recordNumber,
            incidentNum: i.details.incidentNum,
            awaitingReview: i.reviewStatus === 'Pending',
          });
          setText('');
        }}
        // Still loading while the typed text waits out the pause, so "none" is never said before the search ran.
        isLoading={isFetching || term !== (blocked ? '' : text.trim())}
        emptyText={
          leftOut > 0
            ? `No incident that can be linked matches. ${leftOut === 1 ? 'One voided or archived incident is' : `${leftOut} voided or archived incidents are`} not offered.`
            : 'No incidents match.'
        }
        // A held-back term was never searched: the list stays closed rather than say nothing matched.
        minLength={blocked ? Number.POSITIVE_INFINITY : 1}
      />
      {error && <ProblemMessage error={error} action="Could not search incidents" />}
    </>
  );
}
