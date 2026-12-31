// The words of the incident's header (roadmap 4.13 PR 1): each cell for what the server gave, and for what it did not.
import type { Read, Source } from '../../components/sourceState';
import type { Incident } from './api';
import { arrestedOf, incidentSummary, victimsOf, type IncidentSources, type ReportCharge } from './incidentSummary';
import type { IncidentNibrs } from './nibrs/api';
import type { ReportPersons } from './people';

const read = <T>(data: T): Read<T> => ({ status: 'read', data });
const loading: Source<never> = { status: 'loading' };
const failed: Source<never> = { status: 'failed' };
const notAllowed: Source<never> = { status: 'notAllowed' };
const notRead: Source<never> = { status: 'notRead' };

let next = 0;
const person = (roleValue: string, displayName: string | undefined, over: object = {}) => ({
  involvementId: `inv-${++next}`,
  nameId: `name-${displayName}`,
  roleValue,
  roleLabel: roleValue,
  sequenceNumber: 1,
  nameWithheld: false,
  pseudonym: null,
  nameRecordNumber: 12,
  snapshot: displayName === undefined ? null : { displayName, nameType: 'Individual', isUnidentified: false },
  ...over,
});
const people = (list: object[], arrestees: object[] = []) =>
  read({ people: list, arrestees } as unknown as ReportPersons);
const linked = (recordType: 'Arrest' | 'Citation', displayName: string, over: object = {}) => ({
  recordType,
  recordId: `rec-${++next}`,
  displayName,
  nameId: `name-${displayName}`,
  nameWithheld: false,
  pseudonym: null,
  ...over,
});
const nibrs = (over: object = {}) =>
  read({ victims: [], offenders: [], arrestees: [], offenses: [], ...over } as unknown as IncidentNibrs);
const victim = (victimType: string, nameDisplay: string | null, nameId: string | null = `name-${nameDisplay}`) => ({
  id: `v-${++next}`,
  details: { victimType, nameId },
  nameDisplay,
});
const charge = (offenseName: string, offenseLevel: number | null, levelLabel: string | null = null) =>
  ({ chargeId: offenseName, offenseName, offenseLevel, levelLabel }) as unknown as ReportCharge;
const item = (itemNumber: number, roleValue: string, over: object = {}) => ({
  itemNumber,
  roleValue,
  propertyDescriptionLabel: 'Bicycles',
  make: null,
  model: null,
  value: null,
  isValueUnknown: false,
  ...over,
});
const place = (over: object = {}) =>
  read({ streetLine: '2300 E Park Blvd', city: 'Plano', zip: '75074', commonPlaceName: 'Walgreens', ...over } as never);

const incident = (over: object = {}) =>
  ({
    occurredOn: '2026-12-18T08:47:00Z',
    occurredTo: '2026-12-18T08:58:00Z',
    reportedOn: '2026-12-18T12:40:00Z',
    reviewStatus: 'Approved',
    status: 'Draft',
    ...over,
  }) as Incident;

const everything = (over: Partial<IncidentSources> = {}): IncidentSources => ({
  charges: read([charge('BURGLARY OF BUILDING', 4, 'State jail felony')]),
  persons: people([]),
  nibrs: nibrs(),
  property: read([]),
  vehicles: read({ vehicles: [], propertyVehicles: [] }),
  location: place(),
  ...over,
});

const summary = (
  sources: Partial<IncidentSources> = {},
  { over = {}, readsNames = true, readsArrests = true, needsApproval = true, reviewRead = true } = {},
) =>
  incidentSummary(
    incident(over),
    everything(sources),
    { readsNames, readsArrests },
    { zone: 'America/Chicago', clock: '24h', needsApproval: reviewRead ? needsApproval : undefined },
  );
/** A cell's words, main lines and notes. */
const cell = (label: string, ...args: Parameters<typeof summary>) => {
  const found = summary(...args).cells.find((c) => c.label === label);
  if (!found) return undefined;
  return found.loading ? 'loading' : [...found.lines, ...(found.notes ?? [])];
};

