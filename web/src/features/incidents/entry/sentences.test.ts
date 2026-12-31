import { describe, expect, it } from 'vitest';
import {
  assaultSentences,
  burglarySentences,
  foundSentences,
  foundPropertySentences,
  fraudSentences,
  missingPersonSentences,
  stolenVehicleSentences,
  vehicleInWords,
  writtenDate,
  itemWords,
  theftSentences,
  totalLoss,
  vandalismSentences,
  vehicleBurglarySentences,
  welfareCheckSentences,
  writtenPlace,
  writtenTime,
  type SentenceEntries,
  type SentenceItem,
} from './sentences';

const laptop = { kind: 'Computer Hardware/Software', make: 'Dell', model: 'Latitude', color: 'black', value: '900' };
const bag = { kind: 'Purses/Handbags/Wallets', make: '', model: '', color: '', value: '50' };
const entries = (with_: Partial<SentenceEntries> = {}): SentenceEntries => ({
  reportedBy: { label: 'Ana Rivera' },
  victims: [],
  suspects: [],
  place: { line: '100 Main St, Plano' },
  from: '12/23/2026 at 22:00',
  to: '12/24/2026 at 07:30',
  anythingTaken: 'yes',
  items: [laptop],
  whoDidIt: '',
  ...with_,
});

