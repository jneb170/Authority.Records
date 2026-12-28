// Which optional parts of the incident report stand on the page and which fold into "Not on this report" (roadmap 4.13,
// D3). A part folds only when its own list was read and is empty; anything else, a read that failed or was never asked
// included, leaves it as it is. Pure functions: IncidentScreen.tsx gives them the parts' own reads.
import type { Source } from '../../components/sourceState';
import type { ReportProperty } from '../property/api';
import type { ReportVehicles } from '../vehicles/api';
import type { Incident, IncidentReadiness } from './api';
import type { ReportPersons } from './people';

/** The parts that can fold, in the page's order. */
export const foldingParts = [
  { key: 'description', headingId: 'sec-desc', label: 'Description', requirement: 'Description' },
  { key: 'narratives', headingId: 'sec-narratives', label: 'Narratives', requirement: 'Narrative' },
  { key: 'attachments', headingId: 'sec-attachments', label: 'Attachments' },
  { key: 'property', headingId: 'sec-property', label: 'Property' },
  { key: 'digitalEvidence', headingId: 'sec-digital-evidence', label: 'Digital evidence' },
  { key: 'vehicles', headingId: 'sec-vehicles', label: 'Vehicles' },
  { key: 'people', headingId: 'sec-people', label: 'People' },
  { key: 'arrests', headingId: 'sec-arrests', label: 'Arrests' },
  { key: 'citations', headingId: 'sec-citations', label: 'Citations' },
] as const satisfies readonly { key: string; headingId: string; label: string; requirement?: string }[];

export type PartKey = (typeof foldingParts)[number]['key'];

/** The parts by the state of their own reads; `empty` only after an answer that holds nothing. */
export type PartState = 'notAllowed' | 'notRead' | 'loading' | 'failed' | 'empty' | 'filled';

export interface PartSources {
  narratives: Source<readonly unknown[]>;
  attachments: Source<{ items: readonly unknown[] }>;
  property: Source<ReportProperty[]>;
  digitalEvidence: Source<readonly unknown[]>;
  vehicles: Source<ReportVehicles>;
  people: Source<ReportPersons>;
  arrests: Source<readonly unknown[]>;
  citations: Source<readonly unknown[]>;
}

function stateOf<T>(source: Source<T>, isEmpty: (data: T) => boolean): PartState {
  return source.status === 'read' ? (isEmpty(source.data) ? 'empty' : 'filled') : source.status;
}
const none = (list: readonly unknown[]) => list.length === 0;

export function incidentPartStates(
  incident: Pick<Incident, 'details' | 'descriptionWithheld' | 'descriptionWithPseudonym'>,
  sources: PartSources,
): Record<PartKey, PartState> {
  const described =
    Boolean(incident.details.description?.trim()) ||
    incident.descriptionWithheld ||
    incident.descriptionWithPseudonym != null;
  return {
    description: described ? 'filled' : 'empty',
    narratives: stateOf(sources.narratives, none),
    attachments: stateOf(sources.attachments, (list) => none(list.items)),
    property: stateOf(sources.property, none),
    digitalEvidence: stateOf(sources.digitalEvidence, none),
    // Null, without property.read: the part then says that stolen and recovered vehicles are withheld, so it is not empty.
    vehicles: stateOf(
      sources.vehicles,
      (v) => none(v.vehicles) && v.propertyVehicles != null && none(v.propertyVehicles),
    ),
    people: stateOf(sources.people, (p) => none(p.people) && none(p.arrestees)),
    arrests: stateOf(sources.arrests, none),
    citations: stateOf(sources.citations, none),
  };
}

/** `open`: as it is drawn when it holds something. `missing`: one line in its place. `folded`: on the card. */
export type PartPlace = 'open' | 'missing' | 'folded';

export interface PlaceRules {
  /** The report is being edited (its lock held). */
  editing: boolean;
  isDeleted: boolean;
  /** What the agency requires and the report lacks; undefined until the server has said, or when it could not. */
  readiness: Pick<IncidentReadiness, 'missing'> | undefined;
  /** Parts that stay for the visit: opened from the card, once seen with something in them, or worked in. */
  kept: ReadonlySet<PartKey>;
  /** Parts holding something typed and not saved, whatever their list says. */
  drafts: ReadonlySet<PartKey>;
}

export function placeOf(key: PartKey, state: PartState, rules: PlaceRules): PartPlace {
  if (state !== 'empty' || rules.isDeleted || rules.kept.has(key) || rules.drafts.has(key)) return 'open';
  // A field of the form being edited, not a list with an Add of its own: it is there to type in.
  if (key === 'description' && rules.editing) return 'open';
  const part = foldingParts.find((p) => p.key === key);
  if (part && 'requirement' in part) {
    if (!rules.readiness) return 'open';
    if (rules.readiness.missing.includes(part.requirement)) return rules.editing ? 'open' : 'missing';
  }
  return 'folded';
}