describe('the headline', () => {
  it('names the most serious offense, whatever its place on the report, and how many more', () => {
    const charges = read([charge('THEFT', 7), charge('NO LEVEL', null), charge('ROBBERY', 2), charge('ARSON', 2)]);
    expect(summary({ charges }).headline).toBe('ROBBERY + 3 more');
  });

  it.each([
    ['no offense', read([]), 'No offense listed yet', /^At /],
    [
      'charges the role cannot read',
      notAllowed,
      'Incident report',
      'Your role cannot read charges, so the offense is not shown.',
    ],
    ['a failed read', failed, 'Incident report', 'The offense could not be read.'],
    ['a read on its way', loading, 'Incident report', /^At /],
  ])('says so with %s', (_, charges, headline, sentence) => {
    const said = summary({ charges });
    expect(said.headline).toBe(headline);
    expect(said.sentence).toMatch(sentence);
  });
});

describe('who', () => {
  it('lists each victim, then who was arrested', () => {
    const persons = people(
      [
        person('Witness', 'Doe, Wit'),
        person('Victim', 'Patel, Priya'),
        person('Victim', 'Lee, Ann'),
        person('Suspect', 'Reyes, Al'),
      ],
      [linked('Arrest', 'Reyes, Al'), linked('Arrest', 'Roe, Bo')],
    );
    expect(cell('Who', { persons })).toEqual(['Patel, Priya', 'Lee, Ann', 'Victims', 'Arrested: Reyes, Al + 1 more']);
  });

  it('shows two of many, and counts the rest', () => {
    const persons = people(['A', 'B', 'C', 'D'].map((n) => person('Victim', n)));
    expect(cell('Who', { persons })).toEqual(['A', 'B', '+ 2 more', 'Victims', 'No suspect listed']);
  });

  it('takes a business that is a victim only in the NIBRS part, and leaves out society', () => {
    const reported = nibrs({ victims: [victim('B', 'Walgreens'), victim('S', null, null)] });
    expect(cell('Who', { nibrs: reported })).toEqual(['Walgreens', 'Victim', 'No suspect listed']);
  });

  it('names a business that is in both parts once', () => {
    const persons = people([
      person('Victim', 'Walgreens', { nameId: 'org-1', snapshot: { displayName: 'Walgreens', nameType: 'Business' } }),
    ]);
    const byRecord = nibrs({ victims: [victim('B', 'WALGREENS', 'org-1')] });
    const withoutName = nibrs({ victims: [victim('B', null, null)] });
    for (const reported of [byRecord, withoutName])
      expect(victimsOf(persons.data, reported.data).map((v) => v.name)).toEqual(['Walgreens']);
  });

  it('names a protected victim once, by the pseudonym, to a user who may not see the name', () => {
    const persons = people([
      person('Victim', '[A.B.]', { nameWithheld: true, pseudonym: 'A.B.', nameRecordNumber: null }),
    ]);
    // The NIBRS part has them too, with no name record: nothing says it is the same person, so they are not added.
    const reported = nibrs({ victims: [victim('I', 'A.B.', null)] });
    expect(cell('Who', { persons, nibrs: reported })).toEqual(['[A.B.]', 'Victim', 'No suspect listed']);
  });

  it('says "Name withheld" of a withheld name with nothing in its place, never its number', () => {
    const persons = people([person('Victim', undefined, { nameWithheld: true })]);
    expect(cell('Who', { persons })?.[0]).toBe('Name withheld');
  });

  it('counts two people whose names are withheld as two, and one who is in both lists as one', () => {
    const hidden = (role: string) => person(role, undefined, { nameWithheld: true, nameId: null });
    expect(cell('Who', { persons: people([hidden('Victim'), hidden('Victim')]) })).toContain('Victims');
    const arrest = () => linked('Arrest', '', { nameWithheld: true, nameId: null });
    const arrested = people([hidden('Arrestee')], [arrest(), arrest()]);
    expect(arrestedOf(arrested.data)).toHaveLength(2);
  });

  it('tells a user who sees the true name that a pseudonym is on file', () => {
    const persons = people([person('Victim', 'Pseudovictim, Alma', { pseudonym: 'A.B.' })]);
    expect(cell('Who', { persons })).toContain('Pseudonym on file');
    const arrested = people([], [linked('Arrest', 'Pseudovictim, Alma', { pseudonym: 'A.B.' })]);
    expect(cell('Who', { persons: arrested })).toContain('Pseudonym on file');
  });

  it('adds a NIBRS victim who is a person only when nobody in People has their name record', () => {
    const persons = people([person('Victim', 'Lee, Ann', { nameId: 'n-1' })]);
    const reported = nibrs({ victims: [victim('I', 'LEE, Ann', 'n-1'), victim('I', 'Roe, Bo', 'n-2')] });
    expect(victimsOf(persons.data, reported.data).map((v) => v.name)).toEqual(['Lee, Ann', 'Roe, Bo']);
  });

  it('takes a NIBRS victim whom People has in another role, by the text of their own row', () => {
    const persons = people([person('ReportingParty', 'Lee, Ann', { nameId: 'n-1' })]);
    const reported = nibrs({ victims: [victim('I', 'LEE, ANN', 'n-1')] });
    expect(cell('Who', { persons, nibrs: reported })).toEqual(['Lee, Ann', 'Victim', 'No suspect listed']);
  });

  it('never says there is no victim when the NIBRS part has one with no name record', () => {
    const hidden = person('Witness', '[A.B.]', { nameWithheld: true, pseudonym: 'A.B.', nameId: null });
    const reported = nibrs({ victims: [victim('I', 'A.B.', null)] });
    expect(cell('Who', { persons: people([hidden]), nibrs: reported })).toEqual([
      'A.B.',
      'Victim',
      'No suspect listed',
    ]);
    const unnamed = nibrs({ victims: [victim('U', null, null), victim('I', null, null)] });
    expect(cell('Who', { nibrs: unnamed })).toEqual(['Not named', 'Not named', 'Victims', 'No suspect listed']);
  });

  it('says nothing of a name record that comes without its name, and shows the victim as one with no record', () => {
    // Without name.read, and for a name closed to this user, the server sends the record's id and no name.
    const others = [person('Witness', 'Roe, Bo', { nameId: 'n-2' })];
    for (const listed of [[], [person('Victim', 'Smith, Al')]])
      for (const type of ['I', 'B']) {
        const [withRecord, without] = ['n-2', null].map((nameId) =>
          cell('Who', {
            persons: people([...others, ...listed]),
            nibrs: nibrs({ victims: [victim(type, null, nameId)] }),
          }),
        );
        expect(withRecord).toEqual(without);
        expect(withRecord?.toString()).not.toContain('Roe');
      }
  });

  it('counts two businesses with no name as two', () => {
    const reported = nibrs({ victims: [victim('B', null, null), victim('B', null, null)] });
    expect(cell('Who', { nibrs: reported })).toEqual(['A business', 'A business', 'Victims', 'No suspect listed']);
  });

  it('falls back on the reporting party, and never calls an agency’s own role a victim', () => {
    const persons = people([person('Complainant', 'Own, Role'), person('ReportingParty', 'Lee, Ann')]);
    expect(cell('Who', { persons })).toEqual(['Lee, Ann', 'Reporting party', 'No suspect listed']);
  });

  it('does not call a cited person arrested', () => {
    const said = cell('Who', { persons: people([], [linked('Citation', 'Driver, Dee')]) });
    expect(said?.toString()).not.toContain('Driver');
  });

  it('names a suspect, one nobody has identified as such, and an offender only the NIBRS part has', () => {
    expect(cell('Who', { persons: people([person('Suspect', 'Roe, Bo')]) })).toContain('Suspect: Roe, Bo');
    const unknown = person('Suspect', 'Unknown', { snapshot: { displayName: 'Unknown', isUnidentified: true } });
    expect(cell('Who', { persons: people([unknown]) })).toContain('Suspect: Unidentified');
    const offenders = [
      { isUnknown: true, nameDisplay: null, details: {} },
      { isUnknown: false, nameDisplay: 'ROE, Bo', details: { nameId: 'n-2' } },
    ];
    expect(cell('Who', { nibrs: nibrs({ offenders }) })).toContain('Suspect: ROE, Bo');
  });

  it.each([
    ['without name.read', { readsNames: false }, {}],
    ['without arrest.read', { readsArrests: false }, {}],
    ['while the NIBRS part could not be read', {}, { nibrs: failed }],
    ['when the NIBRS part has an arrestee', {}, { nibrs: nibrs({ arrestees: [{}] }) }],
    [
      'when it has an offender whose name is not shown',
      {},
      { nibrs: nibrs({ offenders: [{ isUnknown: false, details: {} }] }) },
    ],
  ])('does not say "No suspect listed" %s', (_, reader, sources) => {
    expect(cell('Who', sources, reader)).not.toContain('No suspect listed');
  });

  it('is loading until both parts have answered, and says what could not be read', () => {
    expect(cell('Who', { persons: loading })).toBe('loading');
    expect(cell('Who', { nibrs: loading })).toBe('loading');
    expect(cell('Who', { persons: failed })).toEqual(['Could not be read']);
    expect(cell('Who', { persons: notAllowed })).toEqual(['Your role cannot read names']);
    expect(cell('Who', { nibrs: failed })).toEqual(['Not known', 'Victims in the NIBRS part could not be read']);
    expect(cell('Who', { persons: notRead, nibrs: notRead })).toBeUndefined();
  });
});