describe('the sentences of a vehicle burglary', () => {
  it('says what was taken, with its speaker', () => {
    expect(vehicleBurglarySentences(entries())).toEqual([
      'Ana Rivera reported that a black Dell Latitude (computer hardware/software) was taken from a vehicle parked at 100 Main St, Plano between 12/23/2026 at 22:00 and 12/24/2026 at 07:30.',
    ]);
  });
  it('has no speaker without a person in the role Reporting Party', () => {
    expect(vehicleBurglarySentences(entries({ reportedBy: undefined }))[0]).toBe(
      'A black Dell Latitude (computer hardware/software) was reported taken from a vehicle parked at 100 Main St, Plano between 12/23/2026 at 22:00 and 12/24/2026 at 07:30.',
    );
  });
  it('writes "were" for two items and the loss with two valued items', () => {
    expect(vehicleBurglarySentences(entries({ items: [laptop, bag] }))).toEqual([
      'Ana Rivera reported that a black Dell Latitude (computer hardware/software) and purses/handbags/wallets were taken from a vehicle parked at 100 Main St, Plano between 12/23/2026 at 22:00 and 12/24/2026 at 07:30.',
      'The loss was estimated at $950.',
    ]);
  });
  it('says nothing was found taken when attempted, and leaves how far they got to the officer', () => {
    expect(vehicleBurglarySentences(entries({ anythingTaken: 'no', items: [laptop] }))).toEqual([
      'Ana Rivera reported that nothing was found taken from a vehicle parked at 100 Main St, Plano between 12/23/2026 at 22:00 and 12/24/2026 at 07:30.',
    ]);
    expect(vehicleBurglarySentences(entries({ anythingTaken: 'no', reportedBy: undefined }))[0]).toMatch(
      /^Nothing was reported taken from a vehicle parked at /,
    );
  });
  it.each([
    ['the place', { place: undefined }],
    ['"Last seen fine"', { from: '' }],
    ['"Found"', { to: '' }],
    ['an item', { items: [] }],
    ['the answer to "Was anything taken?"', { anythingTaken: '' as const }],
  ])('writes no first sentence without %s', (_, missing) => {
    expect(vehicleBurglarySentences(entries(missing))).toEqual([]);
  });
  it('writes a person withheld from the user by the role they hold', () => {
    const made = vehicleBurglarySentences(entries({ reportedBy: { label: 'Name withheld', withheld: true } }));
    expect(made[0]).toMatch(/^The reporting person reported that /);
    expect(made.join(' ')).not.toContain('withheld');
  });
  it('writes a withheld place as "the location"', () => {
    const made = vehicleBurglarySentences(entries({ place: { line: 'Location withheld', withheld: true } }));
    expect(made[0]).toContain('parked at the location between');
    expect(made[0]).not.toContain('withheld');
  });
  it.each([
    ['an address', { kind: 'Address', streetLine: '100 Main St', streets: '100 Main St' }, '100 Main St'],
    [
      'a corner',
      { kind: 'Intersection', streetLine: '15th St & K Ave', streets: '15th St & K Ave' },
      '15th St & K Ave',
    ],
    [
      'a named place, without its name',
      { kind: 'NamedPlace', streetLine: 'Rosa Diaz residence, 4512 Harborview Ln', streets: '4512 Harborview Ln' },
      '4512 Harborview Ln',
    ],
    [
      'a described place, without its description',
      { kind: 'DescribedPlace', streetLine: 'Behind the Diaz barn, FM 1461', streets: 'FM 1461' },
      'FM 1461',
    ],
    ['a point', { kind: 'CoordinatesOnly', streetLine: '33.0198,-96.6989', streets: '' }, '33.0198,-96.6989'],
  ])('writes %s by what says where it is', (_, place, line) => {
    expect(writtenPlace(place)).toEqual({ line });
  });
  it.each([
    ['a named place', { kind: 'NamedPlace', streetLine: 'Rosa Diaz residence', streets: '' }],
    ['a named place whose name is withheld', { kind: 'NamedPlace', streetLine: 'Named place', streets: '' }],
    ['a place whose streets were not read', { kind: 'Address', streetLine: '100 Main St', streets: null }],
  ])('writes %s with no street as "the location"', (_, place) => {
    const made = vehicleBurglarySentences(entries({ place: writtenPlace(place) }));
    expect(made[0]).toContain('parked at the location between');
    expect(made[0]).not.toMatch(/Diaz|Named place|Main St/);
  });
  it('writes a negative only when it was answered', () => {
    expect(vehicleBurglarySentences(entries({ whoDidIt: 'nobody' })).at(-1)).toBe('No suspect was seen.');
    expect(vehicleBurglarySentences(entries()).join(' ')).not.toContain('suspect');
  });
  it('says a person who was not identified was seen', () => {
    expect(vehicleBurglarySentences(entries({ whoDidIt: 'seen' })).at(-1)).toBe(
      'A person who was not identified was seen.',
    );
  });
  it('names the suspect by name, never by a pronoun', () => {
    expect(vehicleBurglarySentences(entries({ whoDidIt: 'known', suspects: [{ label: 'Sam Cole' }] })).at(-1)).toBe(
      'Sam Cole was named as the suspect.',
    );
    expect(
      vehicleBurglarySentences(
        entries({ whoDidIt: 'known', suspects: [{ label: 'Sam Cole' }, { label: 'Lee Hart' }] }),
      ).at(-1),
    ).toBe('Sam Cole and Lee Hart were named as suspects.');
  });
  it('writes no suspect sentence until one is on the page, and names no withheld suspect', () => {
    expect(vehicleBurglarySentences(entries({ whoDidIt: 'known' }))).toHaveLength(1);
    expect(
      vehicleBurglarySentences(
        entries({ whoDidIt: 'known', suspects: [{ label: 'Name withheld', withheld: true }] }),
      ).at(-1),
    ).toBe('A suspect was named.');
  });
  it('holds no pronoun', () => {
    const text = vehicleBurglarySentences(
      entries({ items: [laptop, bag], whoDidIt: 'known', suspects: [{ label: 'Sam Cole' }] }),
    ).join(' ');
    expect(text).not.toMatch(/\b(he|she|they|his|her|their|him|them|I)\b/);
  });
});

