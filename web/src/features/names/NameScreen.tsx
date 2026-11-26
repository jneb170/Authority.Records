// One name: everything the Blazor name page shows that /api/v1 returns, read-only (Documents/specs/web-names.md,
// PR 2). Editing under the lock comes next; until then Modify, the profile items, mugshots, merge history, links,
// relationships and print are in the classic view, linked from here. The SSN is shown exactly as the API returns it
// (masked); nothing here can show more.
import { useEffect, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ExternalLink, MapPin } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { LockBadge } from '../../components/LockBadge';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { locationQuery, nameQuery, NamePicklists, type Name } from './api';
import { ageOn, calendarDate, displayName, formatDate, formatHeight, todayIn } from './nameDisplay';
import { lastNameSearch } from './listSearch';
import { usePicklistLabels } from './picklists';
import styles from './names.module.css';

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function NameScreen({ id }: { id: string }) {
  const valid = uuid.test(id);
  const { data: name, error } = useQuery({ ...nameQuery(id), refetchOnWindowFocus: true, enabled: valid });
  // The agency's settings decide "today" (for ages) and the zone and clock of the record's times: never guessed.
  const { data: settings, error: settingsError } = useAgencySettings();
  if (!valid || isProblem(error, ProblemCodes.notFound)) return <NameNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the name" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (!name || !settings) return <p aria-busy="true">Loading the name…</p>;
  return <NameProfile name={name} settings={settings} />;
}

function NameNotFound() {
  const user = useCurrentUser();
  useEffect(() => {
    document.title = 'Name not found — Authority Records';
  }, []);
  return (
    <>
      <PageHeader
        eyebrow="Master name index"
        title="Name not found"
        meta="There is no name at this address that you can open. It may have been deleted."
      />
      <Link to="/names" search={lastNameSearch(user.userId)}>
        Search the names
      </Link>
    </>
  );
}

