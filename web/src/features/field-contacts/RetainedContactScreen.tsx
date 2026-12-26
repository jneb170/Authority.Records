// A contact opened from the retention queue (roadmap 1.17 PRs 6a and 8b): past its period, or on hold, and deleted ones among
// them, which its own page may no longer open. The same contact, to read before deciding on it, with its holds first and none of
// its other steps: what it says cannot be changed from here.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useAgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { arrivalKey, fieldContactOptionsQuery, retainedContactQuery, type Arrival } from './api';
import { ContactLinks } from './ContactActions';
import { ContactPages } from './ContactPages';
import { ContactRetention } from './ContactRetention';
import {
  ContactActionsTaken,
  ContactFacts,
  ContactPeople,
  ContactRecord,
  ContactVehicles,
  StopDataCard,
} from './contactSections';
import { contactSummary } from './contactSummary';
import { standing } from './labels';
import styles from './field-contacts.module.css';

export function RetainedContactScreen({ id }: { id: string }) {
  const user = useCurrentUser();
  const { data: contact, error, dataUpdatedAt } = useQuery(retainedContactQuery(id));
  const { data: settings, error: settingsError } = useAgencySettings();
  const { data: options, error: optionsError } = useQuery(fieldContactOptionsQuery());
  // What its own page left to say when the release of its last hold sent the user here, once.
  const queryClient = useQueryClient();
  const [arrival, setArrival] = useState(() => queryClient.getQueryData<Arrival>(arrivalKey(id)));
  useEffect(() => {
    queryClient.removeQueries({ queryKey: arrivalKey(id), exact: true });
  }, [queryClient, id]);
  // Its last hold was released from here and something else keeps it: the queue has it no more, which is no failure.
  // Once it was read again the release explains no later failure.
  const [releasedAt, setReleasedAt] = useState<number>();
  const released = releasedAt !== undefined && dataUpdatedAt <= releasedAt;
  useEffect(() => {
    document.title = `${contact ? `Field contact #${contact.recordNumber}` : 'Field contact'}, retention — Authority Records`;
  }, [contact]);

  if (error instanceof ApiProblem && error.code === ProblemCodes.notFound)
    return (
      <>
        <PageHeader
          eyebrow="Field contacts"
          title="Not on the retention queue"
          meta={
            released
              ? contact?.isDeleted
                ? 'The contact is still kept, and still deleted.'
                : 'The contact is still kept, so it is back among the others.'
              : 'Something keeps this field contact now, it was disposed of, or it is restricted from you.'
          }
        />
        <ContactPages />
        {released && <StatusMessage kind="success">The hold is released.</StatusMessage>}
        <p>
          <Link className="standaloneLink" to="/field-contacts/$contactId" params={{ contactId: id }}>
            Try its own page
          </Link>
        </p>
      </>
    );
  // A failed read again keeps the contact on screen, with a hold being typed; a refusal does not (as its own page).
  const refused = error instanceof ApiProblem && (error.status === 401 || error.status === 403);
  if (error && (!contact || refused)) return <ProblemMessage error={error} action="Could not load the field contact" />;
  if (settingsError && !settings)
    return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (optionsError && !options)
    return <ProblemMessage error={optionsError} action="Could not load the field contact's lists" />;
  if (!contact || !settings || !options) return <p aria-busy="true">Loading the field contact…</p>;

  const clock = { timeZoneId: settings.timeZoneId, timeDisplayFormat: settings.timeDisplayFormat };
  const stopData = options.stopData ?? null;
  return (
    <>
      <PageHeader
        eyebrow="Field contact, from the retention queue"
        title={`#${contact.recordNumber}`}
        summary={contactSummary(contact, options, settings.timeDisplayFormat)}
        meta={<StatusBadge status={standing(contact)} />}
        notices={
          <>
            {error && (
              <StatusMessage kind="warning">
                Could not read the field contact again, so this is what was read last: it may be out of date.
              </StatusMessage>
            )}
            {arrival && (
              <StatusMessage kind="success" dismissible onDismiss={() => setArrival(undefined)}>
                {arrival.message}
              </StatusMessage>
            )}
          </>
        }
      />
      <ContactPages />
      <div className={styles.stack}>
        {contact.retention && (
          <ContactRetention
            contactId={contact.id}
            retention={contact.retention}
            clock={clock}
            onReleased={() => setReleasedAt(Date.now())}
          />
        )}
        <ContactFacts contact={contact} options={options} clock={clock} />
        <StopDataCard contact={contact} options={stopData} />
        <ContactPeople contact={contact} options={options} mayOpen={hasPermission(user, Permissions.nameRead)} />
        <ContactVehicles contact={contact} mayOpen={hasPermission(user, Permissions.vehicleRead)} />
        <ContactActionsTaken contact={contact} />
        <ContactLinks contact={contact} stopData={stopData} />
        <ContactRecord contact={contact} clock={clock} />
      </div>
    </>
  );
}
