// What the agency requires before the report is opened or closed (the IncidentRequiredFields setting, read by
// GET /readiness), and what is missing, each item a link that moves the focus to the field that supplies it: no
// disabled button with a hint, no dead end (Documents/specs/web-incidents.md, "Lifecycle").
import { forwardRef } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ReadinessChecklist, type ReadinessItem } from '../../components/ReadinessChecklist';
import { unlessDeleted } from '../../api/deletedRecords';
import { incidentKeys, incidentReadinessQuery } from './api';

/** Where each requirement (IncidentReportRequirements) is supplied: element ids, the first that exists wins. */
export interface ReadinessTargets {
  OccurredOn: string[];
  Location: string[];
  Description: string[];
  Narrative: string[];
  Charge: string[];
  FamilyViolence: string[];
}

/** What each requirement code (IncidentReportRequirements) is called, as a phrase after "add". */
export const readinessLabels: Record<string, string> = {
  OccurredOn: 'the occurred date and time',
  Location: 'a location',
  Description: 'a description',
  Narrative: 'a narrative',
  Charge: 'an offense',
  FamilyViolence: 'the family violence section',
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
  const items: ReadinessItem[] = data.isComplete
    ? []
    : data.missing.map((code) => ({
        code,
        label: readinessLabels[code] ?? code,
        targets: targets[code as keyof ReadinessTargets] ?? [],
      }));
  return (
    <ReadinessChecklist
      ref={ref}
      id="readiness"
      heading={`Before you ${next}, add:`}
      ready={`Ready to ${next}: everything your agency requires is on the report.`}
      items={items}
    />
  );
});
