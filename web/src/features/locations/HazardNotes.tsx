// The hazard notes on a place (roadmap 1.12, D17), first on its page: a dog, weapons, a gate code. The agency's own, and apart from them
// what other agencies of the jurisdiction share. They belong to the agency and not to the shared location, so none of this takes the
// record's lock; a review, a change and a removal send the version the note was shown with, so nobody confirms what they have not read.
// The server decides what each reader is shown: a report they may not open, or on which a victim's name is hidden from them, reads "a report".
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Check, Pencil, Plus, Trash2, TriangleAlert } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { focusIfDialogLostIt, focusIfLost } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatWallDate } from '../../time/wallClock';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  displayNamesQuery,
  locationKeys,
  premiseNotesQuery,
  reviewPremiseNote,
  unlessDeleted,
  type PremiseNote,
} from './api';
import { HazardNoteDialog, RemoveHazardNoteDialog } from './HazardNoteDialogs';
import styles from './locations.module.css';

const isPast = (note: Pick<PremiseNote, 'state'>) => note.state === 'Lapsed' || note.state === 'Removed';

export interface HazardNotesProps {
  locationId: string;
  settings: AgencySettings;
  /** location.write: write, review, change, remove, and see the notes that are out of view. */
  canWrite: boolean;
  /** Opened from the review queue: the notes out of view are listed at once. */
  startsWithPast?: boolean;
}

