import { describe, expect, it } from 'vitest';
import { itemWords, totalLoss, vehicleBurglarySentences, writtenTime, type SentenceEntries } from './sentences';

const laptop = { kind: 'Computer Hardware/Software', make: 'Dell', model: 'Latitude', color: 'black', value: '900' };
const bag = { kind: 'Purses/Handbags/Wallets', make: '', model: '', color: '', value: '50' };
const entries = (with_: Partial<SentenceEntries> = {}): SentenceEntries => ({
  reportedBy: { label: 'Rivera, Ana' },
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
      'Rivera, Ana reported that a black Dell Latitude (computer hardware/software) was taken from a vehicle parked at 100 Main St, Plano between 12/23/2026 at 22:00 and 12/24/2026 at 07:30.',
    ]);
  });
  it('has no speaker without a person in the role Reporting Party', () => {
    expect(vehicleBurglarySentences(entries({ reportedBy: undefined }))[0]).toBe(
      'A black Dell Latitude (computer hardware/software) was reported taken from a vehicle parked at 100 Main St, Plano between 12/23/2026 at 22:00 and 12/24/2026 at 07:30.',
    );
  });
  it('writes "were" for two items and the loss with two valued items', () => {
    expect(vehicleBurglarySentences(entries({ items: [laptop, bag] }))).toEqual([
      'Rivera, Ana reported that a black Dell Latitude (computer hardware/software) and purses/handbags/wallets were taken from a vehicle parked at 100 Main St, Plano between 12/23/2026 at 22:00 and 12/24/2026 at 07:30.',
      'The loss was estimated at $950.',
    ]);
  });
  it('says nothing was found taken when attempted, and leaves how far they got to the officer', () => {
    expect(vehicleBurglarySentences(entries({ anythingTaken: 'no', items: [laptop] }))).toEqual([
      'Rivera, Ana reported that nothing was found taken from a vehicle parked at 100 Main St, Plano between 12/23/2026 at 22:00 and 12/24/2026 at 07:30.',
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
    expect(vehicleBurglarySentences(entries({ whoDidIt: 'known', suspects: [{ label: 'Cole, Sam' }] })).at(-1)).toBe(
      'Cole, Sam was named as the suspect.',
    );
    expect(
      vehicleBurglarySentences(
        entries({ whoDidIt: 'known', suspects: [{ label: 'Cole, Sam' }, { label: 'Hart, Lee' }] }),
      ).at(-1),
    ).toBe('Cole, Sam and Hart, Lee were named as suspects.');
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
      entries({ items: [laptop, bag], whoDidIt: 'known', suspects: [{ label: 'Cole, Sam' }] }),
    ).join(' ');
    expect(text).not.toMatch(/\b(he|she|they|his|her|their|him|them|I)\b/);
  });
});

describe('an item in a sentence', () => {
  it('is its colour, make and model with its kind, or its kind alone', () => {
    expect(itemWords(laptop)).toBe('a black Dell Latitude (computer hardware/software)');
    expect(itemWords({ ...laptop, color: '', make: 'Apple', model: 'iPad' })).toBe(
      'an Apple iPad (computer hardware/software)',
    );
    expect(itemWords(bag)).toBe('purses/handbags/wallets');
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