describe('what', () => {
  it('names what was taken with its value, counting an item in two roles once', () => {
    const property = read([
      item(1, '7', { make: 'Dell', model: 'Latitude', value: 900 }),
      item(1, '5', { make: 'Dell', model: 'Latitude', value: 900 }),
      item(2, '4', { value: 1500 }),
      item(3, 'EVIDENCE', { value: 7 }),
    ] as never);
    expect(cell('What', { property })).toEqual(['Dell Latitude (Bicycles) stolen', '+ 1 more item', '$2,400 in all']);
  });

  it('says a value is not known rather than leave it out of a sum', () => {
    const one = item(1, '7', { value: 100 });
    const unknown = item(2, '7', { isValueUnknown: true });
    expect(cell('What', { property: read([one, unknown] as never) })).toContain('$100, and 1 of unknown value');
    expect(cell('What', { property: read([unknown] as never) })).toContain('Value not known');
  });

  it('falls back on the offense’s level, and the vehicles on the report', () => {
    const vehicles = read({
      vehicles: [{ roleLabel: 'Suspect vehicle', modelYear: 2015, makeLabel: 'Ford', model: 'F-150' }, {}],
      propertyVehicles: [],
    } as never);
    expect(cell('What', { vehicles })).toEqual(['State jail felony', 'Suspect vehicle: 2015 Ford F-150 + 1 more']);
    const twice = ['Towed', 'Evidence'].map((roleLabel) => ({ vehicleId: 'v-1', roleLabel, model: 'F-150' }));
    const once = read({ vehicles: twice, propertyVehicles: [] } as never);
    expect(cell('What', { vehicles: once })).toEqual(['State jail felony', 'Towed: F-150']);
  });

  it('says what the role cannot read and what failed, never that there is nothing', () => {
    expect(cell('What', { property: notAllowed })).toEqual(['State jail felony', 'Your role cannot read property']);
    expect(cell('What', { property: failed })).toEqual(['State jail felony', 'Property could not be read']);
    expect(cell('What', { charges: notAllowed })).toEqual(['Your role cannot read charges']);
    expect(cell('What', { charges: failed })).toEqual(['Could not be read']);
    expect(cell('What', { property: loading })).toBe('loading');
    expect(cell('What', { charges: loading })).toBe('loading');
    expect(cell('What', { charges: read([]) })).toEqual(['Nothing listed yet']);
    expect(cell('What', { charges: read([charge('NO LEVEL', null)]) })).toEqual(['Offense level not listed']);
  });

  it('says "Nothing listed yet" only when the property and the vehicles were read and have nothing', () => {
    const charges = read([]);
    const evidence = read([item(1, 'EVIDENCE')] as never);
    const vehicles = read({ vehicles: [{ roleLabel: 'Towed', model: 'F-150' }], propertyVehicles: [] } as never);
    for (const more of [
      { property: notAllowed },
      { property: failed },
      { property: evidence },
      { vehicles: notAllowed },
      { vehicles: failed },
      { vehicles },
    ])
      expect(cell('What', { charges, ...more })?.[0]).toBe('No offense listed yet');
  });
});

