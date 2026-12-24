// The arrests and citations linked to a report (spec web-incidents, PR 5), as the classic page lists them: each row
// opens the record, and "Add arrest" or "Add citation" starts one linked to this report. A section for a record type
// the user cannot read is never shown empty: "No arrests" would be false (rule of 2026-11-26). A role that may add
// one but not read them sees the section with its Add link alone, as the Record card offered it before. Neither needs the report's lock: a link is saved with the arrest or citation.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import type { ReactNode } from 'react';
import type { AgencySettings } from '../../api/agency';
import { unlessDeleted } from '../../api/deletedRecords';
import { displayNamesQuery } from '../../api/users';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { LinkedRecordsNote } from '../../components/LinkedRecordsNote';
import { LockBadge } from '../../components/LockBadge';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { formatWallClock } from '../../time/wallClock';
import {
  incidentArrestsQuery,
  incidentCitationsQuery,
  incidentKeys,
  type Incident,
  type LinkedArrest,
  type LinkedCitation,
} from './api';
import styles from './incidents.module.css';

/**
 * Why no arrest or citation can be linked to the report now, or undefined when one can. The server refuses a link to
 * a voided or archived report (incident.link.voided, incident.link.archived, IncidentLinkRules) and any change while a
 * review is pending (IncidentReviewFreeze, incident.review.pending): the section says so instead of offering a form
 * that cannot be saved. An approved report takes links without an amendment (a link is not a change to what it says).
 */
export function linkRefusal(incident: Incident, noun: 'arrest' | 'citation'): string | undefined {
  if (incident.isVoided) return `A voided report takes no new ${noun}s.`;
  if (incident.status === 'Archived') return `An archived report takes no new ${noun}s.`;
  if (incident.reviewStatus === 'Pending')
    return `${noun === 'arrest' ? 'An arrest' : 'A citation'} can be added to this report once its review is decided.`;
  return undefined;
}

/** What starts an arrest or a citation from this report while its list is folded away; none where one cannot be added. */
export function addLinkedRecord(
  incident: Incident,
  user: CurrentUser,
  records: 'arrests' | 'citations',
): { link: ReactNode } | undefined {
  const arrest = records === 'arrests';
  const mayWrite = hasPermission(user, arrest ? Permissions.arrestWrite : Permissions.citationWrite);
  if (!mayWrite || incident.isDeleted || linkRefusal(incident, arrest ? 'arrest' : 'citation')) return undefined;
  return { link: arrest ? <AddArrest incidentId={incident.id} /> : <AddCitation incidentId={incident.id} /> };
}

/** A new arrest from this report (/app/arrests/new?incident=, #311) starts with it as the primary incident and comes back. */
const AddArrest = ({ incidentId }: { incidentId: string }) => (
  <Link className={styles.secondaryLink} to="/arrests/new" search={{ incident: incidentId }}>
    <Plus aria-hidden="true" />
    Add arrest
  </Link>
);

/** A new citation from this report (/app/citations/new?incident=) is linked to it, as the arrests' Add is. */
const AddCitation = ({ incidentId }: { incidentId: string }) => (
  <Link className={styles.secondaryLink} to="/citations/new" search={{ incident: incidentId }}>
    <Plus aria-hidden="true" />
    Add citation
  </Link>
);

interface SectionProps {
  incident: Incident;
  user: CurrentUser;
  settings: AgencySettings;
  headingId: string;
}

/** Lock holders' names, read only with records.read (the display-names route's permission). */
function useHolderNames(user: CurrentUser, ids: readonly (string | null | undefined)[]) {
  const query = displayNamesQuery(ids);
  const { data } = useQuery({
    ...query,
    enabled: query.enabled !== false && hasPermission(user, Permissions.recordsRead),
  });
  return data;
}

function lockCell(user: CurrentUser, names: Record<string, string> | undefined) {
  return (r: { isLocked: boolean; lockedByUserId?: string | null }) =>
    r.isLocked ? (
      <LockBadge
        isYou={r.lockedByUserId === user.userId}
        holder={r.lockedByUserId ? names?.[r.lockedByUserId] : undefined}
      />
    ) : (
      <span className={styles.muted}>Not locked</span>
    );
}

function Section<T>({
  title,
  headingId,
  error,
  rows,
  columns,
  rowKey,
  rowHref,
  emptyText,
  loadingText,
  add,
  canRead,
}: {
  title: string;
  headingId: string;
  error: unknown;
  rows: T[] | undefined;
  columns: DataColumn<T>[];
  rowKey: (row: T) => string;
  rowHref: (row: T) => string;
  emptyText: string;
  loadingText: string;
  add: ReactNode;
  /** False for a role that may add but not read: only the Add link shows, never a list or "none linked". */
  canRead: boolean;
}) {
  return (
    <section className={styles.card} aria-labelledby={headingId}>
      <h2 id={headingId} tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
        {title}
      </h2>
      {error ? (
        <ProblemMessage error={error} action={`Could not load the ${title.toLowerCase()} on this report`} />
      ) : null}
      {canRead && !error && !rows && (
        <p aria-busy="true" className={styles.muted}>
          {loadingText}
        </p>
      )}
      {canRead && rows && rows.length === 0 && <p className={styles.muted}>{emptyText}</p>}
      {canRead && rows && rows.length > 0 && (
        <DataTable label={title} columns={columns} rows={rows} rowKey={rowKey} rowHref={rowHref} />
      )}
      {add}
    </section>
  );
}