function NameProfile({ name, settings }: { name: Name; settings: AgencySettings }) {
  const user = useCurrentUser();
  const isPerson = name.nameType !== 'Business';
  const today = todayIn(settings.timeZoneId);
  const dob = calendarDate(name.dateOfBirth);
  const deceased = calendarDate(name.deceasedDate);
  // As the Blazor page: the age from the date of birth, and Deceased beside it.
  const age = ageOn(dob, today);
  const label = usePicklistLabels([
    { type: NamePicklists.suffix, id: name.suffixId },
    { type: NamePicklists.sex, id: name.sexId },
    { type: NamePicklists.race, id: name.raceId },
    { type: NamePicklists.ethnicity, id: name.ethnicityId },
    { type: NamePicklists.hairColor, id: name.hairColorId },
    { type: NamePicklists.eyeColor, id: name.eyeColorId },
    { type: NamePicklists.skinTone, id: name.skinToneId },
    { type: NamePicklists.state, id: name.driversLicenseStateId },
  ]);
  const suffix = label(NamePicklists.suffix, name.suffixId);
  const title = displayName(name, suffix && suffix !== '…' ? suffix : undefined);
  const classic = `/names/${name.recordNumber}`;
  const canMerge = hasPermission(user, Permissions.nameMerge);
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);

  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/names" search={lastNameSearch(user.userId)}>
              Names
            </Link>
          </li>
          <li aria-current="page">{title}</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow={`${isPerson ? 'Person' : 'Business'} · Name No. ${name.recordNumber}`}
        title={title}
        meta={
          <span className={styles.headerMeta}>
            <span className={styles.typeBadge}>{name.nameType}</span>
            {age !== undefined && <span>Age {age}</span>}
            {deceased && <span>Deceased {formatDate(deceased)}</span>}
            {name.isUnidentified && <span>Unidentified person</span>}
            {name.isLocked && <LockBadge isYou={name.lockedByUserId === user.userId} />}
          </span>
        }
        actions={
          <a className={styles.secondaryLink} href={classic}>
            <ExternalLink aria-hidden="true" />
            Open in the classic view
          </a>
        }
      />

      {name.mergedIntoNameId && (
        <StatusMessage kind="warning" title="This record was merged away">
          It was merged into{' '}
          <Link to="/names/$nameId" params={{ nameId: name.mergedIntoNameId }}>
            {name.mergedIntoRecordNumber ? `name No. ${name.mergedIntoRecordNumber}` : 'another name'}
          </Link>
          {name.mergedAtUtc && ` on ${when(name.mergedAtUtc)}`}. It is kept so old paperwork still finds it, and it
          cannot be changed.
        </StatusMessage>
      )}

      <div className={styles.layout}>
        <div className={styles.column}>
          <Card id="name-identity" title={isPerson ? 'Identity' : 'Business'}>
            <Facts>
              <Fact label={isPerson ? 'Last name' : 'Business name'}>{name.lastOrBusinessName}</Fact>
              {isPerson && (
                <>
                  <Fact label="First name">{name.firstName}</Fact>
                  <Fact label="Middle name">{name.middleName}</Fact>
                  <Fact label="Suffix">{suffix}</Fact>
                  <Fact label="Date of birth">{formatDate(dob)}</Fact>
                  <Fact label="Place of birth">{name.placeOfBirth}</Fact>
                  <Fact label="Deceased">{formatDate(deceased)}</Fact>
                  <Fact label="US citizen">{name.isCitizen ? 'Yes' : 'No'}</Fact>
                  <Fact label="Unidentified">{name.isUnidentified ? 'Yes (John or Jane Doe)' : 'No'}</Fact>
                </>
              )}
            </Facts>
          </Card>

          <Card id="name-phones" title="Phone numbers">
            <Facts>
              <Fact label="Primary">{phone(name.primaryPhone, name.primaryPhoneExtension)}</Fact>
              <Fact label={isPerson ? 'Work' : 'Secondary'}>{phone(name.workPhone, name.workPhoneExtension)}</Fact>
              <Fact label="Other">{phone(name.otherPhone, name.otherPhoneExtension)}</Fact>
            </Facts>
          </Card>

          {isPerson && (
            <>
              <Card id="name-description" title="Physical description">
                <Facts>
                  <Fact label="Sex">{label(NamePicklists.sex, name.sexId)}</Fact>
                  <Fact label="Race">{label(NamePicklists.race, name.raceId)}</Fact>
                  <Fact label="Ethnicity">{label(NamePicklists.ethnicity, name.ethnicityId)}</Fact>
                  <Fact label="Height">{formatHeight(name.heightInches)}</Fact>
                  <Fact label="Weight">{name.weightLbs ? `${name.weightLbs} lb` : undefined}</Fact>
                  <Fact label="Hair">{label(NamePicklists.hairColor, name.hairColorId)}</Fact>
                  <Fact label="Eyes">{label(NamePicklists.eyeColor, name.eyeColorId)}</Fact>
                  <Fact label="Skin tone">{label(NamePicklists.skinTone, name.skinToneId)}</Fact>
                </Facts>
              </Card>

              <Card id="name-identification" title="Identification">
                <Facts>
                  <Fact label="SSN" mono>
                    {name.socialSecurityNumber}
                  </Fact>
                  <Fact label="FBI number" mono>
                    {name.fbiNumber}
                  </Fact>
                  <Fact label="Local number" mono>
                    {name.localNumber}
                  </Fact>
                  <Fact label="Fingerprint class" mono>
                    {name.fingerprintClassification}
                  </Fact>
                  <Fact label="Driver’s license" mono>
                    {name.driversLicenseNumber}
                  </Fact>
                  <Fact label="License state">{label(NamePicklists.state, name.driversLicenseStateId)}</Fact>
                </Facts>
              </Card>

              <Card id="name-mo" title="Modus operandi">
                {name.modusOperandi ? (
                  <p className={styles.prewrap}>{name.modusOperandi}</p>
                ) : (
                  <p className={styles.empty}>None recorded.</p>
                )}
              </Card>
            </>
          )}

          <Card id="name-addresses" title="Addresses">
            <Facts>
              <Fact label="Primary address">{name.primaryLocationId && <Address id={name.primaryLocationId} />}</Fact>
              <Fact label="Secondary address">
                {name.secondaryLocationId && <Address id={name.secondaryLocationId} />}
              </Fact>
            </Facts>
          </Card>
        </div>

        <aside className={styles.side} aria-label="About this record">
          <section className={styles.card} aria-labelledby="name-record">
            <h2 id="name-record" className={styles.cardTitle}>
              Record
            </h2>
            {name.primaryMugshotUrl && (
              <img className={styles.photo} src={name.primaryMugshotUrl} alt={`Mugshot of ${title}`} />
            )}
            <dl className={styles.facts}>
              <Fact label="Record number" mono>
                {String(name.recordNumber)}
              </Fact>
              <Fact label="Created">{when(name.createdAtUtc)}</Fact>
              <Fact label="Updated">{when(name.updatedAtUtc)}</Fact>
            </dl>
          </section>

          <section className={styles.card} aria-labelledby="name-classic">
            <h2 id="name-classic" className={styles.cardTitle}>
              More in the classic view
            </h2>
            <p className={styles.muted}>
              Not in the new interface yet: changing the record, aliases, other dates of birth, identifiers, scars and
              tattoos, address history, emails, employers, description history, photos and proposed updates.
            </p>
            <ul className={styles.linkList}>
              <li>
                <a href={classic}>
                  <ExternalLink aria-hidden="true" />
                  The full record
                </a>
              </li>
              {/* The relationships query needs records.read (GetRecordRelationshipsQuery). */}
              {hasPermission(user, Permissions.recordsRead) && (
                <li>
                  <a href={`${classic}/relationships`}>
                    <ExternalLink aria-hidden="true" />
                    Relationships
                  </a>
                </li>
              )}
              <li>
                <a href={`${classic}/print`}>
                  <ExternalLink aria-hidden="true" />
                  Print
                </a>
              </li>
              {/* As the Blazor page: not while someone else holds the record's lock. */}
              {canMerge && !name.mergedIntoNameId && !(name.isLocked && name.lockedByUserId !== user.userId) && (
                <li>
                  <a href={`/names/merge?first=${name.recordNumber}`}>
                    <ExternalLink aria-hidden="true" />
                    Merge with another name
                  </a>
                </li>
              )}
            </ul>
          </section>
        </aside>
      </div>
    </>
  );
}