describe('a report with no offense', () => {
  const charges = read([]);
  const missing = people([person('ReportingParty', 'Doe, Jo'), person('MissingPerson', 'Doe, Ada')]);
  const open = { over: { status: 'Open' } };
  const draftOf = (pattern: string, name: string) => ({ over: { entryType: { id: 't', name, pattern } } });

  it('names who is missing, then who reported it, and says nothing of an offense', () => {
    const sources = { charges, persons: missing };
    expect(summary(sources).headline).toBe('Missing person: Doe, Ada');
    expect(cell('Who', sources)).toEqual(['Doe, Ada', 'Missing', 'Reported by: Doe, Jo']);
    expect(cell('What', sources)).toBeUndefined();
    const runaways = people([person('Runaway', 'Doe, Ada'), person('Runaway', 'Doe, Bo')]);
    expect(summary({ charges, persons: runaways }).headline).toBe('Runaway: Doe, Ada + 1 more');
  });

  it('keeps a withheld name withheld, and a pseudonym a pseudonym', () => {
    const persons = people([person('MissingPerson', undefined, { nameWithheld: true })]);
    expect(summary({ charges, persons }).headline).toBe('Missing person: Name withheld');
    const hidden = people([person('MissingPerson', 'Jane Roe', { pseudonym: 'Jane Roe' })]);
    expect(cell('Who', { charges, persons: hidden })).toEqual(['Jane Roe', 'Missing', 'Pseudonym on file']);
  });

  it('names what was found', () => {
    const property = read([item(1, 'FOUND'), item(2, 'FOUND')] as never);
    expect(summary({ charges, property }).headline).toBe('Found property: Bicycles + 1 more');
    expect(cell('What', { charges, property })).toEqual(['Bicycles found', '+ 1 more item']);
  });

  it('names who was checked on before who asked', () => {
    const persons = people([person('ReportingParty', 'Doe, Jo'), person('Involved', 'Roe, Al')]);
    expect(cell('Who', { charges, persons }, open)).toEqual(['Roe, Al', 'Involved', 'Reported by: Doe, Jo']);
    expect(summary({ charges, persons }, open).headline).toBe('Incident report');
    expect(cell('What', { charges, persons }, open)).toBeUndefined();
  });

  it('takes a draft’s title from a type that is no crime, and keeps asking of one that is', () => {
    const welfare = draftOf('WelfareCheck', 'Welfare check');
    expect(summary({ charges }, welfare).headline).toBe('Welfare check');
    expect(cell('What', { charges }, welfare)).toBeUndefined();
    expect(summary({ charges }, draftOf('Theft', 'Theft')).headline).toBe('No offense listed yet');
  });

  it('keeps its titles once opened', () => {
    expect(summary({ charges, persons: missing }, open).headline).toBe('Missing person: Doe, Ada');
    const property = read([item(1, 'FOUND')] as never);
    expect(summary({ charges, property }, open).headline).toBe('Found property: Bicycles');
  });

  it('is not one where the NIBRS part lists an offense, or a draft’s type is a crime', () => {
    const offense = nibrs({ offenses: [{}] });
    expect(summary({ charges, nibrs: offense }, open).headline).toBe('No offense listed yet');
    expect(summary({ charges, persons: missing }, draftOf('Theft', 'Theft')).headline).toBe('No offense listed yet');
    expect(summary({ charges, nibrs: failed }, open).headline).toBe('No offense listed yet');
  });

  it('keeps a victim beside whoever is missing', () => {
    const persons = people([person('Victim', 'Doe, Jo'), person('MissingPerson', 'Doe, Ada')]);
    expect(cell('Who', { charges, persons })).toEqual(['Doe, Ada', 'Missing', 'Victim: Doe, Jo']);
  });

  it('says something was taken before something was found', () => {
    const property = read([item(1, 'FOUND'), item(2, '7')] as never);
    expect(summary({ charges, property }).headline).toBe('No offense listed yet');
  });

  it.each(['persons', 'property', 'nibrs'])('says nothing until %s arrives', (part) => {
    const sources = { charges, [part]: loading };
    expect(summary(sources, open).headline).toBe('Incident report');
    expect(cell('What', sources, open)).toBe('loading');
  });

  it('still names an offense, and says nothing until the people arrive', () => {
    expect(summary({ persons: missing }).headline).toBe('BURGLARY OF BUILDING');
    expect(summary({ charges, persons: loading }).headline).toBe('Incident report');
  });
});

