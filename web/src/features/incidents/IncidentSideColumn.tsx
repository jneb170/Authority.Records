// The incident screen's side column: what is about the report and not about what happened. While the report is read
// (roadmap 4.13, D4) it also holds what the form's first cards hold while it is edited: the times with their zone and the
// place, the report's numbers and its officers, each under the heading id the form's card has, so that a link to one
// finds it in both layouts. The evidence holds stand here in both, at the same place among the column's children: a
// reason half typed in one of their forms is kept when Modify changes the layout.
import type { ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { MapPin, Network } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { locationQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { locationLine, locationSub } from '../../components/LocationPicker';
import { Dd, StandIn } from '../../components/Value';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { DispatchCard } from '../calls/DispatchCard';
import { IncidentCaseCard } from '../cases/IncidentCaseCard';
import type { Incident } from './api';
import { timeFields } from './incidentForm';
import { OfficersSection } from './OfficersSection';
import { fromRecord } from './officers';
import { timeLabels } from './WhenFields';
import styles from './incidents.module.css';

export interface IncidentSideColumnProps {
  incident: Incident;
  settings: AgencySettings;
  user: CurrentUser;
  zone: string;
  clock: string;
  /**
   * The report is read, not edited: the column also says the times, the place, the numbers and the officers, which are the
   * form's first cards otherwise.
   */
  reading: boolean;
  /** The form's names for the three numbers. */
  numberLabels: { incidentNum: string; cfsNum: string; localNum: string };
  /** Opens the dialog that corrects the incident number; undefined where this user may not, or not now. */
  onCorrectNumber: (() => void) | undefined;
  /** The evidence holds' card: the last of the column in both layouts. */
  holds: ReactNode;
}

const noChange = () => {};

export function IncidentSideColumn({
  incident,
  settings,
  user,
  zone,
  clock,
  reading,
  numberLabels,
  onCorrectNumber,
  holds,
}: IncidentSideColumnProps) {
  const numbers = [
    [numberLabels.incidentNum, incident.details.incidentNum],
    [numberLabels.cfsNum, incident.details.cfsNum],
    [numberLabels.localNum, incident.details.localNum],
  ] as const;
  return (
    <div className={styles.side}>
      {/* What the header's When and Where do not say: each time with its zone, and the place's second line. */}
      {reading && (
        <section className={styles.card} aria-labelledby="sec-when">
          <h2 id="sec-when" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
            When and where
          </h2>
          <dl className={styles.sideFacts}>
            {timeFields.map((field) => {
              const stored = incident[field];
              // The time it happened is always said, also when it is not known yet; the other two only when recorded.
              if (!stored && field !== 'occurredOn') return null;
              return (
                <div key={field}>
                  <dt>{timeLabels[field]}</dt>
                  <Dd>{stored ? formatInstant(utcInstant(stored), zone, clock) : 'Not recorded'}</Dd>
                </div>
              );
            })}
            <LocationText id={incident.locationId} asFact />
          </dl>
        </section>
      )}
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
        {reading && (
          <section className={styles.sidePart} aria-labelledby="sec-numbers">
            <h3 id="sec-numbers" tabIndex={-1} className={`${styles.sideTitle} ${styles.anchorTarget}`}>
              Report numbers
            </h3>
            <dl className={styles.facts}>
              {numbers.map(
                ([label, value], index) =>
                  // The incident number is always said; a number that was never given takes no line.
                  (index === 0 || value) && (
                    <div key={label} className={styles.factPair}>
                      <dt>{label}</dt>
                      <Dd className={styles.sideNumber}>{value || 'Not recorded'}</Dd>
                    </div>
                  ),
              )}
            </dl>
            <NumberCorrection incident={incident} zone={zone} clock={clock} onCorrect={onCorrectNumber} />
          </section>
        )}
        {reading && (
          <OfficersSection
            compact
            officers={fromRecord(incident.officers)}
            editing={false}
            me={{ userId: user.userId ?? '', name: user.displayName ?? 'You' }}
            onChange={noChange}
          />
        )}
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
}: {
  id: string | null | undefined;
  /** A term and its value in a fact list (the side column while the report is read), not the form's read-only box. */
  asFact?: boolean;
}) {
  const user = useCurrentUser();
  const canRead = hasPermission(user, Permissions.locationRead);
  const { data } = useQuery({ ...locationQuery(id ?? ''), enabled: Boolean(id) && canRead });
  if (asFact)
    return (
      <div>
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
