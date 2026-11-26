// The incidents the arrest is linked to. Read mode lists them; edit mode stages links and unlinks, and another
// primary, sent with the arrest's Save (links.ts). The primary has no Unlink: the server refuses to unlink it. Shown
// only to a user who may read incidents (ArrestScreen decides).
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Star, Trash2, Undo2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SearchComboBox } from '../../components/SearchComboBox';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { arrestIncidentsQuery, incidentSearchQuery, type Arrest, type IncidentResult } from './api';
import { stageAdd, stagePrimary, stageRemove, undoRemove, type IncidentRef, type StagedLinks } from './links';
import { looksLikeSsn } from './searchTerm';
import { useDebouncedValue } from './useDebouncedValue';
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
}

const label = (i: { incidentNum: string; recordNumber: number }) => i.incidentNum || `Incident ${i.recordNumber}`;

export function IncidentLinks({ arrest, time, editing, staged, onStage, conflicts, refusal }: IncidentLinksProps) {
  const { data, error, isPending } = useQuery(arrestIncidentsQuery(arrest.id));
  const linked = (data ?? []).map((l) => ({
    id: l.incidentId,
    recordNumber: l.incidentRecordNumber,
    incidentNum: l.incidentNum,
    linkedAtUtc: l.linkedAtUtc as string | undefined,
  }));
  const linkedIds = linked.map((l) => l.id);
  const primaryId = staged.primaryIncidentId ?? arrest.primaryIncidentId ?? undefined;
  // A staged add someone else linked meanwhile is shown once, as linked (the save drops it too: reconcileLinks).
  const rows = [
    ...linked,
    ...staged.addIncidents.filter((i) => !linkedIds.includes(i.id)).map((i) => ({ ...i, linkedAtUtc: undefined })),
  ];

  return (
    <section className={styles.card} aria-labelledby="arrest-sec-incidents">
      <h2 id="arrest-sec-incidents" className={styles.cardTitle}>
        Incidents
      </h2>
      {refusal !== undefined && refusal !== null && (
        <ProblemMessage error={refusal} action="The incident links were not saved" />
      )}
      {error ? (
        <ProblemMessage error={error} action="Could not load the incidents" />
      ) : isPending ? (
        <p aria-busy="true">Loading the incidents…</p>
      ) : rows.length === 0 ? (
        <p className={styles.muted}>Not linked to an incident.</p>
      ) : (
        <ul className={styles.rows} aria-label="Incidents this arrest is linked to">
          {rows.map((row) => {
            const removed = staged.removeIncidentIds.includes(row.id);
            const added = row.linkedAtUtc === undefined;
            const isPrimary = row.id === primaryId;
            return (
              <li key={row.id} className={removed ? styles.inactive : undefined}>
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
                </span>
                <span className={styles.rowMeta}>
                  ID {row.recordNumber}
                  {row.linkedAtUtc && ` · linked ${formatInstant(utcInstant(row.linkedAtUtc), time.zone, time.clock)}`}
                </span>
                {conflicts.includes(row.id) && (
                  <span className={styles.rowMeta} role="alert">
                    This is now the primary incident, so it cannot be unlinked; the unlink was not sent.
                  </span>
                )}
                {editing && (
                  <span className={styles.linkRow}>
                    {removed ? (
                      <Button variant="quiet" onPress={() => onStage(undoRemove(staged, row.id))}>
                        <Undo2 aria-hidden="true" />
                        Undo unlink of {label(row)}
                      </Button>
                    ) : (
                      <>
                        {!isPrimary && (
                          <Button
                            variant="quiet"
                            onPress={() => onStage(stagePrimary(staged, row.id, arrest.primaryIncidentId))}
                          >
                            <Star aria-hidden="true" />
                            Make {label(row)} primary
                          </Button>
                        )}
                        {!isPrimary && (
                          <Button variant="quiet" onPress={() => onStage(stageRemove(staged, row.id))}>
                            <Trash2 aria-hidden="true" />
                            Unlink {label(row)}
                          </Button>
                        )}
                      </>
                    )}
                  </span>
                )}
              </li>
            );
          })}
        </ul>
      )}
      {editing && <IncidentSearch onChoose={(i) => onStage(stageAdd(staged, i, linkedIds))} />}
      {editing && (
        <p className={styles.asideNote}>Links and unlinks are saved with the arrest. The primary cannot be unlinked.</p>
      )}
    </section>
  );
}

function IncidentSearch({ onChoose }: { onChoose: (i: IncidentRef) => void }) {
  const [text, setText] = useState('');
  // An SSN-shaped term is never sent: it would travel in the search's URL (searchTerm.ts).
  const blocked = looksLikeSsn(text);
  const term = useDebouncedValue(blocked ? '' : text.trim());
  const { data, isFetching, error } = useQuery(incidentSearchQuery(term));
  // No results once the box is cleared (after a choice): the last search's results would reopen the list.
  const items: IncidentResult[] = text.trim() && !blocked ? (data?.page.items ?? []) : [];
  return (
    <>
      <SearchComboBox<IncidentResult>
        id="arrest-incident-search"
        label="Link an incident"
        description={
          blocked
            ? 'An SSN is never searched here, because it would be kept in the address.'
            : 'Incident number, ID, description, CFS or local number.'
        }
        inputValue={text}
        onInputChange={setText}
        items={items}
        getKey={(i) => i.id}
        textValue={(i) =>
          `${i.details.incidentNum || `Incident ${i.recordNumber}`} ${i.details.description ?? ''}${i.reviewStatus === 'Pending' ? ', waiting for review' : ''}`
        }
        renderItem={(i) => (
          <span>
            <strong>{i.details.incidentNum || `Incident ${i.recordNumber}`}</strong>
            <span className={styles.rowMeta}>
              {' '}
              · ID {i.recordNumber} · {i.status}
              {i.details.description ? ` · ${i.details.description}` : ''}
            </span>
            {/* Report approval (#250): while it waits for review the server refuses changes to its links. Said here so
                the officer knows before choosing; the server still decides. */}
            {i.reviewStatus === 'Pending' && (
              <span className={styles.tag}>Waiting for review: links cannot change</span>
            )}
          </span>
        )}
        onChoose={(i) => {
          onChoose({ id: i.id, recordNumber: i.recordNumber, incidentNum: i.details.incidentNum });
          setText('');
        }}
        // Still loading while the typed text waits out the pause, so "none" is never said before the search ran.
        isLoading={isFetching || term !== (blocked ? '' : text.trim())}
        emptyText="No incidents match."
        minLength={1}
      />
      {error && <ProblemMessage error={error} action="Could not search incidents" />}
    </>
  );
}