describe('when and where', () => {
  it('gives the dates in the report’s zone, over midnight too', () => {
    expect(cell('When')).toEqual(['Dec 18, 2026, 02:47 to 02:58 CST', 'Reported Dec 18, 2026, 06:40 CST']);
    const overnight = { occurredOn: '2026-12-24T04:00:00Z', occurredTo: '2026-12-24T13:00:00Z', reportedOn: null };
    expect(cell('When', {}, { over: overnight })).toEqual(['Dec 23, 22:00 to Dec 24, 2026, 07:00 CST']);
    expect(cell('When', {}, { over: { occurredTo: null, reportedOn: null } })).toEqual(['Dec 18, 2026, 02:47 CST']);
    expect(cell('When', {}, { over: { occurredOn: null, reportedOn: null } })).toEqual(['No date or time yet']);
  });

  it('gives the address and the place’s name under it, or why there is none', () => {
    expect(cell('Where')).toEqual(['2300 E Park Blvd', 'Plano 75074', 'Walgreens']);
    expect(cell('Where', { location: undefined })).toEqual(['No location yet']);
    expect(cell('Where', { location: notAllowed })).toEqual(['Your role cannot read locations']);
    expect(cell('Where', { location: failed })).toEqual(['Could not be read']);
    expect(cell('Where', { location: loading })).toBe('loading');
    expect(cell('Where', { location: notRead })).toBeUndefined();
  });
});