export function IncidentArrestsSection({ incident, user, settings, headingId }: SectionProps) {
  const queryClient = useQueryClient();
  const canRead = hasPermission(user, Permissions.arrestRead);
  const notDeleted = unlessDeleted(queryClient, incidentKeys.detail(incident.id));
  const { data, error } = useQuery({
    ...incidentArrestsQuery(incident.id),
    enabled: () => canRead && notDeleted(),
  });
  const names = useHolderNames(
    user,
    (data ?? []).map((a) => a.lockedByUserId),
  );
  const clock = settings.timeDisplayFormat;
  const columns: DataColumn<LinkedArrest>[] = [
    { id: 'number', header: 'Arrest number', width: 10, isRowHeader: true, phone: 'title', cell: (a) => a.arrestNum },
    {
      id: 'suspect',
      header: 'Suspect',
      // Roadmap 1.27: an arrested victim with a pseudonym comes as the pseudonym, or, for a user who may see the name,
      // with the pseudonym beside it.
      cell: (a) => withPseudonym(a.suspectName, a.pseudonym, a.nameWithheld),
    },
    {
      id: 'arrestedAt',
      header: 'Arrested',
      width: 11.5,
      cell: (a) => formatWallClock(a.arrestedAt, a.arrestedAtZone, clock, a.arrestedAtTimeUnknown),
    },
    { id: 'status', header: 'Status', phone: 'badge', cell: (a) => <StatusBadge status={a.status} /> },
    { id: 'lock', header: 'Lock', width: 5.5, cell: lockCell(user, names) },
  ];
  const refusal = linkRefusal(incident, 'arrest');
  const add =
    hasPermission(user, Permissions.arrestWrite) && !incident.isDeleted ? (
      refusal ? (
        <p className={styles.muted}>{refusal}</p>
      ) : (
        <>
          <LinkedRecordsNote className={styles.muted} />
          <AddArrest incidentId={incident.id} />
        </>
      )
    ) : null;
  return (
    <Section
      title="Arrests"
      headingId={headingId}
      error={error}
      rows={data}
      columns={columns}
      rowKey={(a) => a.id}
      rowHref={(a) => `/app/arrests/${a.id}`}
      emptyText="No arrests are linked to this report."
      loadingText="Loading the arrests…"
      add={add}
      canRead={canRead}
    />
  );
}

export function IncidentCitationsSection({ incident, user, settings, headingId }: SectionProps) {
  const queryClient = useQueryClient();
  const canRead = hasPermission(user, Permissions.citationRead);
  const notDeleted = unlessDeleted(queryClient, incidentKeys.detail(incident.id));
  const { data, error } = useQuery({
    ...incidentCitationsQuery(incident.id),
    enabled: () => canRead && notDeleted(),
  });
  const names = useHolderNames(
    user,
    (data ?? []).map((c) => c.lockedByUserId),
  );
  const clock = settings.timeDisplayFormat;
  const columns: DataColumn<LinkedCitation>[] = [
    {
      id: 'number',
      header: 'Citation number',
      width: 10,
      isRowHeader: true,
      phone: 'title',
      cell: (c) => c.citationNum,
    },
    {
      id: 'defendant',
      header: 'Defendant',
      cell: (c) => withPseudonym(c.defendantName, c.pseudonym, c.nameWithheld),
    },
    {
      id: 'issueDate',
      header: 'Issued on',
      width: 11.5,
      cell: (c) => formatWallClock(c.issueDate, c.issuedAtZone, clock, c.issuedAtTimeUnknown),
    },
    {
      id: 'issued',
      header: 'Issued',
      phone: 'badge',
      cell: (c) => (c.isIssued ? 'Issued' : 'Not yet issued'),
    },
    { id: 'lock', header: 'Lock', width: 5.5, cell: lockCell(user, names) },
  ];
  const refusal = linkRefusal(incident, 'citation');
  const add =
    hasPermission(user, Permissions.citationWrite) && !incident.isDeleted ? (
      refusal ? (
        <p className={styles.muted}>{refusal}</p>
      ) : (
        <>
          <LinkedRecordsNote className={styles.muted} />
          <AddCitation incidentId={incident.id} />
        </>
      )
    ) : null;
  return (
    <Section
      title="Citations"
      headingId={headingId}
      error={error}
      rows={data}
      columns={columns}
      rowKey={(c) => c.id}
      rowHref={(c) => `/app/citations/${c.id}`}
      emptyText="No citations are linked to this report."
      loadingText="Loading the citations…"
      add={add}
      canRead={canRead}
    />
  );
}

/** A name as the incident's list shows it: the pseudonym beside it for a user who may see the name (roadmap 1.27). */
function withPseudonym(
  name: string | null | undefined,
  pseudonym: string | null | undefined,
  withheld: boolean | null | undefined,
): string {
  if (!name) return '—';
  return pseudonym && !withheld ? `${name} (pseudonym on file: use ${pseudonym} on anything that leaves)` : name;
}
