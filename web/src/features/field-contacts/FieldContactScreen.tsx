// One field contact (Documents/specs/1.17-field-interviews.md, "PR 8a: the stop screens"): where it stands and what is
// still missing first, then what it says, the reports it is tied to and what its reader may do with it. The server says
// all of it: what is missing, which steps are open, and what is withheld from this reader.
import { useEffect, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { RestrictionsPanel } from '../../components/RestrictionsPanel';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { OtherAgencyHint } from '../../layout/NotFoundScreen';
import {
  arrivalKey,
  fieldContactByNumberQuery,
  fieldContactKeys,
  fieldContactOptionsQuery,
  fieldContactQuery,
  type Arrival,
  type FieldContact,
} from './api';
import { ContactActions, ContactLinks } from './ContactActions';
import {
  ContactActionsTaken,
  ContactFacts,
  ContactPeople,
  ContactRecord,
  ContactVehicles,
  StopDataCard,
} from './contactSections';
import { ContactRetention } from './ContactRetention';
import { contactSummary } from './contactSummary';
import { FieldContactEditor } from './FieldContactEditor';
import { standing } from './labels';
import { useIsHere } from './useIsHere';
import styles from './field-contacts.module.css';

export function FieldContactScreen({ id }: { id: string }) {
  const user = useCurrentUser();
  const here = useIsHere();
  const navigate = useNavigate();
  const { data: contact, error } = useQuery(fieldContactQuery(id));
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: options, error: optionsError } = useQuery(fieldContactOptionsQuery());

  // What the screen that recorded it left to say, once: a later visit does not say it again.
  const queryClient = useQueryClient();
  const [arrival, setArrival] = useState(() => queryClient.getQueryData<Arrival>(arrivalKey(id)));
  useEffect(() => {
    queryClient.removeQueries({ queryKey: arrivalKey(id), exact: true });
  }, [queryClient, id]);

  useEffect(() => {
    document.title = contact
      ? `Field contact #${contact.recordNumber} — Authority Records`
      : 'Field contact — Authority Records';
  }, [contact]);

  if (error instanceof ApiProblem && error.code === ProblemCodes.notFound) return <ContactNotFound />;
  // A failed read again keeps the contact on screen, with any unsaved change; a refusal does not (as the warrant page).
  const refused = error instanceof ApiProblem && (error.status === 401 || error.status === 403);
  if (error && (!contact || refused)) return <ProblemMessage error={error} action="Could not load the field contact" />;
  if (settingsError && !settings)
    return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (optionsError && !options)
    return <ProblemMessage error={optionsError} action="Could not load the field contact's lists" />;
  if (!contact || !settings || !options) return <p aria-busy="true">Loading the field contact…</p>;

  const clock = { timeZoneId: settings.timeZoneId, timeDisplayFormat: settings.timeDisplayFormat };
  const stopData = options.stopData ?? null;
  const facts = (
    <div className={styles.stack}>
      <ContactActions contact={contact} />
      <ContactFacts contact={contact} options={options} clock={clock} />
      <StopDataCard contact={contact} options={stopData} />
      <ContactPeople contact={contact} options={options} mayOpen={hasPermission(user, Permissions.nameRead)} />
      <ContactVehicles contact={contact} mayOpen={hasPermission(user, Permissions.vehicleRead)} />
      <ContactActionsTaken contact={contact} />
      <ContactLinks contact={contact} stopData={stopData} />
      {contact.retention && (
        <ContactRetention
          contactId={contact.id}
          retention={contact.retention}
          clock={clock}
          onExpired={() => {
            if (!here()) return Promise.resolve();
            // From here on only the retention queue opens it.
            queryClient.setQueryData<Arrival>(arrivalKey(contact.id), {
              message: 'The hold is released, and nothing keeps this contact now: only the retention queue shows it.',
            });
            return navigate({ to: '/field-contacts/retention/$contactId', params: { contactId: contact.id } });
          }}
        />
      )}
      <ContactRecord contact={contact} clock={clock} />
    </div>
  );

  // Returned by its reviewer: read before what the contact says. Otherwise, waiting for review included, where it stands is
  // under the header, which has it in a word: this box holds no step, and the steps are right below it.
  const isReturned = Boolean(contact.returnReason) && contact.status === 'Draft';
  const status = <Standing contact={contact} />;
  const header = (notices: ReactNode) => (
    <PageHeader
      eyebrow="Field contact"
      title={`#${contact.recordNumber}`}
      summary={contactSummary(contact, options, settings.timeDisplayFormat)}
      meta={
        <>
          <StatusBadge status={standing(contact)} />
          {/* A deleted contact has no restrictions to read (the route answers 404 for it). */}
          {!contact.isDeleted && (
            <RestrictionsPanel
              type="field-contacts"
              id={contact.id}
              noun="field contact"
              recordKey={fieldContactKeys.detail(contact.id)}
            />
          )}
        </>
      }
      notices={
        <>
          {error ? (
            <StatusMessage kind="warning">
              Could not read the field contact again, so this is what was read last: it may be out of date.
            </StatusMessage>
          ) : null}
          {arrival && (
            <StatusMessage
              kind={arrival.refused === undefined ? 'success' : 'warning'}
              dismissible
              onDismiss={() => setArrival(undefined)}
            >
              {arrival.message}
            </StatusMessage>
          )}
          {arrival?.refused !== undefined && !isIncomplete(arrival.refused) && (
            <ProblemMessage error={arrival.refused} action="Could not submit the field contact" />
          )}
          {isReturned && <div className={styles.returned}>{status}</div>}
          {notices}
        </>
      }
    />
  );
  return (
    <FieldContactEditor
      contact={contact}
      settings={settings}
      options={options}
      header={header}
      lead={!isReturned && status}
      view={facts}
    />
  );
}