describe('the sentences of a theft', () => {
  it('says from where and between which times', () => {
    expect(theftSentences(entries({ whoDidIt: 'nobody' }))).toEqual([
      'Ana Rivera reported that a black Dell Latitude (computer hardware/software) was taken from 100 Main St, Plano between 12/23/2026 at 22:00 and 12/24/2026 at 07:30.',
      'No suspect was seen.',
    ]);
  });
  it('says "on" with one time, and nothing without a time or a place', () => {
    expect(theftSentences(entries({ to: '', reportedBy: undefined }))[0]).toBe(
      'A black Dell Latitude (computer hardware/software) was reported taken from 100 Main St, Plano on 12/23/2026 at 22:00.',
    );
    expect(theftSentences(entries({ from: '', to: '' }))).toEqual([]);
    expect(theftSentences(entries({ place: undefined }))).toEqual([]);
  });
  it('says only that nothing was taken where they got away with nothing', () => {
    expect(theftSentences(entries({ anythingTaken: 'no', to: '' }))).toEqual([
      'Ana Rivera reported that nothing was taken from 100 Main St, Plano on 12/23/2026 at 22:00.',
    ]);
  });
  it('writes a withheld place as "the location"', () => {
    expect(theftSentences(entries({ place: { line: 'Hidden', withheld: true } }))[0]).toContain(
      'taken from the location between',
    );
  });
});

describe('an item in a sentence', () => {
  it('is its colour, make and model with its kind, or its kind alone', () => {
    expect(itemWords(laptop)).toBe('a black Dell Latitude (computer hardware/software)');
    expect(itemWords({ ...laptop, color: '', make: 'Apple', model: 'iPad' })).toBe(
      'an Apple iPad (computer hardware/software)',
    );
    expect(itemWords(bag)).toBe('purses/handbags/wallets');
    expect(itemWords({ ...bag, color: 'brown' })).toBe('brown purses/handbags/wallets');
    // With its code, as the pages give it: one thing is one thing, so "was found" reads right.
    expect(itemWords({ ...bag, code: '25' })).toBe('a purse or wallet');
    expect(itemWords({ ...bag, code: '25', color: 'brown' })).toBe('a brown purse or wallet');
    expect(itemWords({ ...bag, code: '04' })).toBe('a bicycle');
  });
  it('never holds its serial number, also where the entry given carries one (E18, rule 5)', () => {
    const numbered = { ...laptop, serialNumber: '7HXQ2T3' };
    expect(itemWords(numbered)).toBe('a black Dell Latitude (computer hardware/software)');
    expect(vehicleBurglarySentences(entries({ items: [numbered] })).join(' ')).not.toContain('7HXQ2T3');
  });
  it('adds up only the items that have a value, from two on', () => {
    expect(totalLoss([laptop])).toBeUndefined();
    expect(totalLoss([laptop, { ...bag, value: '' }])).toBeUndefined();
    expect(totalLoss([laptop, { ...bag, value: '1,100' }])).toBe('$2,000');
    expect(totalLoss([{ ...laptop, value: '900.50' }, bag])).toBe('$950.50');
    expect(
      totalLoss([
        { ...laptop, value: '0.1' },
        { ...bag, value: '0.2' },
      ]),
    ).toBe('$0.30');
  });
});

describe('a time in a sentence', () => {
  it('follows the agency’s clock', () => {
    expect(writtenTime('2026-12-23T22:05', '24h')).toBe('12/23/2026 at 22:05');
    expect(writtenTime('2026-12-23T22:05', '12h')).toBe('12/23/2026 at 10:05 PM');
    expect(writtenTime('2026-12-23T00:05', '12h')).toBe('12/23/2026 at 12:05 AM');
    expect(writtenTime('', '12h')).toBe('');
  });
});