export function HazardNotes({ locationId, settings, canWrite, startsWithPast = false }: HazardNotesProps) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const headingId = 'location-hazard-notes';
  const heading = useRef<HTMLHeadingElement>(null);
  const [showsPast, setShowsPast] = useState(startsWithPast && canWrite);
  const { data, error, isPlaceholderData } = useQuery({
    ...premiseNotesQuery(locationId, showsPast),
    enabled: unlessDeleted(locationId),
    // The list with the past notes takes the place of the one without them, not of nothing. Never another location's.
    placeholderData: (before) => (before?.locationId === locationId ? before : undefined),
  });
  const [writing, setWriting] = useState(false);
  const [changing, setChanging] = useState<PremiseNote>();
  const [removing, setRemoving] = useState<PremiseNote>();
  const [sending, setSending] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [done, setDone] = useState<string>();

  const notes = data?.notes ?? [];
  const shared = data?.shared ?? [];
  const current = notes.filter((n) => !isPast(n));
  const past = showsPast ? notes.filter(isPast) : [];
  const hasAny = current.length + shared.length > 0;

  const canReadNames = hasPermission(user, Permissions.recordsRead);
  const people = notes.flatMap((n) => [n.writtenByUserId, n.reviewedByUserId, n.removedByUserId]).filter(Boolean);
  const { data: names } = useQuery({
    ...displayNamesQuery(people),
    enabled: canReadNames && people.length > 0,
  });
  const by = (id: string | null | undefined) =>
    !id ? '' : id === user.userId ? ' by you' : names?.[id] ? ` by ${names[id]}` : '';
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);

  const reread = () => queryClient.invalidateQueries({ queryKey: locationKeys.notes(locationId) });
  const changed = async (text: string) => {
    setProblem(undefined);
    await reread();
    await queryClient.invalidateQueries({ queryKey: locationKeys.reviewQueues, refetchType: 'none' });
    setDone(text);
    focusIfDialogLostIt(() => heading.current);
  };
  const confirm = async (note: PremiseNote) => {
    if (sending) return;
    setSending(note.id);
    setProblem(undefined);
    setDone(undefined);
    try {
      await reviewPremiseNote(locationId, note);
      await changed(`${note.category} note reviewed: still true.`);
    } catch (e) {
      setProblem(e);
      // Somebody changed or removed it meanwhile: it is shown as it now is.
      await reread();
      // The button was off meanwhile, and may be gone now.
      focusIfLost(() => heading.current);
    } finally {
      setSending(undefined);
    }
  };

  // Two dogs are two notes: where a kind is listed twice, its buttons say which note by when it was written.
  const nameOf = (note: PremiseNote) =>
    notes.some((n) => n.id !== note.id && n.category === note.category)
      ? `${note.category} note written ${when(note.writtenAtUtc)}`
      : `${note.category} note`;

  const item = (note: PremiseNote) => (
    <li key={note.id} className={isPast(note) ? styles.notePast : undefined}>
      <p className={styles.noteText}>
        <strong>{note.category}</strong>
        {note.state === 'DueForReview' && <span className={styles.noteDue}>Due for review</span>}
        {note.state === 'Lapsed' && <span className={styles.noteDue}>Out of view: not reviewed in time</span>}
        {note.state === 'Removed' && <span className={styles.noteDue}>Removed</span>}
        {note.remarks && <span className={styles.noteRemarks}>{note.remarks}</span>}
      </p>
      <div className={styles.noteFoot}>
        <p className={styles.muted}>
          <NoteSource note={note} />
          {' · Written '}
          {when(note.writtenAtUtc)}
          {by(note.writtenByUserId)}
          {note.reviewedAtUtc && ` · Reviewed ${when(note.reviewedAtUtc)}${by(note.reviewedByUserId)}`}
          {note.state === 'Removed'
            ? ` · Removed${note.removedAtUtc ? ` ${when(note.removedAtUtc)}` : ''}${by(note.removedByUserId)}${note.removedReason ? `: ${note.removedReason}` : ''}`
            : note.state === 'Lapsed'
              ? ` · Out of view since ${formatWallDate(note.lapsesOn)}`
              : ` · Review by ${formatWallDate(note.reviewOn)}`}
        </p>
        {canWrite && note.state !== 'Removed' && (
          <div className={styles.noteActions}>
            {note.state !== 'Current' && (
              <Button
                variant="secondary"
                isDisabled={sending !== undefined}
                onPress={() => void confirm(note)}
                aria-label={`Still true: ${nameOf(note)}`}
              >
                <Check aria-hidden="true" />
                Still true
              </Button>
            )}
            <Button variant="quiet" onPress={() => setChanging(note)} aria-label={`Change the ${nameOf(note)}`}>
              <Pencil aria-hidden="true" />
              Change
            </Button>
            <Button variant="quiet" onPress={() => setRemoving(note)} aria-label={`Remove the ${nameOf(note)}`}>
              <Trash2 aria-hidden="true" />
              Remove
            </Button>
          </div>
        )}
      </div>
    </li>
  );

  return (
    <section
      className={hasAny ? `${styles.hazards} ${styles.hazardsPresent}` : styles.hazards}
      aria-labelledby={headingId}
    >
      <div className={styles.hazardsHead}>
        <h2 id={headingId} ref={heading} tabIndex={-1}>
          {hasAny && <TriangleAlert aria-hidden="true" />}
          Hazard notes
        </h2>
        {data && !hasAny && <p className={styles.muted}>None on this place.</p>}
        {!data && !error && (
          <p aria-busy="true" className={styles.muted}>
            Loading…
          </p>
        )}
        {canWrite && (
          <div className={styles.noteActions}>
            <Button variant="quiet" onPress={() => setShowsPast((shows) => !shows)}>
              {showsPast ? 'Hide past notes' : 'Show past notes'}
            </Button>
            <Button variant="secondary" onPress={() => setWriting(true)}>
              <Plus aria-hidden="true" />
              Add a hazard note
            </Button>
          </div>
        )}
      </div>
      {error && <ProblemMessage error={error} action="Could not load the hazard notes" />}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not review the hazard note"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      {current.length > 0 && (
        <ul className={styles.notes} aria-labelledby={headingId}>
          {current.map(item)}
        </ul>
      )}
      {shared.length > 0 && (
        <>
          <h3 className={styles.notesTitle}>From other agencies</h3>
          <ul className={styles.notes}>
            {shared.map((n, i) => (
              // It comes without an id: another agency's note is told, not pointed at.
              <li key={`${n.agencyName}-${n.categoryCode}-${i}`}>
                <p className={styles.noteText}>
                  <strong>{n.category}</strong>
                  {n.state === 'DueForReview' && <span className={styles.noteDue}>Due for review</span>}
                  {n.remarks && <span className={styles.noteRemarks}>{n.remarks}</span>}
                </p>
                <p className={styles.muted}>
                  {n.agencyName} · Review by {formatWallDate(n.reviewOn)}
                </p>
              </li>
            ))}
          </ul>
        </>
      )}
      {showsPast && data && (
        <>
          <h3 className={styles.notesTitle}>Past notes</h3>
          {past.length > 0 ? (
            <ul className={styles.notes}>{past.map(item)}</ul>
          ) : isPlaceholderData ? (
            <p aria-busy="true" className={styles.muted}>
              Loading…
            </p>
          ) : (
            <p className={styles.muted}>No note has lapsed or been removed.</p>
          )}
        </>
      )}
      {(writing || changing) && (
        <HazardNoteDialog
          locationId={locationId}
          note={changing}
          name={changing && nameOf(changing)}
          onCancel={() => {
            setWriting(false);
            setChanging(undefined);
          }}
          onReread={() => void reread()}
          onDone={async (category) => {
            const verb = changing ? 'changed' : 'added';
            setWriting(false);
            setChanging(undefined);
            await changed(`${category} note ${verb}.`);
          }}
        />
      )}
      {removing && (
        <RemoveHazardNoteDialog
          locationId={locationId}
          note={removing}
          name={nameOf(removing)}
          onCancel={() => setRemoving(undefined)}
          onReread={() => void reread()}
          onDone={async () => {
            const { category } = removing;
            setRemoving(undefined);
            await changed(`${category} note removed.`);
          }}
        />
      )}
    </section>
  );
}

const sources: Record<string, string> = {
  Report: 'From a report',
  Officer: 'From an officer',
  Owner: 'From the owner or manager',
  Other: 'From another source',
};

/** Where the note was learned: the report by a link, only where the server says which. */
function NoteSource({ note }: { note: PremiseNote }) {
  const { sourceOwnerId: id } = note;
  if (!id) return sources[note.sourceType] ?? sources['Other'];
  if (note.sourceOwnerType === 'Incident')
    return (
      <>
        From{' '}
        <Link to="/incidents/$incidentId" params={{ incidentId: id }}>
          an incident
        </Link>
      </>
    );
  if (note.sourceOwnerType === 'Arrest')
    return (
      <>
        From{' '}
        <Link to="/arrests/$arrestId" params={{ arrestId: id }}>
          an arrest
        </Link>
      </>
    );
  if (note.sourceOwnerType === 'Citation')
    return (
      <>
        From{' '}
        <Link to="/citations/$citationId" params={{ citationId: id }}>
          a citation
        </Link>
      </>
    );
  return sources['Report'];
}
