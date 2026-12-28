// Which parts of the incident's form open by themselves, and what holds one open (roadmap 4.13, D6): pure functions over
// what the screen knows. components/useFormParts.ts keeps what is open.
import type { PartFacts } from '../../components/useFormParts';
import type { Incident, IncidentReadiness } from './api';
import { choiceFields, timeFields, type IncidentFormValues } from './incidentForm';

export type IncidentFormPart = 'numbers' | 'when' | 'officers' | 'offenses' | 'description';

type Field = keyof IncidentFormValues;
/** The fields each part shows. The officers and the offenses are staged beside the form (`staged`). */
export const partFields: Record<IncidentFormPart, readonly Field[]> = {
  numbers: ['incidentNum', 'cfsNum', 'localNum'],
  when: [...timeFields, ...timeFields.map((field) => choiceFields[field]), 'locationId'],
  officers: [],
  offenses: [],
  description: ['description'],
};

export interface FormPartRules {
  /** The fields that differ from the record, and those with an error (React Hook Form's `formState`). */
  dirty: Partial<Record<Field, unknown>>;
  errors: Partial<Record<Field, unknown>>;
  /** Whether officers or charges are staged, or typed and not staged yet. */
  staged: { officers: boolean; offenses: boolean };
  /** Whether the search for a place, or for a charge, holds text of which nothing is chosen: closing would drop it. */
  searching: { when: boolean; offenses: boolean };
  /** What the agency requires and the report lacks; undefined until the server has said, or when it could not. */
  readiness: Pick<IncidentReadiness, 'missing'> | undefined;
}

export function incidentFormParts(
  incident: Pick<Incident, 'status' | 'occurredOn' | 'locationId' | 'details'>,
  { dirty, errors, staged, searching, readiness }: FormPartRules,
): Record<IncidentFormPart, PartFacts> {
  const missing = (...requirements: string[]) => requirements.some((r) => readiness?.missing.includes(r) === true);
  const isDraft = incident.status === 'Draft';
  const facts = (part: IncidentFormPart, asks: boolean, stagedBeside = false): PartFacts => ({
    unsaved: stagedBeside || partFields[part].some((field) => Boolean(dirty[field])),
    hasError: partFields[part].some((field) => Boolean(errors[field])),
    asks,
  });
  return {
    numbers: facts('numbers', isDraft && !incident.details.cfsNum && !incident.details.localNum),
    when: facts(
      'when',
      missing('OccurredOn', 'Location') || (isDraft && (!incident.occurredOn || !incident.locationId)),
      searching.when,
    ),
    officers: facts('officers', false, staged.officers),
    offenses: facts('offenses', missing('Charge'), staged.offenses || searching.offenses),
    description: facts('description', missing('Description')),
  };
}