describe('the sentences of an assault', () => {
  const victims = [{ label: 'Ana Rivera' }];
  const suspects = [{ label: 'Joe Doe' }];
  const known = { victims, suspects, whoDidIt: 'known' as const, to: '' };
  const first = 'Ana Rivera reported an assault at 100 Main St, Plano on 12/23/2026 at 22:00.';

  it('says that one was reported and who was named, and nothing of what was taken on another type', () => {
    expect(assaultSentences(entries(known))).toEqual([
      first,
      'Ana Rivera was named as the victim and Joe Doe as the suspect.',
    ]);
    expect(assaultSentences(entries({ ...known, items: [laptop, bag] })).join(' ')).not.toMatch(/loss|taken/);
  });
  it('writes "between" with both times, and has no speaker with nobody in that role', () => {
    expect(assaultSentences(entries({ reportedBy: undefined }))).toEqual([
      'An assault at 100 Main St, Plano between 12/23/2026 at 22:00 and 12/24/2026 at 07:30 was reported.',
    ]);
  });
  it.each([
    ['the place', { place: undefined }],
    ['when it happened', { from: '' }],
  ])('writes no first sentence without %s', (_, missing) => {
    expect(assaultSentences(entries({ ...known, ...missing }))).toEqual([
      'Ana Rivera was named as the victim and Joe Doe as the suspect.',
    ]);
  });
  it('names nobody as the victim until both are entered', () => {
    expect(assaultSentences(entries({ ...known, victims: [] }))).toEqual([first, 'Joe Doe was named as the suspect.']);
    expect(assaultSentences(entries({ ...known, suspects: [], whoDidIt: 'nobody' }))).toEqual([
      first,
      'No suspect was seen.',
    ]);
    const seen = { ...known, suspects: [{ label: 'x', unidentified: true }], whoDidIt: 'seen' as const };
    expect(assaultSentences(entries(seen))[1]).toBe('A person who was not identified was seen.');
  });
  it('names several of each', () => {
    const two = { victims: [...victims, { label: 'Sam Roe' }], suspects: [...suspects, { label: 'Kim Fox' }] };
    expect(assaultSentences(entries({ ...known, ...two }))[1]).toBe(
      'Ana Rivera and Sam Roe were named as the victims and Joe Doe and Kim Fox as the suspects.',
    );
  });
  it('writes somebody withheld by the role they hold, whatever their label', () => {
    const withheld = [{ label: 'Secret Name', withheld: true }];
    const second = (over: Partial<SentenceEntries>) => assaultSentences(entries({ ...known, ...over }))[1];
    expect(second({ victims: withheld })).toBe('A victim was named, and Joe Doe was named as the suspect.');
    expect(second({ suspects: withheld })).toBe('Ana Rivera was named as the victim, and a suspect was named.');
    // Two are never said as one.
    const two = [...withheld, { label: 'Other Name' }];
    expect(second({ victims: two })).toBe('Victims were named, and Joe Doe was named as the suspect.');
    expect(second({ suspects: two })).toBe('Ana Rivera was named as the victim, and suspects were named.');
    expect(second({ victims: two, suspects: two })).toBe('Victims and suspects were named.');
    expect(second({ victims: withheld, suspects: withheld })).toBe('A victim and a suspect were named.');
  });
});

describe('the sentences of a burglary', () => {
  const when = 'between 12/23/2026 at 22:00 and 12/24/2026 at 07:30';
  it('say that the place was entered, how, and what was taken', () => {
    const truck = { kind: 'Trucks', code: '37', make: 'Ford', model: '', color: 'red', value: '9000' };
    expect(
      burglarySentences(entries({ gotIn: 'yes', methodOfEntry: 'F', items: [laptop, truck], whoDidIt: 'nobody' })),
    ).toEqual([
      `Ana Rivera reported that 100 Main St, Plano was entered ${when}.`,
      'Entry was forced.',
      'A black Dell Latitude (computer hardware/software) and a red Ford (truck) were reported taken.',
      'No suspect was seen.',
    ]);
  });
  it('say what was answered and no more', () => {
    const said = burglarySentences(entries({ gotIn: 'yes', anythingTaken: 'no', reportedBy: undefined }));
    expect(said).toEqual([`100 Main St, Plano was reported entered ${when}.`, 'Nothing was reported taken.']);
    expect(burglarySentences(entries({ gotIn: 'yes', methodOfEntry: 'N', items: [] }))).toEqual([
      `Ana Rivera reported that 100 Main St, Plano was entered ${when}.`,
      'Entry was not forced.',
    ]);
    expect(burglarySentences(entries({ gotIn: '', whoDidIt: 'nobody' }))).toEqual(['No suspect was seen.']);
  });
  it('say of an attempt that someone tried, and nothing of the force or of what was taken', () => {
    const tried = { gotIn: 'no', methodOfEntry: 'F' } as const;
    expect(burglarySentences(entries(tried))).toEqual([
      `Ana Rivera reported that someone tried to enter 100 Main St, Plano ${when}.`,
    ]);
    expect(
      burglarySentences(entries({ ...tried, to: '', reportedBy: undefined, place: { line: '', withheld: true } })),
    ).toEqual(['An attempt to enter the location on 12/23/2026 at 22:00 was reported.']);
  });
});

