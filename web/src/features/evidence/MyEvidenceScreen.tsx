// My evidence (roadmap 1.11 PRs 9 and 10b; GET /api/v1/evidence/mine): what waits on the signed-in user, in the order it needs them.
// Hand-offs on their way to them and acts naming them as witness first (each confirmed on the item's page, in their own
// session), then submissions handed to them as custodian, then what they hold, then their own submissions not yet accepted.
// Each group lists at most 200 items, by tag; a row opens the item. The witness of items destroyed at once confirms them together
// (ConfirmDestructions, PR 10b).
import { useEffect, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ScanLine } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { DataTable } from '../../components/DataTable';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { maxPageSize, myEvidenceQuery, type EvidenceListItem, type MyEvidence, type TagOnlyItem } from './api';
import { todayIn } from './actTime';
import { ConfirmDestructions } from './ConfirmDestructions';
import { listColumns } from './EvidenceListScreen';
import { EvidencePrintPointer, useEvidenceLabels } from './EvidenceParts';
import styles from './evidence.module.css';

interface Group {
  key: keyof MyEvidence;
  title: string;
  description: string;
  empty: string;
}

const groups: Group[] = [
  {
    key: 'toReceive',
    title: 'On its way to you',
    description: 'Handed or checked out to you. Open each item and record receiving it once it is in your hands.',
    empty: 'Nothing is on its way to you.',
  },
  {
    key: 'toWitness',
    title: 'Waiting for you as witness',
    description: 'Acts that name you as witness. Open each item and confirm only what you saw.',
    empty: 'No act waits for your confirmation.',
  },
  {
    key: 'toAccept',
    title: 'Handed to you to accept',
    description: 'Submissions handed to you as custodian, to accept into storage or send back.',
    empty: 'No submission is handed to you.',
  },
  {
    key: 'holding',
    title: 'In your hands',
    description: 'Checked out to you, sent back to you, or on their way from you to someone else.',
    empty: 'You hold no evidence.',
  },
  {
    key: 'submitted',
    title: 'Your submissions not yet accepted',
    description: 'What you submitted that a custodian has not accepted yet.',
    empty: 'Every submission of yours is accepted.',
  },
];

export function MyEvidenceScreen() {
  const user = useCurrentUser();
  const { data, error } = useQuery(myEvidenceQuery);
  const { data: settings } = useAgencySettings();
  const labels = useEvidenceLabels();
  const canAct = hasPermission(user, Permissions.evidenceCustody) || hasPermission(user, Permissions.evidenceIntake);

  useEffect(() => {
    document.title = 'My evidence — Authority Records';
  }, []);

  const when = (utc: string) =>
    settings ? formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat) : '…';
  const columns = listColumns({
    partyLabel: labels.party,
    categoryLabel: labels.category,
    meId: user.userId,
    when,
    today: settings ? todayIn(settings.timeZoneId) : '',
  });
  const waiting = data ? data.toReceive.length + data.toWitness.length + data.toAccept.length : 0;

  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Evidence"
        title="My evidence"
        meta={
          data
            ? waiting > 0
              ? `${waiting} ${waiting === 1 ? 'item waits' : 'items wait'} for you`
              : 'Nothing waits for you'
            : 'What waits for you, and what you hold'
        }
        actions={
          <div className={styles.headerActions}>
            <Link className={styles.secondaryLink} to="/evidence" search={{}}>
              All evidence
            </Link>
            {canAct && (
              <Link className={styles.primaryLink} to="/evidence/scan">
                <ScanLine aria-hidden="true" />
                Scan station
              </Link>
            )}
          </div>
        }
      />
      {/* Beside what was read before, not in its place: what became of the confirmations sent is said there. */}
      {error && <ProblemMessage error={error} action="Could not load your evidence" />}
      {!data ? (
        !error && (
          <p aria-busy="true" className={styles.muted}>
            Loading your evidence…
          </p>
        )
      ) : (
        <div className={styles.groups}>
          {groups.map((g) => (
            <GroupCard key={g.key} group={g} rows={data[g.key]} columns={columns}>
              {g.key === 'toWitness' && hasPermission(user, Permissions.evidenceIntake) && (
                <ConfirmDestructions rows={data.toWitness} when={when} />
              )}
            </GroupCard>
          ))}
        </div>
      )}
    </>
  );
}

function GroupCard({
  group,
  rows,
  columns,
  children,
}: {
  group: Group;
  rows: (EvidenceListItem | TagOnlyItem)[];
  columns: ReturnType<typeof listColumns>;
  children?: ReactNode;
}) {
  const id = `my-evidence-${group.key}`;
  return (
    <section className={styles.card} aria-labelledby={id}>
      <h2 id={id} className={styles.cardTitle}>
        {group.title} <span className={styles.muted}>({rows.length.toLocaleString()})</span>
      </h2>
      <p className={styles.muted}>{group.description}</p>
      <DataTable
        label={group.title}
        columns={columns.filter((c) => c.id !== 'intake')}
        rows={rows}
        rowKey={(i) => i.id}
        rowHref={(i) => `/app/evidence/${i.id}`}
        empty={group.empty}
      />
      {rows.length >= maxPageSize && (
        <p className={styles.muted}>
          The first {maxPageSize} are shown. The evidence list’s “Held by me” tab pages through every item you hold.
        </p>
      )}
      {children}
    </section>
  );
}
