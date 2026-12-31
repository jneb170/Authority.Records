import type { Location } from '../../../api/lookups';
import type { ReportProperty } from '../../property/api';
import type { ReportPerson } from '../people';
import { savedNoCrimeSentences, savedPerson, savedSentences, type SavedDraft } from './savedEntries';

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
  it('of drugs or a weapon say the seized drugs, the equipment and the weapons of 520, and nothing found otherwise', () => {
    const drug = (roleValue: string, quantity: number | null, measurementCode: string) =>
      item({
        roleValue,
        propertyDescriptionCode: '10',
        drugLines: [{ drugTypeCode: 'E', quantity, measurementCode }],
      } as unknown as Partial<ReportProperty>);
    const over = {
      persons: [person('Suspect', {}, 'Lee', 'Fox')],
      property: [
        drug('6', 2.5, 'GM'),
        drug('5', 9, 'GM'),
        item({ roleValue: '6', propertyDescriptionCode: '11' }),
        item({ roleValue: 'EVIDENCE', propertyDescriptionCode: '13' }),
      ],
      nibrs: {
        offenses: [
          { offenseCode: '35A', propertyLoss: null, details: {} },
          { offenseCode: '520', propertyLoss: null, details: { weapons: [{ code: '12', automatic: false }] } },
        ],
        offenders: [{ isUnknown: false }],
      },
    };
    const said = savedSentences('DrugsOrWeapon', draft(over), 'America/Chicago', '24h');
    expect(said).toContain('2.5 grams of marijuana and drug equipment were found with Lee Fox at 100 Main St');
    expect(said).toContain('A handgun was found with Lee Fox.');
    expect(said).not.toContain('9 grams');

    // Two firearms in evidence are two of the one kind the state's answer names; with two kinds nobody says how many of each.
    const guns = [1, 2, 3].map(() => item({ roleValue: 'EVIDENCE', propertyDescriptionCode: '13' }));
    const of = (...codes: string[]) =>
      savedSentences(
        'DrugsOrWeapon',
        draft({
          ...over,
          property: guns,
          nibrs: {
            offenses: [{ offenseCode: '520', details: { weapons: codes.map((code) => ({ code, automatic: false })) } }],
            offenders: [{ isUnknown: false }],
          },
        }),
        'America/Chicago',
        '24h',
      );
    expect(of('12')).toContain('3 handguns were found with Lee Fox');
    expect(of('12', '13')).toContain('A handgun and a rifle were found with Lee Fox');
    expect(of('20')).toContain('A knife or other blade was found with Lee Fox');
  });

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

  it('of a burglary say how they got in and what was taken, a vehicle among it', () => {
    const burglary = (details: object, propertyLoss: string | null = null) => ({
      offenses: [{ offenseCode: '220', propertyLoss, details }],
      offenders: [],
    });
    const said = (over: object) => savedSentences('Burglary', draft(over), 'America/Chicago', '24h');
    const property = [item({ propertyDescriptionCode: '37', make: 'Ford', model: '', color: '' })];
    expect(said({ property, nibrs: burglary({ attemptedCompleted: 'C', methodOfEntry: 'F' }) })).toBe(
      'Ana Rivera reported that 100 Main St was entered between 12/23/2026 at 20:00 and 12/24/2026 at 07:30. Entry was forced. A Ford (truck) was reported taken.',
    );
    expect(said({ property: [], nibrs: burglary({ attemptedCompleted: 'A', methodOfEntry: 'F' }, '1') })).toBe(
      'Ana Rivera reported that someone tried to enter 100 Main St between 12/23/2026 at 20:00 and 12/24/2026 at 07:30.',
    );
  });

  it('of vandalism say what was damaged, and nothing of what was taken', () => {
    const property = [
      item(),
      item({ roleValue: '4', propertyDescriptionCode: '29', make: '', model: '', color: '', value: 300 }),
    ];
    const nibrs = { offenses: [{ offenseCode: '290', propertyLoss: null, details: {} }], offenders: [] };
    expect(savedSentences('Vandalism', draft({ property, nibrs }), 'America/Chicago', '24h')).toBe(
      'Ana Rivera reported that a home at 100 Main St was damaged between 12/23/2026 at 20:00 and 12/24/2026 at 07:30. The cost was estimated at $300.',
    );
  });

  it.each<[string, Partial<ReportProperty>, string]>([
    [
      'known codes are said in words',
      { make: 'TOYT', color: 'BLU', vehicleWords: { make: 'TOYOTA', color: 'BLUE' } },
      'a blue TOYOTA Camry (automobile)',
    ],
    [
      'a code nothing names is left out',
      { make: 'ZZZZ', color: 'BLU', vehicleWords: { make: null, color: 'Blue' } },
      'a blue Camry (automobile)',
    ],
    [
      'a missing make and model leave the color with the kind',
      { make: null, model: null, color: 'BLU', vehicleWords: { make: null, color: 'Blue' } },
      'a blue automobile',
    ],
    ['nothing known is the kind alone', { make: null, model: null, color: null, vehicleWords: null }, 'an automobile'],
  ])('of an item that is a vehicle on file: %s', (_, over, words) => {
    const car = item({
      propertyDescriptionCode: '03',
      propertyDescriptionLabel: 'Automobiles',
      model: 'Camry',
      ...over,
    });
    // A burglary's: a theft's sentences list no motor vehicle.
    const nibrs = {
      offenses: [{ offenseCode: '220', propertyLoss: null, details: { attemptedCompleted: 'C' } }],
      offenders: [],
    };
    const said = savedSentences('Burglary', draft({ property: [car], nibrs }), 'America/Chicago', '24h');
    expect(said).toContain(`${words.charAt(0).toUpperCase()}${words.slice(1)} was reported taken.`);
    expect(said).not.toMatch(/TOYT\b|BLU\b|ZZZZ/);
  });

  it('of a stolen vehicle say its kind, and the day it was found, and nothing of an attempt', () => {
    const nibrs = { offenses: [{ offenseCode: '240', propertyLoss: null, details: {} }], offenders: [] };
    const said = (property: ReportProperty[]) =>
      savedSentences('StolenVehicle', draft({ property, nibrs }), 'America/Chicago', '24h');
    const car = {
      propertyItemId: 'p1',
      propertyDescriptionCode: '03',
      propertyDescriptionLabel: 'Automobiles',
      make: null,
      model: null,
      color: null,
    } as unknown as Partial<ReportProperty>;
    // What was listed beside it is not the vehicle, nor is another item that was recovered.
    const other = item({ propertyItemId: 'p2', roleValue: '5', involvedOn: '2026-12-26' } as Partial<ReportProperty>);
    expect(said([item({ propertyItemId: 'p2' } as Partial<ReportProperty>), item(car), other])).toMatch(
      /^Ana Rivera reported that an automobile was taken from 100 Main St between .* at 07:30\.$/,
    );
    // The report's copy of the item holds the vehicle record's codes, which are no words of a sentence.
    const coded = item({ ...car, make: 'TOYT', model: 'Camry', color: 'BLU' } as Partial<ReportProperty>);
    expect(said([coded])).toMatch(/^Ana Rivera reported that an automobile was taken from /);
    // With the server's words for them it is said as the entry page says it.
    const worded = item({
      ...car,
      make: 'TOYT',
      model: 'Camry',
      color: 'BLU',
      vehicleWords: { make: 'Toyota', color: 'Blue' },
    } as Partial<ReportProperty>);
    expect(said([worded])).toMatch(/^Ana Rivera reported that a blue Toyota Camry was taken from /);
    // Of a kind that is no motor vehicle, the item is one of its own, with the words typed for it.
    const trailer = item({
      ...car,
      propertyDescriptionCode: '78',
      propertyDescriptionLabel: 'Trailers',
      color: 'Black',
    } as Partial<ReportProperty>);
    expect(said([trailer])).toMatch(/^Ana Rivera reported that a black trailer was taken from /);
    const back = item({ ...car, roleValue: '5', involvedOn: '2026-12-28' } as Partial<ReportProperty>);
    expect(said([item(car), back])).toContain('It was found on 12/28/2026.');
    expect(said([])).toBe('');
  });

  it('of a fraud say how it was done and what was lost', () => {
    const property = [
      item({
        propertyDescriptionCode: '20',
        propertyDescriptionLabel: 'Money',
        make: '',
        model: '',
        color: '',
        value: 300,
      }),
    ];
    const nibrs = { offenses: [{ offenseCode: '26A', propertyLoss: null, details: {} }], offenders: [] };
    expect(savedSentences('Fraud', draft({ property, nibrs }), 'America/Chicago', '24h')).toBe(
      'Ana Rivera reported that money, $300, was taken by a trick or a false story on 12/23/2026 at 20:00. It was found out on 12/24/2026 at 07:30.',
    );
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

describe('the sentences of a saved draft of no crime', () => {
  const of = (noCrime: 'MissingPerson' | 'FoundProperty' | 'WelfareCheck', over: object) =>
    savedNoCrimeSentences(noCrime, draft({ nibrs: undefined, ...over }), 'America/Chicago', '24h');
  const ada = { nameId: 'n2' };

  it('name whoever is missing once, by either role, with when and where they were last seen', () => {
    const persons = [
      person('ReportingParty'),
      person('MissingPerson', ada, 'Ada', 'Okafor'),
      person('Runaway', ada, 'Ada', 'Okafor'),
    ];
    expect(of('MissingPerson', { persons, property: [] })).toBe(
      'Ana Rivera reported Ada Okafor missing. Ada Okafor was last seen at 100 Main St on 12/23/2026 at 20:00.',
    );
  });

  it('take two people whose records are not said for two', () => {
    const nobody = { nameId: '' } as unknown as Partial<ReportPerson>;
    const persons = [
      person('MissingPerson', nobody, 'Ada', 'Okafor'),
      person('MissingPerson', nobody, 'Ben', 'Okafor'),
    ];
    expect(of('MissingPerson', { persons })).toMatch(/^Okafor, Ada and Okafor, Ben were reported missing\./);
  });

  it('say what was found of the items in the role Found alone, and no serial number', () => {
    const property = [item({ roleValue: 'FOUND', value: null }), item({ roleValue: '7', make: 'Acer' })];
    const text = of('FoundProperty', { property });
    expect(text).toContain('Ana Rivera reported that a black Dell Latitude (computer hardware/software) was found at');
    expect(text).not.toMatch(/Acer|SN-/);
    expect(of('FoundProperty', { property: [] })).toBe('');
  });

  it('say on whom a check was asked for', () => {
    const persons = [person('ReportingParty'), person('Involved', ada, 'Joe', 'Marsh')];
    expect(of('WelfareCheck', { persons })).toBe('Ana Rivera asked for a check on Joe Marsh at 100 Main St.');
  });
});