function Card({ id, title, children }: { id: string; title: string; children: ReactNode }) {
  return (
    <section className={styles.card} aria-labelledby={id}>
      <h2 id={id} className={styles.cardTitle}>
        {title}
      </h2>
      {children}
    </section>
  );
}

function Facts({ children }: { children: ReactNode }) {
  return <dl className={styles.facts}>{children}</dl>;
}

/** A labelled value; an empty one says "None" in muted text rather than leaving a gap. */
function Fact({ label, mono, children }: { label: string; mono?: boolean; children?: ReactNode }) {
  const empty = children === undefined || children === null || children === '';
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <dd className={empty ? styles.empty : mono ? styles.mono : undefined}>{empty ? 'None' : children}</dd>
    </div>
  );
}

function phone(number: string | null | undefined, extension: string | null | undefined) {
  if (!number) return undefined;
  return extension ? `${number} ext. ${extension}` : number;
}

/** One address line. A failure to read it (no location.read, or the location is gone) affects this field only. */
function Address({ id }: { id: string }) {
  const { data, error } = useQuery(locationQuery(id));
  if (error)
    return (
      <span className={styles.empty}>
        {isProblem(error, ProblemCodes.notFound) ? 'Address not found' : 'You cannot open this address'}
      </span>
    );
  if (!data) return <span aria-busy="true">Loading…</span>;
  return (
    <span className={styles.address}>
      <span>
        <MapPin aria-hidden="true" width="0.9em" height="0.9em" />{' '}
        {data.streetLine || data.streetAddress || data.address}
      </span>
      <span className={styles.muted}>{[data.city, data.zip].filter(Boolean).join(' ')}</span>
      <a href={`/locations/${data.recordNumber}`}>Open the location</a>
    </span>
  );
}
