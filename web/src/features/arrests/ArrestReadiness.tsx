// What the arrest still lacks that the rules in force require (roadmap 2.6, GET /arrests/{id}/readiness): the linked
// name, an arrest time not in the future, an arrest type where the agency requires one, and finality where the
// jurisdiction requires it to close. The server decides; this says where each is supplied. Where the agency reviews
// arrest reports, the review panel below says whether approval is needed: it is not an item of the record.
import { forwardRef } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ReadinessChecklist, type ReadinessItem } from '../../components/ReadinessChecklist';
import { arrestReadinessQuery, unlessDeleted } from './api';

/** Where each item (ArrestReadinessItems) is supplied: element ids, the first that exists wins. */
export interface ArrestReadinessTargets {
  Arrestee: string[];
  ArrestDate: string[];
  ArrestType: string[];
  Finalized: string[];
}

const labels: Record<string, string> = {
  Arrestee: 'a linked name',
  ArrestDate: 'an arrest time that is not in the future',
  ArrestType: 'an arrest type',
  Finalized: 'to mark the arrest final',
};

export const ArrestReadiness = forwardRef<HTMLDivElement, { arrestId: string; targets: ArrestReadinessTargets }>(
  function ArrestReadiness({ arrestId, targets }, ref) {
    // A deleted arrest has no readiness (404): never asked for, not even in the moment before this panel unmounts.
    const queryClient = useQueryClient();
    const { data, error } = useQuery({
      ...arrestReadinessQuery(arrestId),
      enabled: unlessDeleted(queryClient, arrestId),
    });
    if (error || !data) return null;
    const items: ReadinessItem[] = data.missing.map((code) => ({
      code,
      label: labels[code] ?? code,
      targets: targets[code as keyof ArrestReadinessTargets] ?? [],
    }));
    return (
      <ReadinessChecklist
        ref={ref}
        id="arrest-readiness"
        heading="Before this arrest is complete, add:"
        ready="Nothing is missing from the record. Approval, where your agency reviews arrest reports, is shown in the review panel."
        items={items}
      />
    );
  },
);
