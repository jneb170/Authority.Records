// An organization's people on its profile (roadmap 1.13 PR 5b; D11 to D15): its contacts by role, current and past, each
// with its review state, then the names whose employer row names it (for the types that list them, D12). Read from
// GET /names/{id}/people, the only read of an organization's contacts (A3), which passes every name through the name
// index's filter. Contacts are added, corrected, marked reviewed and removed while the user edits the organization
// (holds its lock), as every detail of a name; an employee row is the person's own employer entry, changed on their page.
import { useState, type ReactNode } from 'react';
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { CheckCheck, Pencil, Plus, Trash2 } from 'lucide-react';
import type { AgencySettings } from '../../../api/agency';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { Pager } from '../../../components/Pager';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { displayNamesQuery, unlessDeleted, type Name } from '../api';
import { RecordedText } from '../profile/RecordedText';
import { ContactDialog } from './ContactDialog';
import { heldText, ReviewState } from './organizationText';
import {
  PersonKinds,
  organizationPeopleKey,
  organizationPeopleQuery,
  peoplePageSize,
  personText,
  removeContact,
  reviewContact,
  type OrganizationPerson,
} from './peopleApi';
import names from '../names.module.css';
import { Dd } from '../../../components/Value';

export function OrganizationPeople({
  name,
  editing,
  canWrite,
  settings,
  today,
  onActivity,
}: {
  name: Name;
  /** The user holds the organization's lock: contacts may change. */
  editing: boolean;
  /** name.write on a name not merged away. */
  canWrite: boolean;
  settings: AgencySettings;
  /** The agency's calendar date (YYYY-MM-DD): no date after it. */
  today: string;
  /** Each change counts as activity on the organization, which keeps its lock. */
  onActivity: () => void;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(peoplePageSize);
  const {
    data,
    error: readError,
    isPlaceholderData,
  } = useQuery({
    ...organizationPeopleQuery(name.id, page, pageSize),
    enabled: unlessDeleted(queryClient, name.id),
    placeholderData: keepPreviousData,
  });
  const rows = data?.items ?? [];
  // The server answers a page past the end with its last page (a removal can leave the list there): the pager follows
  // the page it answered, not the one asked for.
  if (data && !isPlaceholderData && data.pageNumber >= 1 && data.pageNumber !== page) setPage(data.pageNumber);
  const canReadNames = hasPermission(user, Permissions.recordsRead);
  const recorders = canReadNames
    ? [...new Set(rows.map((r) => r.provenance.recordedByUserId).filter((id): id is string => Boolean(id)))].sort()
    : [];
  const { data: recorderNames } = useQuery(displayNamesQuery(recorders));
  const mayChange = editing && canWrite;
  const [open, setOpen] = useState<{ item?: OrganizationPerson | undefined }>();
  const [removing, setRemoving] = useState<OrganizationPerson>();
  const [reviewing, setReviewing] = useState<string>();
  const [done, setDone] = useState<string>();
  const [error, setError] = useState<{ error: unknown; action: string }>();

  // Changes belong to the edit: once the lock is let go, lapses or is lost, an open dialog or question is withdrawn.
  const [couldChange, setCouldChange] = useState(mayChange);
  if (mayChange !== couldChange) {
    setCouldChange(mayChange);
    if (!mayChange) {
      setOpen(undefined);
      setRemoving(undefined);
    }
  }

  // The people, and what shows the same rows elsewhere: a location's "Organizations here" and the contact's own profile.
  const refresh = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: organizationPeopleKey(name.id) }),
      queryClient.invalidateQueries({ queryKey: ['locations', 'organizations'] }),
      queryClient.invalidateQueries({ queryKey: ['names', 'profile'] }),
    ]);
  const start = (item?: OrganizationPerson) => {
    onActivity();
    setDone(undefined);
    setError(undefined);
    setOpen({ item });
  };
  const remove = async () => {
    const row = removing;
    setRemoving(undefined);
    if (!row?.contactItemId) return;
    onActivity();
    setError(undefined);
    setDone(undefined);
    try {
      await removeContact(name.id, row.contactItemId);
      await refresh();
      setDone(`${personText(row)} removed as ${(row.roleLabel ?? 'contact').toLowerCase()}.`);
      // The row and its Remove button have gone: the focus goes to the section's heading.
      document.getElementById('organization-people')?.focus();
    } catch (e) {
      setError({ error: e, action: 'Could not remove the contact' });
      // A refusal may be because someone else removed it already: the list shows what is there now.
      void refresh();
    }
  };
  const review = async (row: OrganizationPerson) => {
    if (!row.contactItemId || reviewing) return;
    onActivity();
    setError(undefined);
    setDone(undefined);
    setReviewing(row.contactItemId);
    try {
      await reviewContact(name.id, row.contactItemId);
      await refresh();
      setDone(`${personText(row)} marked reviewed today as ${(row.roleLabel ?? 'contact').toLowerCase()}.`);
    } catch (e) {
      setError({ error: e, action: 'Could not mark the contact reviewed' });
    } finally {
      setReviewing(undefined);
    }
  };

  const contacts = rows.filter((r) => r.kind === PersonKinds.contact);
  const employees = rows.filter((r) => r.kind === PersonKinds.employee);
  const total = data?.totalCount ?? 0;

  return (
    <section className={names.card} aria-labelledby="organization-people">
      <div className={names.detailHead}>
        <h2 id="organization-people" className={names.cardTitle} tabIndex={-1}>
          People {data && <span className={names.count}>{total}</span>}
        </h2>
        {mayChange && (
          <Button onPress={() => start()}>
            <Plus aria-hidden="true" />
            Add a contact
          </Button>
        )}
      </div>
      <p className={names.muted}>
        Its contacts (owners, managers, key holders, emergency and alarm contacts), then the people whose employer it
        is.
        {!mayChange && canWrite && ' Press Modify to add, correct, review or remove a contact.'}
      </p>
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      {error && <ProblemMessage error={error.error} action={error.action} onDismiss={() => setError(undefined)} />}
      {/* A failed read again keeps the list it had, with the error above it. */}
      {readError && <ProblemMessage error={readError} action="Could not load the organization's people" />}
      {!data ? (
        !readError && <p aria-busy="true">Loading the people…</p>
      ) : rows.length === 0 ? (
        <p className={names.empty}>No contact or employee is recorded.</p>
      ) : (
        <>
          {contacts.length > 0 && (
            <PeopleList
              id="organization-contacts"
              title="Contacts"
              rows={contacts}
              render={(row) => (
                <ContactFacts
                  row={row}
                  recorded={
                    <RecordedText
                      provenance={row.provenance}
                      who={
                        row.provenance.recordedByUserId ? recorderNames?.[row.provenance.recordedByUserId] : undefined
                      }
                      settings={settings}
                    />
                  }
                />
              )}
              actions={(row) =>
                mayChange &&
                row.contactItemId && (
                  <div className={names.formActions}>
                    <Button
                      onPress={() => void review(row)}
                      // Not disabled while one is sent (the press is ignored instead), so the focus stays on it.
                      aria-label={`Mark ${personText(row)} reviewed as ${row.roleLabel ?? 'contact'}`}
                    >
                      <CheckCheck aria-hidden="true" />
                      Mark reviewed
                    </Button>
                    <Button
                      onPress={() => start(row)}
                      aria-label={`Correct ${personText(row)} as ${row.roleLabel ?? 'contact'}`}
                    >
                      <Pencil aria-hidden="true" />
                      Correct
                    </Button>
                    <Button
                      variant="quiet"
                      onPress={() => setRemoving(row)}
                      aria-label={`Remove ${personText(row)} as ${row.roleLabel ?? 'contact'}`}
                    >
                      <Trash2 aria-hidden="true" />
                      Remove
                    </Button>
                  </div>
                )
              }
            />
          )}
          {employees.length > 0 && (
            <PeopleList
              id="organization-employees"
              title="Employees"
              note="From each person’s employment entries: change one on that person’s page."
              rows={employees}
              render={(row) => (
                <>
                  <Fact label="Occupation">{row.occupation || 'Not recorded'}</Fact>
                  <Fact label="Employed">{heldText(row.fromDate, row.toDate)}</Fact>
                </>
              )}
            />
          )}
          {total > pageSize && (
            <Pager
              label="People pages"
              page={page}
              pageSize={pageSize}
              totalCount={total}
              onPageChange={setPage}
              onPageSizeChange={(size) => {
                setPageSize(size);
                setPage(1);
              }}
            />
          )}
        </>
      )}

      {open && (
        <ContactDialog
          organization={name}
          item={open.item}
          today={today}
          onActivity={onActivity}
          onCancel={() => setOpen(undefined)}
          onSaved={async (text) => {
            setOpen(undefined);
            await refresh();
            setDone(text);
          }}
        />
      )}
      <ConfirmDialog
        isOpen={removing !== undefined}
        title={`Remove ${removing ? personText(removing) : 'this contact'} as ${(removing?.roleLabel ?? 'contact').toLowerCase()}?`}
        confirmLabel="Remove"
        onCancel={() => setRemoving(undefined)}
        onConfirm={() => void remove()}
      >
        For a contact entered in error. It is kept in the organization’s history, with who removed it and when. A
        contact who no longer holds the role is corrected with the date it ended instead, so the history stays.
      </ConfirmDialog>
    </section>
  );
}

