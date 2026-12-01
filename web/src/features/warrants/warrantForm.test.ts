// The warrant form's rules that need no server, the body it sends, and where the server's field errors land. The
// server's own rules are tested in WarrantApiTests and the application tests.
import { aWarrant, options } from './testWarrant';
import { warrantLockRoutes, writesWithoutLock } from './api';
import {
  chargeLineErrors,
  emptyCharge,
  emptyWarrant,
  levelFromCharges,
  serverField,
  toDetails,
  warrantSchema,
  warrantValues,
  withCatalogCharge,
  type WarrantFormValues,
} from './warrantForm';

const schema = warrantSchema(options);
const errorsOf = (v: WarrantFormValues) => {
  const result = schema.safeParse(v);
  return result.success ? {} : Object.fromEntries(result.error.issues.map((i) => [i.path.join('.'), i.message]));
};

describe('the writes a warrant takes without its edit lock (D26)', () => {
  it('are the history and its withdrawals, never the facts, the links or the seal', () => {
    for (const sub of [
      '/confirmations',
      '/attempts/a1/withdraw',
      '/locate',
      '/service',
      '/status',
      '/status/e1/withdraw',
      '/checks',
      '/validations',
      '/state-file',
    ])
      expect(writesWithoutLock(sub), sub).toBe(true);
    for (const sub of ['', '/links', '/seal', '/unseal', '/restore', '/lock', '/servicex'])
      expect(writesWithoutLock(sub), sub).toBe(false);
    expect(warrantLockRoutes('w1').writesWithoutLock).toBe(writesWithoutLock);
  });
});

describe('a charge chosen from the catalog', () => {
  it('fills an empty written-out line, keeping what was typed on it, or else adds a line', () => {
    const typed = { ...emptyCharge(), counts: '3', ncicOffenseCode: '1314', originalCaseNumber: 'CR-1' };
    const charge = { id: 'c9', label: 'Aggravated assault', level: 'Felony' };
    expect(withCatalogCharge([typed], charge)).toEqual({
      index: 0,
      line: { ...typed, chargeId: 'c9', chargeLabel: 'Aggravated assault', chargeLevel: 'Felony' },
    });
    const written = { ...emptyCharge(), offenseText: 'Failure to appear' };
    expect(withCatalogCharge([written], charge).index).toBe(1);
    expect(withCatalogCharge([written], charge).line.counts).toBe('1');
  });
});