describe('the sentences of vandalism', () => {
  const car = { kind: 'Automobiles', code: '03', make: 'Honda', model: 'Civic', color: '', value: '1200' };
  const home = { kind: 'Structures-Single Occupancy Dwellings', code: '29', make: '', model: '', color: '', value: '' };
  it('say what was damaged, where and when, and the cost', () => {
    expect(vandalismSentences(entries({ items: [car], to: '' }))).toEqual([
      'Ana Rivera reported that a Honda Civic (automobile) at 100 Main St, Plano was damaged on 12/23/2026 at 22:00.',
      'The cost was estimated at $1,200.',
    ]);
  });
  it('name a building by one of its kind, and give no cost while an item has none', () => {
    expect(vandalismSentences(entries({ items: [home, car], to: '', reportedBy: undefined }))).toEqual([
      'A home and a Honda Civic (automobile) at 100 Main St, Plano were reported damaged on 12/23/2026 at 22:00.',
    ]);
  });
  it('say nothing of the damage while nothing is listed', () => {
    expect(vandalismSentences(entries({ items: [], whoDidIt: 'nobody' }))).toEqual(['No suspect was seen.']);
  });
});

describe('the sentences of a stolen vehicle', () => {
  const camry = { year: '2019', color: 'Blue', make: 'Toyota', model: 'Camry', kind: 'Automobile' };
  const taken = { vehicle: camry, tookVehicle: 'yes', to: '' } as const;
  it('say what was taken, from where and when, and that it was found', () => {
    expect(stolenVehicleSentences(entries(taken))).toEqual([
      'Ana Rivera reported that a 2019 blue Toyota Camry was taken from 100 Main St, Plano on 12/23/2026 at 22:00.',
    ]);
    const found = { foundOn: writtenDate('2026-12-28'), foundAt: { line: '9 Elm St' } };
    expect(stolenVehicleSentences(entries({ ...taken, ...found, reportedBy: undefined }))).toEqual([
      'A 2019 blue Toyota Camry was reported taken from 100 Main St, Plano on 12/23/2026 at 22:00.',
      'It was found at 9 Elm St on 12/28/2026.',
    ]);
    // A place withheld from the user is not in the sentence.
    expect(
      stolenVehicleSentences(entries({ ...taken, ...found, foundAt: { line: '9 Elm St', withheld: true } }))[1],
    ).toBe('It was found on 12/28/2026.');
  });
  it('say of an attempt that someone tried', () => {
    expect(stolenVehicleSentences(entries({ ...taken, tookVehicle: 'no' }))).toEqual([
      'Ana Rivera reported that someone tried to take a 2019 blue Toyota Camry from 100 Main St, Plano on 12/23/2026 at 22:00.',
    ]);
  });
  it('say nothing of it before the vehicle, the answer, the place and the time are there', () => {
    for (const missing of [{ vehicle: undefined }, { tookVehicle: '' }, { place: undefined }, { from: '' }] as const)
      expect(stolenVehicleSentences(entries({ ...taken, ...missing }))).toEqual([]);
  });
  it('name a vehicle by its kind where neither its make nor its model is known', () => {
    const bare = { year: '', color: '', make: '', model: '' };
    expect(vehicleInWords({ ...bare, kind: 'Automobile' })).toBe('an automobile');
    expect(vehicleInWords({ ...bare, color: 'Red', kind: 'Trailer' })).toBe('a red trailer');
    expect(vehicleInWords({ ...bare, kind: 'Other' })).toBe('a vehicle');
    expect(vehicleInWords({ ...bare, make: 'Ford', kind: 'Truck' })).toBe('a Ford');
  });
});

