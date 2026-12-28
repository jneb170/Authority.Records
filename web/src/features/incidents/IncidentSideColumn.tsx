// The incident screen's side column: what is about the report and not about what happened (roadmap 4.13, D4): when and
// where, the record, its numbers and its officers, the case, the call and the evidence holds. The times and the place, the
// numbers and the officers are parts of the report's form, changed here where they are read (D6); IncidentScreen.tsx gives
// them, and what each says as text is below.
import type { ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { MapPin, Network } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { locationQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { fieldId } from '../../components/form';
import { locationLine, locationSub } from '../../components/LocationPicker';
import { Dd, StandIn } from '../../components/Value';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { DispatchCard } from '../calls/DispatchCard';
import { IncidentCaseCard } from '../cases/IncidentCaseCard';
import type { RecentRecord } from '../recent/api';
import { recentLabel } from '../recent/recentList';
import { useRecordField } from '../recent/recordFields';
import type { Incident } from './api';
import { timeFields } from './incidentForm';
import { timeLabels } from './WhenFields';
import styles from './incidents.module.css';

export interface IncidentSideColumnProps {
  incident: Incident;
  settings: AgencySettings;
  user: CurrentUser;
  zone: string;
  clock: string;
  /** The parts of the report's form that stand here, each read and changed in its place (IncidentScreen.tsx). */
  when: ReactNode;
  numbers: ReactNode;
  officers: ReactNode;
  /** The evidence holds' card: the last of the column. */
  holds: ReactNode;
}

export function IncidentSideColumn({
  incident,
  settings,
  user,
  zone,
  clock,
  when,
  numbers,
  officers,
  holds,
}: IncidentSideColumnProps) {
  return (
    <div className={styles.side}>
      {when}
      <aside className={styles.card} aria-labelledby="facts-title">
        <h2 id="facts-title" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
          Record
        </h2>
        <dl className={styles.facts}>
          <dt>Status</dt>
          <Dd>{incident.status}</Dd>
          {/* A count of a record type the user cannot read is withheld, never shown as zero (rule of 2026-11-26). */}
          {hasPermission(user, Permissions.arrestRead) && incident.arrestCount != null && (
            <>
              <dt>Arrests</dt>
              <Dd>{incident.arrestCount}</Dd>
            </>
          )}
          {hasPermission(user, Permissions.citationRead) && incident.citationCount != null && (
            <>
              <dt>Citations</dt>
              <Dd>{incident.citationCount}</Dd>
            </>
          )}
          <dt>Updated</dt>
          <Dd>{formatInstant(utcInstant(incident.updatedAtUtc), zone, clock)}</Dd>
        </dl>
        {numbers}
        {officers}
        <IncidentCaseCard incident={incident} />
        <DispatchCard incidentId={incident.id} settings={settings} />
        {/* The related records (classic retirement B3); GetRecordRelationshipsQuery needs records.read, which a customised
            role may leave out. */}
        {hasPermission(user, Permissions.recordsRead) && (
          <Link
            className={styles.secondaryLink}
            to="/incidents/by-number/$recordNumber/relationships"
            params={{ recordNumber: String(incident.recordNumber) }}
          >
            <Network aria-hidden="true" />
            Related records
          </Link>
        )}
      </aside>
      {holds}
    </div>
  );
}

/** Each time with its zone, and the place's second line: what the header's When and Where do not say. */
export function WhenText({
  incident,
  zone,
  clock,
  formId,
  takePlace,
}: {
  incident: Incident;
  /** The form whose fields a click on a value here goes to (roadmap 4.13). */
  formId: string;
  zone: string;
  clock: string;
  /** While the report is edited: a place from the Recent panel goes here too, and opens the part (roadmap 5.1). */
  takePlace?: ((record: RecentRecord) => void) | undefined;
}) {
  const recent = useRecordField({
    kind: 'place',
    label: 'Location',
    hint: 'Drop here to make this the location.',
    enabled: takePlace !== undefined,
    value: incident.locationId,
    passesOn: true,
    take: (record) => {
      if (record.recordId === incident.locationId) return { text: `Location is already ${recentLabel(record)}.` };
      takePlace?.(record);
      return undefined;
    },
  });
  const facts = (
    <dl className={styles.sideFacts}>
      {timeFields.map((field) => {
        const stored = incident[field];
        // The time it happened is always said, also when it is not known yet; the other two only when recorded.
        if (!stored && field !== 'occurredOn') return null;
        return (
          // Its time where one is recorded, its date where none is.
          <div key={field} data-edit={`${fieldId(formId, field)}${stored ? '-time' : ''}`}>
            <dt>{timeLabels[field]}</dt>
            <Dd>{stored ? formatInstant(utcInstant(stored), zone, clock) : 'Not recorded'}</Dd>
          </div>
        );
      })}
      <LocationText id={incident.locationId} asFact editId={fieldId(formId, 'locationId')} />
    </dl>
  );
  return (
    <div {...recent.fieldProps}>
      {facts}
      {recent.note}
    </div>
  );
}

export function NumbersText({
  incident,
  labels,
  formId,
}: {
  incident: Incident;
  formId: string;
  /** The form's names for the three numbers. */
  labels: { incidentNum: string; cfsNum: string; localNum: string };
}) {
  const numbers = [
    [labels.incidentNum, incident.details.incidentNum, 'incidentNum'],
    [labels.cfsNum, incident.details.cfsNum, 'cfsNum'],
    [labels.localNum, incident.details.localNum, 'localNum'],
  ] as const;
  return (
    <dl className={styles.facts}>
      {numbers.map(
        ([label, value, field], index) =>
          // The incident number is always said; a number that was never given takes no line.
          (index === 0 || value) && (
            <div key={label} className={styles.factPair} data-edit={fieldId(formId, field)}>
              <dt>{label}</dt>
              <Dd className={styles.sideNumber}>{value || 'Not recorded'}</Dd>
            </div>
          ),
      )}
    </dl>
  );
}

/** That the incident number was corrected, from what and why, and the button that corrects it (owner, 14 Dec 2026). */
export function NumberCorrection({
  incident,
  zone,
  clock,
  onCorrect,
}: {
  incident: Incident;
  zone: string;
  clock: string;
  onCorrect: (() => void) | undefined;
}) {
  if (!onCorrect && !incident.previousIncidentNum) return null;
  return (
    <div className={styles.numberCorrection}>
      {incident.previousIncidentNum && (
        <p className={styles.muted}>
          Number corrected from <span className={styles.mono}>{incident.previousIncidentNum}</span>
          {incident.numberCorrectedAtUtc
            ? ` on ${formatInstant(utcInstant(incident.numberCorrectedAtUtc), zone, clock)}`
            : ''}
          .{incident.numberCorrectionReason ? ` Reason: ${incident.numberCorrectionReason}` : ''}
        </p>
      )}
      {onCorrect && (
        <Button variant="secondary" onPress={onCorrect}>
          Correct incident number
        </Button>
      )}
    </div>
  );
}

/** The report's place as text: its line and what the location record adds, in the words of the location picker. */
export function LocationText({
  id,
  asFact = false,
  editId,
}: {
  editId?: string;
  id: string | null | undefined;
  /** A term and its value in a fact list (the side column while the report is read), not the form's read-only box. */
  asFact?: boolean;
}) {
  const user = useCurrentUser();
  const canRead = hasPermission(user, Permissions.locationRead);
  const { data } = useQuery({ ...locationQuery(id ?? ''), enabled: Boolean(id) && canRead });
  if (asFact)
    return (
      <div data-edit={editId}>
        <dt>Location</dt>
        <Dd id="incident-location" tabIndex={-1} className={styles.anchorTarget} standIn={!(id && canRead && data)}>
          {!id
            ? 'No location yet.'
            : !canRead
              ? 'A location is recorded; your role cannot read locations.'
              : !data
                ? 'Loading…'
                : locationLine(data)}
          {id && canRead && data && locationSub(data) && (
            <span className={styles.locationSub}>
              <br />
              {locationSub(data)}
            </span>
          )}
        </Dd>
      </div>
    );
  return (
    <div>
      <p className={styles.fakeLabel}>Location</p>
      <div id="incident-location" tabIndex={-1} className={`${styles.locationValue} ${styles.anchorTarget}`}>
        <MapPin aria-hidden="true" />
        <div>
          {id ? (
            <>
              <p className={styles.locationLine}>
                {canRead && data ? (
                  locationLine(data)
                ) : (
                  <StandIn>{canRead ? 'Loading…' : 'A location is recorded; your role cannot read locations.'}</StandIn>
                )}
              </p>
              {data && <p className={styles.locationSub}>{locationSub(data)}</p>}
            </>
          ) : (
            <p className={styles.locationSub}>No location yet.</p>
          )}
        </div>
      </div>
    </div>
  );
}
