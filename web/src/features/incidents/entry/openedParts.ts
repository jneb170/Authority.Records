// Which parts of a draft stand open while it is edited because of its type (roadmap 4.13, entry by type, E11): what the pattern
// asks, and the optional parts the agency chose for the type (E3). Apart from the screen, which reads no type (E5).
import { useQuery } from '@tanstack/react-query';
import type { Incident } from '../api';
import type { PartKey } from '../incidentParts';
import { entryChoicesQuery } from './api';
import { entryPattern } from './patterns';

/** Where each optional part of a type stands on the report; a name without a place opens nothing. */
const partOf: Partial<Record<string, PartKey>> = {
  VictimVehicle: 'vehicles',
  SuspectVehicle: 'vehicles',
  Witness: 'people',
  Files: 'attachments',
  Evidence: 'property',
  Arrest: 'arrests',
  Pseudonym: 'people',
};

const crimeOf = (pattern: string) => entryPattern(pattern)?.crime;

export const openedParts = (pattern: string, openParts: readonly string[]): PartKey[] => [
  ...new Set<PartKey>([
    'narratives',
    'people',
    // What was taken or damaged is asked of every crime but an assault, and what was found of found property.
    ...((crimeOf(pattern) && crimeOf(pattern) !== 'Assault') || entryPattern(pattern)?.noCrime === 'FoundProperty'
      ? (['property'] as const)
      : []),
    // A stolen vehicle is on the report as property, and one nobody took under Vehicles.
    ...(crimeOf(pattern) === 'StolenVehicle' ? (['vehicles'] as const) : []),
    ...openParts.map((part) => partOf[part]).filter((part) => part !== undefined),
  ]),
];

const none: readonly PartKey[] = [];

/** The parts of this draft's type, while it is edited; none on a report with no type or past Draft. */
export function useOpenedParts(incident: Incident, editing: boolean): readonly PartKey[] {
  const type = incident.entryType;
  const asks = editing && incident.status === 'Draft' && type != null;
  const types = useQuery({ ...entryChoicesQuery, enabled: asks });
  if (!asks) return none;
  // A type switched off since is on no list: its pattern is the report's, and says enough.
  return openedParts(type.pattern, types.data?.types.find((t) => t.id === type.id)?.openParts ?? []);
}