/** Refused as incomplete: the page's own list says what is missing. */
const isIncomplete = (e: unknown) => e instanceof ApiProblem && e.code === 'field-contact.incomplete';

/** Where it stands, what the reviewer asked for and what is missing. */
export function Standing({ contact }: { contact: FieldContact }) {
  const status = standing(contact);
  return (
    <section className={styles.card} aria-labelledby="contact-standing">
      <h2 id="contact-standing" className={styles.cardTitle}>
        Status
      </h2>
      <p>
        <StatusBadge status={status} />
      </p>
      {contact.returnReason && contact.status === 'Draft' && (
        <StatusMessage kind="warning" title="Returned by the reviewer">
          {contact.returnReason}
        </StatusMessage>
      )}
      {contact.missing.length > 0 && !contact.isDeleted && (
        <>
          <h3 className={styles.subTitle}>
            {contact.status === 'Draft' ? 'Needed before it is submitted' : 'Still missing'}
          </h3>
          <ul className={styles.bullets}>
            {contact.missing.map((m) => (
              <li key={m}>{m}</li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

/** A contact by its record number (the audit log, a name's links and the command palette link this way): opens it by id. */
export function FieldContactByNumberScreen({ recordNumber }: { recordNumber: string }) {
  const n = /^\d{1,15}$/.test(recordNumber) ? Number(recordNumber) : NaN;
  const { data, error } = useQuery({ ...fieldContactByNumberQuery(n), enabled: Number.isSafeInteger(n) });
  const navigate = useNavigate();
  useEffect(() => {
    if (data) void navigate({ to: '/field-contacts/$contactId', params: { contactId: data.id }, replace: true });
  }, [data, navigate]);
  if (!Number.isSafeInteger(n) || (error instanceof ApiProblem && error.code === ProblemCodes.notFound))
    return <ContactNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the field contact" />;
  return <p aria-busy="true">Loading the field contact…</p>;
}

/** Another agency's contact, one past its period, one closed or deleted that the reader may not see, or none: the API tells them apart for nobody. */
function ContactNotFound() {
  const user = useCurrentUser();
  useEffect(() => {
    document.title = 'Field contact not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Field contacts"
        title="Field contact not found"
        meta="There is no field contact at this address that you can see."
      />
      {/* One past its period that nothing keeps answers as if it were not there (PR 6a), also to whoever keeps the queue. */}
      {hasPermission(user, Permissions.fieldContactManage) && (
        <p>
          One past its retention period is only in <Link to="/field-contacts/retention">the retention queue</Link>.
        </p>
      )}
      <OtherAgencyHint />
    </>
  );
}
