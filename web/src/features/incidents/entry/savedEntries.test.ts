import type { Location } from '../../../api/lookups';
import type { ReportProperty } from '../../property/api';
import type { ReportPerson } from '../people';
import { savedPerson, savedSentences, type SavedDraft } from './savedEntries';

const person = (roleValue: string, over: Partial<ReportPerson> = {}, first: string | null = 'Ana', last = 'Rivera') =>
  ({
    roleValue,
    nameId: 'n1',
    nameRecordNumber: 7,
    snapshot: { displayName: `${last}, ${first}`, firstName: first, middleName: null, lastOrBusinessName: last },
    ...over,
  }) as unknown as ReportPerson;
const item = (over: Partial<ReportProperty> = {}) =>
  ({
    roleValue: '7',
    propertyDescriptionCode: '07',
    propertyDescriptionLabel: 'Computer Hardware/Software',
    make: 'Dell',
    model: 'Latitude',
    color: 'black',
    value: 900,
    isValueUnknown: false,
    serialNumberAsMarked: 'SN-1234567',
    ...over,
  }) as unknown as ReportProperty;
const theft = (propertyLoss: string | null = null) => ({ offenseCode: '23F', propertyLoss });

const draft = (over: object = {}) =>
  ({
    incident: { occurredOn: '2026-12-24T02:00:00Z', occurredTo: '2026-12-24T13:30:00Z' },
    persons: [person('ReportingParty')],
    property: [item()],
    nibrs: { offenses: [theft()], offenders: [{ isUnknown: true }] },
    place: { kind: 'Address', streetLine: '100 Main St', streets: '100 Main St' } as Location,
    ...over,
  }) as unknown as SavedDraft;
const sentences = (over: object = {}) => savedSentences('VehicleBurglary', draft(over), 'America/Chicago', '24h');

describe('the sentences of a saved draft', () => {
  it('are those the entry page made, by the agency’s clock, with no serial number', () => {
    expect(sentences()).toBe(
      'Ana Rivera reported that a black Dell Latitude (computer hardware/software) was taken from a vehicle parked at 100 Main St between 12/23/2026 at 20:00 and 12/24/2026 at 07:30. No suspect was seen.',
    );
  });

  it('say that nothing was taken only where every theft on the report says None', () => {
    expect(sentences({ property: [], nibrs: { offenses: [theft('1')], offenders: [] } })).toContain(
      'reported that nothing was found taken',
    );
    expect(sentences({ property: [], nibrs: { offenses: [theft()], offenders: [] } })).toBe('');
  });

  it('of an assault name the victim by the pseudonym on file, and nothing of what was done', () => {
    const persons = [
      person('ReportingParty', {}, 'Sam', 'Roe'),
      person('Victim', { pseudonym: 'Jane Doe 7' }),
      person('Suspect', {}, 'Lee', 'Fox'),
    ];
    const nibrs = { offenses: [{ offenseCode: '13A', propertyLoss: null }], offenders: [{ isUnknown: false }] };
    const incident = { occurredOn: '2026-12-24T02:00:00Z', occurredTo: null };
    const said = savedSentences('Assault', draft({ persons, nibrs, incident }), 'America/Chicago', '24h');
    expect(said).toBe(
      'Sam Roe reported an assault at 100 Main St on 12/23/2026 at 20:00. Jane Doe 7 was named as the victim and Lee Fox as the suspect.',
    );
    const hidden = [person('Victim', { nameWithheld: true }), person('Suspect', {}, 'Lee', 'Fox')];
    const theirs = savedSentences('Assault', draft({ persons: hidden, nibrs }), 'America/Chicago', '24h');
    expect(theirs).toContain('A victim was named, and Lee Fox was named as the suspect.');
    expect(theirs).not.toContain('Rivera');
  });

  it('leave out what was found and a stolen vehicle', () => {
    const property = [item({ roleValue: '5' }), item({ propertyDescriptionCode: '03' })];
    expect(sentences({ property })).toBe('No suspect was seen.');
  });

  it('say nothing of a suspect where the report says two things', () => {
    expect(sentences({ persons: [person('ReportingParty'), person('Suspect')] })).not.toMatch(/suspect/i);
  });

  it('name a suspect, and somebody seen and not identified as that', () => {
    const nibrs = { offenses: [theft()], offenders: [] };
    const seen = person('Suspect', { snapshot: { isUnidentified: true } as ReportPerson['snapshot'] });
    expect(sentences({ nibrs, persons: [person('Suspect', {}, 'Lee', 'Moss')] })).toContain('Lee Moss was named as');
    expect(sentences({ nibrs, persons: [seen] })).toContain('A person who was not identified was seen.');
  });

  it('name nobody whose name is withheld, and use a pseudonym in place of the name', () => {
    expect(sentences({ persons: [person('ReportingParty', { nameWithheld: true })] })).toMatch(
      /^The reporting person /,
    );
    expect(savedPerson(person('ReportingParty', { pseudonym: 'Jane Roe' }))).toEqual({ label: 'Jane Roe' });
  });

  it('name nobody the report holds no copy of, and never by a record number', () => {
    const uncopied = (role: string) => person(role, { snapshot: null });
    expect(sentences({ persons: [uncopied('ReportingParty')] })).toMatch(/^The reporting person /);
    const nibrs = { offenses: [theft()], offenders: [] };
    const text = sentences({ nibrs, persons: [uncopied('ReportingParty'), uncopied('Suspect')] });
    expect(text).toMatch(/ A suspect was named\.$/);
    expect(text).not.toMatch(/Name No|Rivera| 7\b/);
  });

  it('write a named place by its street, since a place’s name can be a person’s', () => {
    const place = {
      kind: 'NamedPlace',
      streetLine: 'Rosa Diaz residence, 4512 Harborview Ln',
      streets: '4512 Harborview Ln',
    };
    expect(sentences({ place })).toContain('parked at 4512 Harborview Ln between');
    expect(sentences({ place })).not.toContain('Diaz');
  });

  it('write an item withheld from the user by its kind alone', () => {
    const text = sentences({ property: [item({ itemWithheld: true })] });
    expect(text).toContain('computer hardware/software was taken');
    expect(text).not.toContain('Dell');
  });
});
