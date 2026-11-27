// What the agency requires before the report is opened or closed (the IncidentRequiredFields setting, read by
// GET /readiness), and what is missing, each item a link that moves the focus to the field that supplies it: no
// disabled button with a hint, no dead end (Documents/specs/web-incidents.md, "Lifecycle").
import { forwardRef } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { CheckCircle2, ListTodo } from 'lucide-react';
import { unlessDeleted } from '../../api/deletedRecords';
import { incidentKeys, incidentReadinessQuery } from './api';
import styles from './incidents.module.css';

/** Where each requirement (IncidentReportRequirements) is supplied: element ids, the first that exists wins. */
export interface ReadinessTargets {
  OccurredOn: string[];
  Location: string[];
  Description: string[];
  Narrative: string[];
  Charge: string[];
}

const labels: Record<string, string> = {
  OccurredOn: 'the occurred date and time',
  Location: 'a location',
  Description: 'a description',
  Narrative: 'a narrative',
  Charge: 'an offense',
};

export const ReadinessPanel = forwardRef<
  HTMLDivElement,
  { incidentId: string; next: string; targets: ReadinessTargets }
>(function ReadinessPanel({ incidentId, next, targets }, ref) {
  // A deleted report has no readiness (404): never asked for, not even in the moment before this panel unmounts.
  const queryClient = useQueryClient();
  const { data, error } = useQuery({
    ...incidentReadinessQuery(incidentId),
    enabled: unlessDeleted(queryClient, incidentKeys.detail(incidentId)),
    retry: false,
  });
  if (error || !data) return null;
  if (data.isComplete)
    return (
      <div ref={ref} tabIndex={-1} className={styles.readiness} role="status">
        <CheckCircle2 aria-hidden="true" />
        <p>Ready to {next}: everything your agency requires is on the report.</p>
      </div>
    );
  return (
    <div ref={ref} tabIndex={-1} className={styles.readiness} role="region" aria-labelledby="readiness-title">
      <ListTodo aria-hidden="true" />
      <div>
        <h2 id="readiness-title" className={styles.readinessTitle}>
          Before you {next}, add:
        </h2>
        <ul>
          {data.missing.map((code) => (
            <li key={code}>
              <a
                href={`#${firstExisting(targets[code as keyof ReadinessTargets] ?? [])}`}
                onClick={focusTarget(targets, code)}
              >
                {labels[code] ?? code}
              </a>
            </li>
          ))}
        </ul>
      </div>
    </div>
  );
});

function firstExisting(ids: string[]): string {
  return ids.find((id) => typeof document !== 'undefined' && document.getElementById(id)) ?? ids[0] ?? '';
}

const focusTarget = (targets: ReadinessTargets, code: string) => (event: React.MouseEvent<HTMLAnchorElement>) => {
  const id = firstExisting(targets[code as keyof ReadinessTargets] ?? []);
  const target = document.getElementById(id);
  if (!target) return;
  event.preventDefault();
  target.focus();
  target.scrollIntoView?.({ block: 'center' });
};
