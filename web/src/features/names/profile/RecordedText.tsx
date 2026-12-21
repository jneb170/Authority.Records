// When and by whom a detail of a name was recorded, and the report it came from (classic retirement B8a), shared by the
// name index detail and an organization's people (roadmap 1.13 PR 5b).
import type { ReactNode } from 'react';
import { Link } from '@tanstack/react-router';
import type { AgencySettings } from '../../../api/agency';
import { formatInstant, utcInstant } from '../../../time/zonedTime';
import type { Provenance } from './profileApi';

/** A detail's provenance: an organization's contact row has no recorder for a reader of another agency (D15). */
export type AnyProvenance = Omit<Provenance, 'recordedByUserId'> & { recordedByUserId: string | null };

/**
 * When and by whom an entry was recorded, and the report it came from, as the Blazor panel says it. An organization's
 * contact row has no recorder for a reader of another agency (roadmap 1.13, D15).
 */
export function RecordedText({
  provenance: p,
  who,
  settings,
}: {
  provenance: AnyProvenance;
  who: string | undefined;
  settings: AgencySettings;
}) {
  const when = formatInstant(utcInstant(p.recordedAtUtc), settings.timeZoneId, settings.timeDisplayFormat);
  return (
    <>
      {when}
      {who && ` by ${who}`}
      {p.sourceOwnerType && (
        <>
          , from{' '}
          {p.sourceNumber && p.sourceRecordNumber ? (
            <SourceLink type={p.sourceOwnerType} recordNumber={p.sourceRecordNumber}>
              {`${p.sourceOwnerType.toLowerCase()} ${p.sourceNumber}`}
            </SourceLink>
          ) : (
            `a report (${p.sourceOwnerType.toLowerCase()}) you cannot open`
          )}
        </>
      )}
    </>
  );
}

export function SourceLink({
  type,
  recordNumber,
  children,
}: {
  type: string;
  recordNumber: number;
  children: ReactNode;
}) {
  const params = { recordNumber: String(recordNumber) };
  if (type === 'Incident')
    return (
      <Link to="/incidents/by-number/$recordNumber" params={params}>
        {children}
      </Link>
    );
  if (type === 'Arrest')
    return (
      <Link to="/arrests/by-number/$recordNumber" params={params}>
        {children}
      </Link>
    );
  if (type === 'Citation')
    return (
      <Link to="/citations/by-number/$recordNumber" params={params}>
        {children}
      </Link>
    );
  return <>{children}</>;
}
