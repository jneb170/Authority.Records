import { incidentFormParts, partFields, type FormPartRules, type IncidentFormPart } from './incidentFormParts';
import { incidentFormSchema } from './incidentForm';

const report = (over: Record<string, unknown> = {}, details: Record<string, unknown> = {}) =>
  ({
    status: 'Open',
    occurredOn: '2026-12-01T08:30:00Z',
    locationId: 'loc-1',
    details: { incidentNum: '26-004101', cfsNum: '', localNum: '', description: '', ...details },
    ...over,
  }) as never;
const rules = (over: Partial<FormPartRules> = {}): FormPartRules => ({
  dirty: {},
  errors: {},
  staged: { officers: false, offenses: false },
  searching: { when: false, offenses: false },
  readiness: { missing: [] },
  ...over,
});
const asking = (...args: Parameters<typeof incidentFormParts>) =>
  Object.entries(incidentFormParts(...args)).flatMap(([part, facts]) => (facts.asks ? [part] : []));

it('shows every field of the form in one part, once', () => {
  const { shape } = incidentFormSchema('America/Chicago', {} as Parameters<typeof incidentFormSchema>[1]);
  expect(Object.values(partFields).flat().sort()).toEqual(Object.keys(shape).sort());
});

it.each(
  (Object.keys(partFields) as IncidentFormPart[]).flatMap((part) => partFields[part].map((field) => [field, part])),
)('holds the part of %s open while it is not saved or has an error: %s', (field, part) => {
  const of = (over: Partial<FormPartRules>) => incidentFormParts(report(), rules(over));
  const unsaved = of({ dirty: { [field as string]: true } });
  const refused = of({ errors: { [field as string]: { message: 'No' } } });
  for (const [key, facts] of Object.entries(unsaved)) expect(facts.unsaved).toBe(key === part);
  for (const [key, facts] of Object.entries(refused)) expect(facts.hasError).toBe(key === part);
});

it('holds the officers and the offenses open while something is staged in them', () => {
  const facts = incidentFormParts(report(), rules({ staged: { officers: true, offenses: true } }));
  expect(facts.officers.unsaved).toBe(true);
  expect(facts.offenses.unsaved).toBe(true);
  expect(facts.numbers.unsaved).toBe(false);
});

it('holds the place and the offenses open while their search box holds text nobody chose from', () => {
  const facts = incidentFormParts(report(), rules({ searching: { when: true, offenses: true } }));
  expect(Object.entries(facts).flatMap(([part, { unsaved }]) => (unsaved ? [part] : []))).toEqual(['when', 'offenses']);
});

it('opens on a draft what it still lacks, and nothing on an open report that lacks the same', () => {
  const bare = { occurredOn: null, locationId: null };
  expect(asking(report({ status: 'Draft', ...bare }), rules())).toEqual(['numbers', 'when']);
  expect(asking(report({ status: 'Draft', locationId: null }, { cfsNum: 'CFS-1' }), rules())).toEqual(['when']);
  expect(asking(report({ status: 'Draft' }, { localNum: 'L-1' }), rules())).toEqual([]);
  expect(asking(report(bare), rules())).toEqual([]);
});

it.each([
  ['OccurredOn', ['when']],
  ['Location', ['when']],
  ['Charge', ['offenses']],
  ['Description', ['description']],
  ['Narrative', []],
])('opens the part that supplies a missing %s', (requirement, parts) => {
  expect(asking(report(), rules({ readiness: { missing: [requirement] } }))).toEqual(parts);
  // Not said yet, or it could not be: nothing opens for it.
  expect(asking(report(), rules({ readiness: undefined }))).toEqual([]);
});
