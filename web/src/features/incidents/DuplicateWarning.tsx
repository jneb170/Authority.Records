// Other reports that may be of the same call (IncidentDuplicateWarning on the classic pages, over
// POST /incidents/possible-duplicates): the same CFS number, or the same location at about the same time. A warning
// only; the server decides nothing here. Runs once the inputs settle, and not at all without a CFS number unless both
// the location and the time are known, as the classic page does.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { ExternalLink } from 'lucide-react';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { possibleDuplicatesQuery, type PossibleDuplicate, type PossibleDuplicatesRequest } from './api';
import { useDebounced } from '../../components/useDebounced';
import styles from './incidents.module.css';

export interface DuplicateWarningProps {
  request: PossibleDuplicatesRequest;
  zone: string;
  clock: string;
  /** The matches as they change, for a create that asks once before going ahead. */
  onMatches?: (matches: PossibleDuplicate[]) => void;
}

export const checksForDuplicates = (r: PossibleDuplicatesRequest) =>
  Boolean(r.cfsNumber?.trim()) || (Boolean(r.locationId) && Boolean(r.occurredOn));

export function DuplicateWarning({ request, zone, clock, onMatches }: DuplicateWarningProps) {
  // Debounced by value: the caller builds a new request object on every render.
  const settled = JSON.parse(useDebounced(JSON.stringify(request), 500)) as PossibleDuplicatesRequest;
  const body = { ...settled, cfsNumber: settled.cfsNumber?.trim() || null };
  const { data } = useQuery({ ...possibleDuplicatesQuery(body), enabled: checksForDuplicates(body) });
  const matches = checksForDuplicates(body) ? (data ?? []) : [];

  const key = matches.map((m) => m.incidentId).join(',');
  useEffect(() => {
    onMatches?.(matches);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the ids say whether the matches changed
  }, [key]);

  if (matches.length === 0) return null;
  return (
    <StatusMessage kind="warning" title="This may be another report of the same call">
      <ul className={styles.matchList}>
        {matches.map((m) => (
          <li key={m.incidentId}>
            <span>
              <a href={`/app/incidents/${m.incidentId}`} target="_blank" rel="noopener noreferrer">
                Incident {m.incidentNum || m.recordNumber}
                <ExternalLink aria-hidden="true" className={styles.inlineIcon} />
                <span className="sr-only"> (opens in a new tab)</span>
              </a>{' '}
              <StatusBadge status={m.status} />
            </span>
            <span className={styles.muted}>{reasons(m, zone, clock)}</span>
          </li>
        ))}
      </ul>
    </StatusMessage>
  );
}

function reasons(m: PossibleDuplicate, zone: string, clock: string) {
  const parts: string[] = [];
  if (m.sameCfsNumber) parts.push(`same CFS number (${m.cfsNumber})`);
  if (m.sameLocationNearTime)
    parts.push(m.minutesApart ? `same location, ${m.minutesApart} min apart` : 'same location and time');
  if (m.occurredOnUtc) parts.push(`occurred ${formatInstant(utcInstant(m.occurredOnUtc), zone, clock)}`);
  if (m.location) parts.push(m.location);
  return parts.join(' · ');
}
