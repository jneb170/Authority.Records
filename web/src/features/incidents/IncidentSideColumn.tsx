// The incident screen's side column, "Record": what is about the report and not about what happened.
import { Link } from '@tanstack/react-router';
import { Network } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Dd } from '../../components/Value';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { DispatchCard } from '../calls/DispatchCard';
import { IncidentCaseCard } from '../cases/IncidentCaseCard';
import type { Incident } from './api';
import styles from './incidents.module.css';

export interface IncidentSideColumnProps {
  incident: Incident;
  settings: AgencySettings;
  user: CurrentUser;
  zone: string;
  clock: string;
}

export function IncidentSideColumn({ incident, settings, user, zone, clock }: IncidentSideColumnProps) {
  return (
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
  );
}