describe('the sentence', () => {
  const arrest = people([person('Victim', 'Patel, Priya')], [linked('Arrest', 'Roe, Bo')]);

  it('says where, when, whether anybody was arrested and how far the review is, and names nobody', () => {
    expect(summary({ persons: arrest }).sentence).toBe(
      'At 2300 E Park Blvd on Dec 18, 2026. One person arrested. Approved.',
    );
    expect(summary({}, { needsApproval: false }).sentence).toBe('At 2300 E Park Blvd on Dec 18, 2026.');
  });

  it('gives both dates of a range over several days', () => {
    const over = { occurredOn: '2026-12-18T23:00:00Z', occurredTo: '2026-12-21T13:00:00Z' };
    const said = 'from Dec 18 to Dec 21, 2026.';
    expect(summary({}, { over, needsApproval: false }).sentence).toBe(`At 2300 E Park Blvd ${said}`);
    expect(summary({ location: undefined }, { over, needsApproval: false }).sentence).toBe(`F${said.slice(1)}`);
  });

  it('says less of a draft that has less', () => {
    const over = { occurredOn: null, occurredTo: null, reviewStatus: 'NotSubmitted' };
    expect(summary({ location: undefined }, { over }).sentence).toBe('Not submitted for review yet.');
    expect(summary({ location: undefined }, { over, needsApproval: false }).sentence).toBeUndefined();
  });

  it.each([
    ['the people', { persons: notAllowed }, {}],
    ['the location', { location: notAllowed }, {}],
    ['a failed location', { location: failed }, {}],
    ['the review', {}, { reviewRead: false }],
  ])('is left out when it cannot read %s', (_, sources, options) => {
    expect(summary(sources, options).sentence).toBeUndefined();
  });
});

it('the beat of the report’s own day stands under its address, and nowhere else (roadmap 1.12, D20)', () => {
  const areas = [
    {
      layerId: 'b',
      layerKind: 'Beat',
      layerName: 'Patrol beats',
      method: 'Coordinates',
      areaCode: '11',
      areaName: '11',
    },
    {
      layerId: 'd',
      layerKind: 'District',
      layerName: 'Districts',
      method: 'OutsideAreas',
      areaCode: null,
      areaName: null,
    },
  ];
  const where = (location: Source<never>) => cell('Where', { location }, { over: { areas } });
  expect(where(place() as Source<never>)).toContain('Beat 11');
  for (const location of [failed, notAllowed, notRead, loading])
    expect(JSON.stringify(where(location) ?? '')).not.toContain('Beat');
});
