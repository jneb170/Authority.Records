// The field contacts a person, a vehicle or a place is on, on that record's own page (roadmap 1.17 PR 8b, D9 and D22): newest
// first, one line each, a few at a time, so they take little of the page. A line names the one person it is about: on a person's page
// that person's part in it and nobody else's, since a list of who was with whom is what D9 refuses. Nothing is shown, and
// nothing asked, to whoever may not read both contacts and that kind of record.
import { useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ChevronLeft, ChevronRight } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { contactsOnIndexQuery, fieldContactOptionsQuery, type IndexRecordType } from './api';
import { RowPerson } from './contactColumns';
import { kindLabel, roleLabel, standing } from './labels';
import styles from './field-contacts.module.css';

/** So few that the section stays short; the rest are a press away. */
export const contactsShown = 5;

const reads: Record<IndexRecordType, string> = {
  Name: Permissions.nameRead,
  Vehicle: Permissions.vehicleRead,
  Location: Permissions.locationRead,
};

/** Said on a person's page in the words its links use (GetNameLinksHandler.WithheldLink): that there is something, and nothing of it. */
export const contactWithheld = 'Withheld: a field contact you may not see this person on.';

/** A name merged away has none of its own: they went with the person to the name that was kept. */
export function FieldContactsOnName({ nameId, merged = false }: { nameId: string; merged?: boolean }) {
  return merged ? null : <ContactsOnIndex key={nameId} type="Name" id={nameId} />;
}

export const FieldContactsOnVehicle = ({ vehicleId }: { vehicleId: string }) => (
  <ContactsOnIndex key={vehicleId} type="Vehicle" id={vehicleId} />
);

export const FieldContactsOnLocation = ({ locationId }: { locationId: string }) => (
  <ContactsOnIndex key={locationId} type="Location" id={locationId} />
);

function ContactsOnIndex({ type, id }: { type: IndexRecordType; id: string }) {
  const user = useCurrentUser();
  const canSee = hasPermission(user, Permissions.fieldContactRead) && hasPermission(user, reads[type]);
  const [page, setPage] = useState(1);
  const { data, error } = useQuery({ ...contactsOnIndexQuery(type, id, page, contactsShown), enabled: canSee });
  const { data: options } = useQuery({ ...fieldContactOptionsQuery(), enabled: canSee });
  const { data: settings } = useAgencySettings();
  const heading = useRef<HTMLHeadingElement>(null);
  const turn = (to: number) => {
    setPage(to);
    // On the first and the last page the button pressed is switched off, and would drop the focus to the page.
    if (to <= 1 || to * contactsShown >= (data?.contacts.totalCount ?? 0)) heading.current?.focus();
  };
  if (!canSee) return null;

  const contacts = data?.contacts;
  const total = contacts?.totalCount ?? 0;
  const when = (at: string) =>
    settings ? formatInstant(utcInstant(at), settings.timeZoneId, settings.timeDisplayFormat) : '…';
  return (
    <section className={styles.onIndex} aria-labelledby="index-field-contacts">
      <h2 ref={heading} id="index-field-contacts" tabIndex={-1} className={styles.onIndexTitle}>
        Field contacts{total > 0 && ` (${total.toLocaleString()})`}
      </h2>
      {error ? (
        <ProblemMessage error={error} action="Could not load the field contacts" />
      ) : !data || !contacts ? (
        <p aria-busy="true" className={styles.muted}>
          Loading the field contacts…
        </p>
      ) : (
        <>
          {total === 0 && !data.withheld && <p className={styles.muted}>None that you can open.</p>}
          {contacts.items.length > 0 && (
            <ul className={styles.lines}>
              {contacts.items.map((c) => (
                <li key={c.id}>
                  <Link
                    className="standaloneLink"
                    to="/field-contacts/$contactId"
                    params={{ contactId: c.id }}
                    aria-label={`Field contact ${c.recordNumber}, ${when(c.contactedAt)}`}
                  >
                    <span className={styles.mono}>#{c.recordNumber}</span>
                  </Link>
                  <span>{when(c.contactedAt)}</span>
                  <span className={styles.lineMain}>
                    {kindLabel(c.kind)}
                    {c.reason && `: ${c.reason}`}
                  </span>
                  {type === 'Name' ? (
                    c.person && <span>{roleLabel(options, c.person.role)}</span>
                  ) : (
                    <span>
                      <RowPerson person={c.person} options={options} />
                    </span>
                  )}
                  {type !== 'Location' && c.place && <span>{c.place}</span>}
                  <StatusBadge status={standing(c)} />
                </li>
              ))}
            </ul>
          )}
          {data.withheld && <p className={styles.muted}>{contactWithheld}</p>}
          {total > contactsShown && (
            <nav aria-label="Pages of field contacts" className={styles.onIndexPages}>
              <span aria-live="polite" className={styles.muted}>
                {contacts.firstItemNumber}–{contacts.lastItemNumber} of {total.toLocaleString()}
              </span>
              <Button
                aria-label="Newer field contacts"
                isDisabled={contacts.pageNumber <= 1}
                onPress={() => turn(contacts.pageNumber - 1)}
              >
                <ChevronLeft aria-hidden="true" />
              </Button>
              <Button
                aria-label="Older field contacts"
                isDisabled={contacts.pageNumber * contacts.pageSize >= total}
                onPress={() => turn(contacts.pageNumber + 1)}
              >
                <ChevronRight aria-hidden="true" />
              </Button>
            </nav>
          )}
        </>
      )}
    </section>
  );
}
