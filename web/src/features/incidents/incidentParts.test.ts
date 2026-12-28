// Which parts fold (roadmap 4.13, D3): only one that was read and is empty, and never one that is required, held open or
// typed in.
import type { Source } from '../../components/sourceState';
import {
  foldingParts,
  incidentPartStates,
  placeOf,
  type PartKey,
  type PartSources,
  type PlaceRules,
} from './incidentParts';

const none = <T>(data: unknown): Source<T> => ({ status: 'read', data: data as T });
const blank = { details: { description: ' ' }, descriptionWithheld: false, descriptionWithPseudonym: null } as never;
const emptySources = (): PartSources => ({
  narratives: none([]),
  attachments: none({ items: [] }),
  property: none([]),
  digitalEvidence: none([]),
  vehicles: none({ vehicles: [], propertyVehicles: [] }),
  people: none({ people: [], arrestees: [] }),
  arrests: none([]),
  citations: none([]),
});
const filled: PartSources = {
  narratives: none([{}]),
  attachments: none({ items: [{}] }),
  property: none([{}]),
  digitalEvidence: none([{}]),
  vehicles: none({ vehicles: [], propertyVehicles: [{}] }),
  people: none({ people: [], arrestees: [{}] }),
  arrests: none([{}]),
  citations: none([{}]),
};
const rules = (over: Partial<PlaceRules> = {}): PlaceRules => ({
  editing: false,
  isDeleted: false,
  readiness: { missing: [] },
  kept: new Set(),
  drafts: new Set(),
  ...over,
});
const keys = foldingParts.map((p) => p.key);
const lists = keys.filter((k): k is Exclude<PartKey, 'description'> => k !== 'description');

it.each(lists)('%s is empty only after an answer that holds nothing', (key) => {
  expect(incidentPartStates(blank, emptySources())[key]).toBe('empty');
  expect(incidentPartStates(blank, filled)[key]).toBe('filled');
  for (const status of ['notAllowed', 'notRead', 'loading', 'failed'] as const) {
    const state = incidentPartStates(blank, { ...emptySources(), [key]: { status } })[key];
    expect(state).toBe(status);
    expect(placeOf(key, state, rules())).toBe('open');
  }
});

it('takes a description with nothing but spaces for empty, and a withheld one for filled', () => {
  expect(incidentPartStates(blank, emptySources()).description).toBe('empty');
  const withheld = { details: { description: '' }, descriptionWithheld: true, descriptionWithPseudonym: null } as never;
  expect(incidentPartStates(withheld, emptySources()).description).toBe('filled');
});

it('does not take vehicles for empty when the stolen ones are withheld', () => {
  const vehicles: PartSources['vehicles'] = none({ vehicles: [], propertyVehicles: null });
  const { vehicles: state } = incidentPartStates(blank, { ...emptySources(), vehicles });
  expect(placeOf('vehicles', state, rules())).toBe('open');
});

it.each(keys)('%s folds when empty, unless kept, typed in, or on a deleted report', (key) => {
  expect(placeOf(key, 'empty', rules())).toBe('folded');
  expect(placeOf(key, 'empty', rules({ kept: new Set([key]) }))).toBe('open');
  expect(placeOf(key, 'empty', rules({ drafts: new Set([key]) }))).toBe('open');
  expect(placeOf(key, 'empty', rules({ isDeleted: true }))).toBe('open');
});

it.each([
  ['description', 'Description'],
  ['narratives', 'Narrative'],
] as const)('keeps %s in its place while the agency requires it, and until that is known', (key, code) => {
  const missing = { readiness: { missing: [code] } };
  expect(placeOf(key, 'empty', rules(missing))).toBe('missing');
  expect(placeOf(key, 'empty', rules({ ...missing, editing: true }))).toBe('open');
  expect(placeOf(key, 'empty', rules({ readiness: undefined }))).toBe('open');
});

it('folds the empty description while the report is edited, as it folds the empty lists', () => {
  expect(placeOf('description', 'empty', rules({ editing: true }))).toBe('folded');
  expect(placeOf('narratives', 'empty', rules({ editing: true }))).toBe('folded');
});