describe('the sentences of a fraud', () => {
  const money = { kind: 'Money', code: '20', make: '', model: '', color: '', value: '1200' };
  const card = { kind: 'Credit/Debit Cards', code: '09', make: '', model: '', color: '', value: '' };
  const identity = { kind: 'Identity-Intangible', code: '66', make: '', model: '', color: '', value: '' };
  it('say what was lost, how, when it happened and when it was found out', () => {
    expect(fraudSentences(entries({ kindOfFraud: 'WireOrPhone', items: [money], whoDidIt: 'nobody' }))).toEqual([
      'Ana Rivera reported that money, $1,200, was taken by a call or a message on 12/23/2026 at 22:00.',
      'It was found out on 12/24/2026 at 07:30.',
      'No suspect was seen.',
    ]);
    expect(
      fraudSentences(entries({ kindOfFraud: 'IdentityUsed', items: [identity, card], to: '', reportedBy: undefined })),
    ).toEqual([
      'Personal identifying information and credit/debit cards were reported taken by the use of somebody’s identity on 12/23/2026 at 22:00.',
    ]);
  });
  it('say of one that got nothing that someone tried', () => {
    const tried = { kindOfFraud: 'FalseStory', anythingTaken: 'no', to: '' } as const;
    expect(fraudSentences(entries(tried))).toEqual([
      'Ana Rivera reported that someone tried to get something by a trick or a false story on 12/23/2026 at 22:00.',
    ]);
    expect(fraudSentences(entries({ ...tried, reportedBy: undefined }))).toEqual([
      'An attempt to get something by a trick or a false story on 12/23/2026 at 22:00 was reported.',
    ]);
  });
  it('say nothing of it before its kind, its time and what was lost are there', () => {
    expect(fraudSentences(entries({ items: [money] }))).toEqual([]);
    expect(fraudSentences(entries({ kindOfFraud: 'FalseStory', items: [money], from: '' }))).toEqual([]);
    expect(fraudSentences(entries({ kindOfFraud: 'FalseStory', items: [] }))).toEqual([]);
  });
});

describe('a vehicle in a sentence', () => {
  const none = { year: '', color: '', make: '', model: '' };

  it('is counted by its kind, and equipment by the piece', () => {
    expect(vehicleInWords({ ...none, kind: 'Automobile' })).toBe('an automobile');
    expect(vehicleInWords({ ...none, color: 'Yellow', kind: 'Construction Equipment' })).toBe(
      'a piece of yellow construction equipment',
    );
    expect(vehicleInWords({ ...none, kind: 'Farm Equipment' })).toBe('a piece of farm equipment');
    expect(vehicleInWords({ ...none, make: 'Deere', kind: 'Farm Equipment' })).toBe('a Deere');
  });
});