describe('the warrant form', () => {
  it('reads a warrant back into the body it came from, field for field', () => {
    const w = aWarrant();
    const details = toDetails(warrantValues(w));
    expect(details).toMatchObject({
      typeId: 't1',
      warrantNumber: 'CPF-2026-0042',
      subjectNameId: 'n1',
      subjectNameAsOnWarrant: 'Ray Roe',
      subjectDateOfBirthOnWarrant: '1990-04-01',
      level: 'Misdemeanor',
      charges: [{ chargeId: null, offenseText: 'Failure to appear', counts: 1, ncicOffenseCode: '5015' }],
      bondKind: 'Amount',
      bondAmount: 1500,
      bondTypeId: 'b1',
      cautionIds: ['k1'],
      extradition: 'InStatePickupOnly',
      extraditionLimits: 'Pickup within the county only',
      stateFileOwner: 'ThisAgency',
      ownerAgencyName: null,
      paperLocation: 'Records unit, drawer 3',
    });
    expect(errorsOf(warrantValues(w))).toEqual({});
  });

  it('asks for the choices that change what is recorded, never defaulting them (D10, D13)', () => {
    const errors = errorsOf(emptyWarrant('2026-12-01'));
    expect(errors).toMatchObject({
      typeId: "Choose the warrant's type.",
      warrantNumber: 'The warrant number is required.',
      subject: 'Choose the wanted person from the name index.',
      level: 'Choose felony or misdemeanor.',
      extradition: 'Choose the extradition limits.',
      'charges.0.offenseText': 'Write out the offense.',
    });
  });

  it('checks the dates, the bond, the owner and the rules that need the agency lists', () => {
    const v = {
      ...warrantValues(aWarrant()),
      receivedOn: '2026-10-30',
      expiresOn: '2026-11-02',
      bondAmount: '12.345',
      stateFileOwner: 'OtherAgency',
      extraditionLimits: '',
      cautionIds: ['k2'],
    } satisfies WarrantFormValues;
    expect(errorsOf(v)).toMatchObject({
      receivedOn: 'The date received cannot be before the issue date.',
      expiresOn: 'A stated expiry date must be after the issue date.',
      bondAmount: expect.stringMatching(/dollars and cents/),
      ownerAgencyName: 'Name the agency that enters the warrant in the state file.',
      extraditionLimits: expect.stringMatching(/Describe the extradition limits/),
      cautionNote: expect.stringMatching(/needs a note/),
    });
    // A day's grace for a court in another zone (D7).
    expect(errorsOf({ ...warrantValues(aWarrant()), receivedOn: '2026-11-01' })).toEqual({});
  });

  it('sends nothing that belongs to another choice', () => {
    const v = {
      ...warrantValues(aWarrant()),
      bondKind: 'NoBond',
      stateFileOwner: 'NotEntered',
      notEnteredReason: 'Local only',
    };
    const d = toDetails(v as WarrantFormValues);
    expect(d).toMatchObject({
      bondAmount: null,
      bondTypeId: null,
      ownerAgencyName: null,
      notEnteredReason: 'Local only',
    });
    expect(toDetails({ ...warrantValues(aWarrant()), notEnteredReason: 'Old' }).notEnteredReason).toBeNull();
  });

  it('takes the level from the catalog charges until none is chosen', () => {
    const felony = { ...emptyCharge(), chargeId: 'x', chargeLevel: 'Felony' };
    const misdemeanor = { ...emptyCharge(), chargeId: 'y', chargeLevel: 'Misdemeanor' };
    expect(levelFromCharges([misdemeanor, felony])).toBe('Felony');
    expect(levelFromCharges([misdemeanor])).toBe('Misdemeanor');
    expect(levelFromCharges([emptyCharge()])).toBeUndefined();
    // A correction's lines carry the offense level's name.
    const stored = { ...emptyCharge(), chargeId: 'z', chargeLevel: 'FirstDegreeFelony' };
    const stateJail = { ...emptyCharge(), chargeId: 'w', chargeLevel: 'StateJailFelony' };
    const classA = { ...emptyCharge(), chargeId: 'v', chargeLevel: 'ClassAMisdemeanor' };
    expect(levelFromCharges([stored, misdemeanor])).toBe('Felony');
    expect(levelFromCharges([classA, stateJail])).toBe('Felony');
    expect(levelFromCharges([classA])).toBe('Misdemeanor');
    expect(levelFromCharges([{ ...emptyCharge(), chargeId: 'u' }])).toBeUndefined();
  });

  it('lists a charge line’s errors for the summary, which shows only top-level fields', () => {
    expect(
      chargeLineErrors({
        charges: [undefined, { offenseText: { message: 'Write out the offense.' }, counts: { message: 'Too many.' } }],
      }),
    ).toEqual({
      errors: {
        'charges.1.offenseText': { message: 'Write out the offense.' },
        'charges.1.counts': { message: 'Too many.' },
      },
      labels: { 'charges.1.offenseText': 'Charge 2, offense', 'charges.1.counts': 'Charge 2, counts' },
    });
    expect(chargeLineErrors({ charges: { message: 'A warrant needs at least one charge.' } })).toEqual({
      errors: {},
      labels: {},
    });
  });

  it('puts the server’s field errors on their fields', () => {
    expect(serverField('Details.WarrantNumber')).toBe('warrantNumber');
    expect(serverField('Details.SubjectNameId')).toBe('subject');
    expect(serverField('Details.Charges[1].NcicOffenseCode')).toBe('charges.1.ncicOffenseCode');
    expect(serverField('Details.Charges[0]')).toBe('charges.0.offenseText');
    expect(serverField('Something.Else')).toBeUndefined();
  });
});