function PeopleList({
  id,
  title,
  note,
  rows,
  render,
  actions,
}: {
  id: string;
  title: string;
  note?: string;
  rows: OrganizationPerson[];
  render: (row: OrganizationPerson) => ReactNode;
  actions?: (row: OrganizationPerson) => ReactNode;
}) {
  return (
    <section aria-labelledby={id} className={names.detailSection}>
      <h3 id={id} className={names.detailTitle}>
        {title} <span className={names.count}>{rows.length}</span>
      </h3>
      {note && <p className={names.muted}>{note}</p>}
      <ul className={names.entries} aria-labelledby={id}>
        {rows.map((row, i) => (
          <li key={row.contactItemId ?? `${row.kind}-${row.nameId}-${i}`} className={names.entry}>
            <p className={names.entryTitle}>
              <Link to="/names/$nameId" params={{ nameId: row.nameId }}>
                {personText(row)}
              </Link>
              <span className={names.muted}>No. {row.recordNumber}</span>
              {row.roleLabel && <span className={names.badge}>{row.roleLabel}</span>}
              <span className={names.badge}>{row.isCurrent ? 'Current' : 'Past'}</span>
            </p>
            <dl className={names.facts}>{render(row)}</dl>
            {actions?.(row)}
          </li>
        ))}
      </ul>
    </section>
  );
}

function ContactFacts({ row, recorded }: { row: OrganizationPerson; recorded: ReactNode }) {
  return (
    <>
      <Fact label="Held">{heldText(row.fromDate, row.toDate)}</Fact>
      <Fact label="After-hours phone">{row.phone || 'The contact’s own'}</Fact>
      <Fact label="Review">
        <ReviewState reviewedOn={row.reviewedOn} dueForReviewSince={row.dueForReviewSince} />
      </Fact>
      <Fact label="Recorded">{recorded}</Fact>
    </>
  );
}

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className={names.fact}>
      <dt>{label}</dt>
      <Dd>{children}</Dd>
    </div>
  );
}