describe('the sentences of drugs or a weapon found', () => {
  const marijuana = { kind: 'drug', typeCode: 'E', measurementCode: 'GM', amount: '2.5' } as const;
  const heroin = { kind: 'drug', typeCode: 'D', measurementCode: 'XX', amount: '' } as const;
  const pistol = { kind: 'weapon', code: '12', make: 'Glock', model: '19' } as const;
  const lee = { label: 'Lee Fox' };
  const found = (with_: Partial<SentenceEntries> = {}) =>
    foundSentences(entries({ reportedBy: undefined, to: '', whoDidIt: 'known', suspects: [lee], ...with_ }));
  const at = ' at 100 Main St, Plano on 12/23/2026 at 22:00.';

  it('say what was found, with whom, where and when, and the weapon after the drugs', () => {
    expect(found({ found: [marijuana] })).toEqual([`2.5 grams of marijuana were found with Lee Fox${at}`]);
    expect(found({ found: [heroin] })).toEqual([`Heroin was found with Lee Fox${at}`]);
    expect(found({ found: [pistol, heroin, { kind: 'equipment' }] })).toEqual([
      `Heroin and drug equipment were found with Lee Fox${at}`,
      'A Glock 19 (handgun) was found with Lee Fox.',
    ]);
    expect(found({ found: [{ ...pistol, make: '', model: '' }] })).toEqual([`A handgun was found with Lee Fox${at}`]);
  });
  it('say a drug with no amount once, and two amounts of one drug as two', () => {
    expect(found({ found: [heroin, heroin] })).toEqual([`Heroin was found with Lee Fox${at}`]);
    expect(found({ found: [marijuana, marijuana] })).toEqual([
      `2.5 grams of marijuana and 2.5 grams of marijuana were found with Lee Fox${at}`,
    ]);
  });
  it('count two weapons that read alike, and no two that do not', () => {
    const plain = { ...pistol, make: '', model: '' };
    expect(found({ found: [plain, plain] })).toEqual([`2 handguns were found with Lee Fox${at}`]);
    expect(found({ found: [pistol, pistol, plain] })).toEqual([
      `2 Glock 19 (handguns) and a handgun were found with Lee Fox${at}`,
    ]);
    expect(found({ found: [plain, { ...plain, code: '20' }, { ...plain, code: '20' }] })).toEqual([
      `A handgun and 2 knives or other blades were found with Lee Fox${at}`,
    ]);
  });
  it('name nobody who is withheld, not known or not the officer’s answer', () => {
    expect(found({ found: [heroin], suspects: [{ label: 'Name withheld', withheld: true }] })).toEqual([
      `Heroin was found with the suspect${at}`,
    ]);
    expect(found({ found: [heroin], whoDidIt: '' })[0]).toBe(`Heroin was found${at}`);
    expect(found({ found: [heroin], suspects: [], whoDidIt: 'nobody' })[0]).toBe(`Heroin was found${at}`);
  });
  it('write none without something found, a place or a time', () => {
    expect(found({ found: [], suspects: [], whoDidIt: '' })).toEqual([]);
    expect(found({ found: [heroin], place: undefined, suspects: [], whoDidIt: '' })).toEqual([]);
    expect(found({ found: [heroin], from: '', suspects: [], whoDidIt: '' })).toEqual([]);
  });
});

describe('the sentences of a missing person', () => {
  const said = (over: Partial<SentenceEntries> = {}) =>
    missingPersonSentences(entries({ items: [], anythingTaken: '', missing: [{ label: 'Ada Okafor' }], ...over }));
  it('say who reported whom missing, and when and where they were last seen', () => {
    expect(said()).toEqual([
      'Ana Rivera reported Ada Okafor missing.',
      'Ada Okafor was last seen at 100 Main St, Plano on 12/23/2026 at 22:00.',
    ]);
    expect(said({ reportedBy: undefined })[0]).toBe('Ada Okafor was reported missing.');
  });
  it('speak of two as two, and name nobody where one of them is withheld or not identified', () => {
    const two = [{ label: 'Ada Okafor' }, { label: 'Ben Okafor' }];
    expect(said({ missing: two })).toEqual([
      'Ana Rivera reported Ada Okafor and Ben Okafor missing.',
      'Ada Okafor and Ben Okafor were last seen at 100 Main St, Plano on 12/23/2026 at 22:00.',
    ]);
    expect(said({ missing: [...two.slice(0, 1), { label: 'Name No. 7', withheld: true }] }).join(' ')).toBe(
      'Ana Rivera reported people missing. The missing people were last seen at 100 Main St, Plano on 12/23/2026 at 22:00.',
    );
    expect(said({ missing: [{ label: 'Unknown', unidentified: true }], reportedBy: undefined })[0]).toBe(
      'A person was reported missing.',
    );
  });
  it('leave out where they were last seen until both the place and the time are there, and say nothing with nobody missing', () => {
    expect(said({ place: undefined })).toHaveLength(1);
    expect(said({ from: '' })).toHaveLength(1);
    expect(said({ missing: [] })).toEqual([]);
  });
  it('never say that anybody was entered anywhere', () => {
    expect(said().join(' ')).not.toMatch(/enter|NCIC|TCIC|clearinghouse|state|national/i);
  });
});

describe('the sentence of found property', () => {
  it('says what was found, where and when, and who said so', () => {
    const to = '';
    expect(foundPropertySentences(entries({ to }))).toEqual([
      'Ana Rivera reported that a black Dell Latitude (computer hardware/software) was found at 100 Main St, Plano on 12/23/2026 at 22:00.',
    ]);
    expect(foundPropertySentences(entries({ to, reportedBy: undefined, items: [laptop, bag] }))).toEqual([
      'A black Dell Latitude (computer hardware/software) and purses/handbags/wallets were found at 100 Main St, Plano on 12/23/2026 at 22:00.',
    ]);
  });
  it('speaks of one kind of thing the list words as several as several, and of one named thing as one', () => {
    const said = (item: Partial<SentenceItem>) =>
      foundPropertySentences(entries({ to: '', reportedBy: undefined, items: [{ ...bag, ...item }] }))[0]?.split(
        ' at ',
      )[0];
    expect(said({ kind: 'Identity Documents', code: '65' })).toBe('Identity documents were found');
    expect(said({ kind: 'Clothes/Furs', code: '06', color: 'brown' })).toBe('Brown clothes/furs were found');
    expect(said({ kind: 'Money', code: '20' })).toBe('Money was found');
    expect(said({ code: '25' })).toBe('A purse or wallet was found');
    // Ends in an s, and is one all the same.
    expect(said({ kind: 'Buses', code: '05' })).toBe('A bus was found');
    expect(said({ kind: 'Portable Electronic Communications', code: '75', make: 'Apple' })).toBe(
      'An Apple (portable electronic communications) was found',
    );
  });
  it('waits for the item, the place and the time', () => {
    expect(foundPropertySentences(entries({ items: [] }))).toEqual([]);
    expect(foundPropertySentences(entries({ place: undefined }))).toEqual([]);
    expect(foundPropertySentences(entries({ from: '' }))).toEqual([]);
  });
});

describe('the sentence of a welfare check', () => {
  const said = (involved: SentenceEntries['involved'], over: Partial<SentenceEntries> = {}) =>
    welfareCheckSentences(entries({ items: [], anythingTaken: '', involved, ...over }));
  it('says who asked for it and where, and on whom where one person is it', () => {
    expect(said([{ label: 'Joe Marsh' }])).toEqual([
      'Ana Rivera asked for a check on Joe Marsh at 100 Main St, Plano.',
    ]);
    expect(said([])).toEqual(['Ana Rivera asked for a welfare check at 100 Main St, Plano.']);
    expect(said([{ label: 'Joe Marsh' }, { label: 'Kay Marsh' }])).toEqual([
      'Ana Rivera asked for a welfare check at 100 Main St, Plano.',
    ]);
    expect(said([{ label: 'Name No. 7', withheld: true }])[0]).toBe(
      'Ana Rivera asked for a welfare check at 100 Main St, Plano.',
    );
  });
  it('says nothing of a check nobody is named as asking for', () => {
    expect(said([{ label: 'Joe Marsh' }], { reportedBy: undefined })).toEqual([]);
  });
});
