import { describe, expect, it } from 'vitest';
import type { IncidentNibrs } from '../nibrs/api';
import type { EntryChoice } from './api';
import { changedLines, typeChange, type TypeChangeResult } from './typeChange';

const offense = (id: string, offenseCode: string) => ({ id, offenseCode, offenseName: `Name of ${offenseCode}` });
const charge = (chargeId: string, ...codes: string[]) => ({
  chargeId,
  offenseName: `Charge ${chargeId}`,
  mappedCodeCount: codes.length,
  groupACandidates: codes.map((code) => ({ code })),
});
/** A vehicle burglary as its page saved it: the offense and the charge are the type's, and nobody has changed either. */
const report = (over: object = {}) =>
  ({
    offenses: [offense('o1', '23F')],
    charges: [charge('burglary', '23F')],
    filledChargeIds: ['burglary'],
    property: { segments: [{ lossType: '7', descriptions: [{ code: '07' }] }] },
    offenders: [],
    filledAnswers: {
      answers: [
        { answer: 'offense', entryId: 'o1' },
        { answer: '7', entryId: 'o1' },
      ],
    },
    ...over,
  }) as unknown as IncidentNibrs;
const theft = (over: Partial<EntryChoice> = {}): EntryChoice => ({
  id: 't1',
  name: 'Theft',
  hint: '',
  group: 'Crime',
  pattern: 'Theft',
  kind: null,
  openParts: [],
  charges: [],
  putsChargeOn: false,
  sentencesStartNarrative: true,
  ...over,
});
const its = (id: string, outsidePattern = false) => ({
  id,
  name: `Charge ${id}`,
  statute: null,
  level: null,
  outsidePattern,
  nibrsCodes: [],
});
const asked = { kindOfTheft: '', whatTheyDid: '', kindOfFraud: '', force: '', hadPermission: '' } as const;

describe('typeChange', () => {
  it('takes off what the old type put on, and puts on the kind the officer says', () => {
    const change = typeChange(report(), theft(), { ...asked, kindOfTheft: 'Shoplifting', force: 'no' });
    expect(change.removeOffenses).toEqual([{ id: 'o1', code: '23F', name: 'Name of 23F' }]);
    expect(change.removeCharges).toEqual([{ id: 'burglary', name: 'Charge burglary' }]);
    expect(change.addCodes).toEqual(['23C']);
    expect([change.keptOffenses, change.keptCharges, change.addCharge, change.why]).toEqual([
      [],
      [],
      undefined,
      undefined,
    ]);
  });
  it('never offers to take off an offense or a charge the officer added or changed', () => {
    const change = typeChange(
      report({
        offenses: [offense('o1', '23F'), offense('o2', '290')],
        charges: [charge('burglary', '23F'), charge('own', '23H')],
        filledChargeIds: [],
        filledAnswers: { answers: [{ answer: '7', entryId: 'o1' }] },
      }),
      theft({ kind: 'Other' }),
      asked,
    );
    expect([change.removeOffenses, change.removeCharges]).toEqual([[], []]);
    expect(change.keptOffenses.map((o) => o.code)).toEqual(['23F', '290']);
    expect(change.keptCharges.map((c) => c.id)).toEqual(['burglary', 'own']);
    expect(change.addCodes).toEqual(['23H']);
  });
  it('leaves an offense and a charge both types have', () => {
    const to = theft({ kind: 'FromVehicle', putsChargeOn: true, charges: [its('burglary')] });
    const change = typeChange(report(), to, asked);
    expect([change.removeOffenses, change.addCodes, change.removeCharges, change.addCharge]).toEqual([
      [],
      [],
      [],
      undefined,
    ]);
    expect(change.keptOffenses.map((o) => o.code)).toEqual(['23F']);
  });
  it('puts on the one charge of the new type, and never one of a list', () => {
    const one = theft({ kind: 'Other', putsChargeOn: true, charges: [its('theft')] });
    expect(typeChange(report(), one, asked).addCharge).toEqual({ id: 'theft', name: 'Charge theft' });
    const two = theft({ kind: 'Other', charges: [its('theft'), its('felony')] });
    expect(typeChange(report(), two, asked).addCharge).toBeUndefined();
  });
  it('leaves off the charge the officer took off, under every type that puts it on', () => {
    const now = theft({ putsChargeOn: true, charges: [its('theft')] });
    const none = report({ charges: [], filledChargeIds: [] });
    const say = { ...asked, kindOfTheft: 'Shoplifting', force: 'no' } as const;
    // The report's own type, chosen again to correct the kind, and another that puts the same charge on.
    expect(typeChange(none, now, say, now).addCharge).toBeUndefined();
    expect(typeChange(none, { ...now, kind: 'Other' }, asked, now).addCharge).toBeUndefined();
    // Not taken off: the type it has puts on another one, or offers this one in a list, or says no more than its pattern.
    const goesOn = { id: 'theft', name: 'Charge theft' };
    expect(typeChange(none, now, say, { ...now, charges: [its('burglary')] }).addCharge).toEqual(goesOn);
    expect(typeChange(none, now, say, theft({ charges: [its('theft'), its('felony')] })).addCharge).toEqual(goesOn);
    expect(typeChange(none, now, say, { pattern: 'Theft' }).addCharge).toEqual(goesOn);
  });
  it('fills in no offense with force, which is a robbery, and none before the kind is known', () => {
    const robbery = typeChange(report(), theft({ kind: 'PurseSnatched' }), { ...asked, force: 'yes' });
    expect([robbery.addCodes, robbery.why]).toEqual([[], 'force']);
    expect(robbery.removeOffenses.map((o) => o.code)).toEqual(['23F']);
    expect(typeChange(report(), theft(), asked)).toMatchObject({ addCodes: [], why: 'kind' });
  });
  it('is the kind of assault the officer says, and says which items are left with no offense that takes them', () => {
    const to = theft({ pattern: 'Assault' });
    const hit = { ...asked, whatTheyDid: 'HitPushedOrGrabbed', force: 'yes' } as const;
    const change = typeChange(report(), to, hit);
    expect(change).toMatchObject({ addCodes: ['13B'], why: undefined, itemsWithNoOffense: true });
    expect(change.removeOffenses.map((o) => o.code)).toEqual(['23F']);
    expect(typeChange(report(), to, asked)).toMatchObject({ addCodes: [], why: 'kind' });
    expect(typeChange(report(), theft({ pattern: 'Assault', kind: 'Threat' }), asked).addCodes).toEqual(['13C']);
    // None taken, or a theft the officer changed and that stays: nothing is left behind.
    expect(typeChange(report({ property: { segments: [] } }), to, hit).itemsWithNoOffense).toBe(false);
    expect(typeChange(report({ filledAnswers: { answers: [] } }), to, hit).itemsWithNoOffense).toBe(false);
    expect(typeChange(report(), theft({ kind: 'Other' }), asked).itemsWithNoOffense).toBe(false);
  });
  it('is 220 on a burglary and 290 on vandalism, and says which items are left with no offense that takes them', () => {
    const burglary = typeChange(report(), theft({ pattern: 'Burglary' }), asked);
    expect(burglary).toMatchObject({ addCodes: ['220'], why: undefined, itemsWithNoOffense: false });
    // A truck taken in a burglary goes with no theft, but with a vehicle theft somebody added.
    const truck = { property: { segments: [{ lossType: '7', descriptions: [{ code: '37' }] }] } };
    const other = theft({ kind: 'Other' });
    expect(typeChange(report(truck), other, asked).itemsOfAnotherKind).toBe(true);
    expect(typeChange(report(truck), theft({ pattern: 'Burglary' }), asked).itemsOfAnotherKind).toBe(false);
    const added = { ...truck, offenses: [offense('o9', '240')], filledAnswers: { answers: [] } };
    expect(typeChange(report(added), other, asked).itemsOfAnotherKind).toBe(false);
    const vandalism = theft({ pattern: 'Vandalism' });
    expect(typeChange(report(), vandalism, asked)).toMatchObject({
      addCodes: ['290'],
      itemsWithNoOffense: true,
      damageWithNoOffense: false,
    });
    const damaged = report({
      offenses: [offense('o1', '290')],
      property: { segments: [{ lossType: '4', descriptions: [{ code: '03' }] }] },
    });
    const to = (pattern: string) => typeChange(damaged, theft({ pattern }), asked).damageWithNoOffense;
    expect([to('Burglary'), to('Assault'), to('Vandalism')]).toEqual([true, true, false]);
    // Vandalism the officer added or changed stays, and takes them.
    const kept = { ...damaged, filledAnswers: { answers: [] } } as unknown as IncidentNibrs;
    expect(typeChange(kept, theft({ pattern: 'Burglary' }), asked).damageWithNoOffense).toBe(false);
    // Force answered before makes a theft a robbery, and vandalism asks nothing of it.
    expect(typeChange(report(), theft({ kind: 'Other' }), { ...asked, force: 'yes' }).why).toBe('force');
    expect(typeChange(report(), vandalism, { ...asked, force: 'yes' })).toMatchObject({ robberyBeside: false });
    expect(typeChange(report(), vandalism, { ...asked, force: 'yes' }).why).toBeUndefined();
  });
  it('files a burglary where force was answered Yes, and asks for the robbery beside it until there is one', () => {
    const burglary = theft({ pattern: 'Burglary' });
    const forced = { ...asked, force: 'yes' } as const;
    expect(typeChange(report(), burglary, forced)).toMatchObject({ addCodes: ['220'], robberyBeside: true });
    expect(typeChange(report(), burglary, forced).why).toBeUndefined();
    expect(typeChange(report(), burglary, asked).robberyBeside).toBe(false);
    const robbed = report({ offenses: [offense('o1', '23F'), offense('o2', '120')] });
    expect(typeChange(robbed, burglary, forced).robberyBeside).toBe(false);
  });
  it('is 240 on a stolen vehicle, or 23H where the stolen item is a trailer, and knows an item of another kind', () => {
    const to = theft({ pattern: 'StolenVehicle' });
    const items = (...codes: string[]) =>
      report({ property: { segments: [{ lossType: '7', descriptions: codes.map((code) => ({ code })) }] } } as never);
    expect(typeChange(items('03'), to, asked)).toMatchObject({ addCodes: ['240'], itemsOfAnotherKind: false });
    expect(typeChange(items('78'), to, asked)).toMatchObject({ addCodes: ['23H'], itemsOfAnotherKind: false });
    expect(typeChange(items('78', '37'), to, asked)).toMatchObject({ addCodes: ['240'] });
    // A laptop is no vehicle: nobody has said what kind it was, and the item needs an offense of its own.
    expect(typeChange(items('07'), to, asked)).toMatchObject({ addCodes: ['240'], itemsOfAnotherKind: true });
    expect(typeChange(items(), to, asked)).toMatchObject({ addCodes: ['240'], itemsOfAnotherKind: false });
  });
  it('puts no motor vehicle’s charge on for a stolen trailer', () => {
    const use = { ...its('uumv'), nibrsCodes: ['240', '280'] };
    const to = theft({ pattern: 'StolenVehicle', putsChargeOn: true, charges: [use] });
    const items = (code: string) =>
      report({ property: { segments: [{ lossType: '7', descriptions: [{ code }] }] } } as never);
    expect(typeChange(items('03'), to, asked).addCharge?.id).toBe('uumv');
    expect(typeChange(items('78'), to, asked).addCharge).toBeUndefined();
  });
  it('fills in none on a stolen vehicle after permission or force, of an offender the report has', () => {
    const to = theft({ pattern: 'StolenVehicle' });
    const known = report({ offenders: [{ isUnknown: false }] } as never);
    expect(typeChange(known, to, { ...asked, hadPermission: 'yes' })).toMatchObject({
      addCodes: [],
      why: 'permission',
    });
    expect(typeChange(known, to, { ...asked, force: 'yes' })).toMatchObject({ addCodes: [], why: 'force' });
    // Of nobody known, the answer about permission is about nobody.
    expect(typeChange(report(), to, { ...asked, hadPermission: 'yes' }).addCodes).toEqual(['240']);
  });
  it('is the fraud’s own offense once its kind is said', () => {
    const fraud = theft({ pattern: 'Fraud' });
    expect(typeChange(report(), fraud, asked)).toMatchObject({ addCodes: [], why: 'kind' });
    expect(typeChange(report(), fraud, { ...asked, kindOfFraud: 'IdentityUsed' }).addCodes).toEqual(['26F']);
    expect(typeChange(report(), theft({ pattern: 'Fraud', kind: 'FalseStory' }), asked).addCodes).toEqual(['26A']);
    // What was stolen goes with it, a car among it.
    const truck = report({ property: { segments: [{ lossType: '7', descriptions: [{ code: '37' }] }] } });
    expect(typeChange(truck, fraud, asked).itemsOfAnotherKind).toBe(false);
  });
  it('fills in no offense where every charge left is of another one', () => {
    const only = { charges: [charge('mischief', '290')], filledChargeIds: [] };
    expect(typeChange(report(only), theft({ kind: 'Other' }), asked)).toMatchObject({ addCodes: [], why: 'charge' });
    const unknown = { charges: [charge('unknown')], filledChargeIds: [] };
    expect(typeChange(report(unknown), theft({ kind: 'Other' }), asked).addCodes).toEqual(['23H']);
  });
  it('is 23G, 23F or both on a vehicle burglary, by the stolen items', () => {
    const to = theft({ pattern: 'VehicleBurglary' });
    const from = (...items: string[]) =>
      report({
        offenses: [offense('o1', '23H')],
        property: { segments: [{ lossType: '7', descriptions: items.map((code) => ({ code })) }] },
      });
    expect(typeChange(from('38'), to, asked).addCodes).toEqual(['23G']);
    expect(typeChange(from('07', '38'), to, asked).addCodes).toEqual(['23F', '23G']);
    expect(typeChange(from(), to, asked).addCodes).toEqual(['23F']);
    // Recovered or seized is not taken.
    const seized = report({
      offenses: [],
      property: { segments: [{ lossType: '6', descriptions: [{ code: '38' }] }] },
    });
    expect(typeChange(seized, to, asked).addCodes).toEqual(['23F']);
  });
  it('leaves the offenses as they are between two types of a theft from a car, which know what was attached', () => {
    // A stereo is no vehicle part, and the officer said it was attached: 23G stands beside 23F, and nothing else says why.
    const nibrs = report({
      offenses: [offense('o1', '23F'), offense('o2', '23G')],
      filledAnswers: { answers: ['o1', 'o2'].map((entryId) => ({ answer: 'offense', entryId })) },
    });
    const other = theft({ id: 'v2', pattern: 'VehicleBurglary' });
    const change = typeChange(nibrs, other, asked, { pattern: 'VehicleBurglary' });
    expect([change.removeOffenses, change.addCodes]).toEqual([[], []]);
    expect(change.keptOffenses.map((o) => o.code)).toEqual(['23F', '23G']);
    // From a theft the items are all there is to go by.
    expect(typeChange(nibrs, other, asked, { pattern: 'Theft' }).removeOffenses.map((o) => o.code)).toEqual(['23G']);
  });

  describe('to and from drugs or a weapon', () => {
    const found = theft({ id: 'd1', name: 'Drugs or weapon found', pattern: 'DrugsOrWeapon' });
    const seized = (...codes: string[]) => ({
      segments: [{ lossType: '6', descriptions: codes.map((code) => ({ code })) }],
    });

    it('waits for what was found, and puts on the offense of each kind', () => {
      expect(typeChange(report(), found, asked).why).toBe('kind');
      const change = typeChange(report(), found, { ...asked, kindsFound: ['drug', 'weapon'] });
      expect([change.removeOffenses.map((o) => o.code), change.addCodes, change.why]).toEqual([
        ['23F'],
        ['35A', '520'],
        undefined,
      ]);
    });
    it('reads it from what is seized on the report until it is answered', () => {
      const nibrs = report({ property: seized('10', '11') });
      expect(typeChange(nibrs, found, asked).addCodes).toEqual(['35A', '35B']);
      const weapon = typeChange(nibrs, found, { ...asked, kindsFound: ['weapon'] });
      // What is seized stays on the report, so it is said that nothing takes it.
      expect([weapon.addCodes, weapon.seizedWithNoOffense]).toEqual([['520'], true]);
      const both = typeChange(nibrs, found, asked);
      expect(both.seizedWithNoOffense).toBe(false);
      expect(typeChange(nibrs, found, { ...asked, kindsFound: ['drug'] }).seizedWithNoOffense).toBe(true);
    });
    it('puts the type’s charge on only where it is of something found', () => {
      const possession = { ...found, putsChargeOn: true, charges: [{ ...its('poss'), nibrsCodes: ['35A'] }] };
      const to = (kindsFound: ('drug' | 'equipment' | 'weapon')[]) =>
        typeChange(report(), possession, { ...asked, kindsFound }).addCharge?.id;
      expect([to(['drug']), to(['weapon']), to(['drug', 'weapon'])]).toEqual(['poss', undefined, 'poss']);
    });
    it('says that seized drugs are left with no offense that takes them', () => {
      const nibrs = report({
        offenses: [offense('o1', '35A')],
        filledAnswers: { answers: [{ answer: 'offense', entryId: 'o1' }] },
        property: seized('10'),
      });
      const shop = theft({ kind: 'Shoplifting' });
      const change = typeChange(nibrs, shop, asked, { pattern: 'DrugsOrWeapon' });
      expect([change.removeOffenses.map((o) => o.code), change.seizedWithNoOffense]).toEqual([['35A'], true]);
      // Kept, as the officer's own, it still takes them.
      const own = { ...nibrs, filledAnswers: { answers: [] } } as unknown as IncidentNibrs;
      expect(typeChange(own, shop, asked, { pattern: 'DrugsOrWeapon' }).seizedWithNoOffense).toBe(false);
    });
  });

  it('takes the type’s offense off, and puts none on, for a report of no crime', () => {
    const change = typeChange(report(), theft({ pattern: 'Information' }), asked);
    expect(change.removeOffenses.map((o) => o.code)).toEqual(['23F']);
    expect([change.addCodes, change.why]).toEqual([[], undefined]);
  });
});

describe('changedLines', () => {
  const result = (over: Partial<TypeChangeResult> = {}): TypeChangeResult => ({
    incidentId: 'i1',
    version: 'v2',
    entryType: { id: 't1', name: 'Theft', pattern: 'Theft' },
    removedOffenseIds: ['o1'],
    keptOffenseIds: [],
    addedOffenses: [{ id: 'o9', offenseCode: '23C' }],
    alreadyReportedOffenseCodes: [],
    removedChargeIds: ['burglary'],
    keptChargeIds: [],
    addedChargeIds: [],
    alreadyLinkedChargeIds: [],
    answersLeftBehind: [],
    ...over,
  });
  it('says what the server did, and names the officer’s answers that were left behind', () => {
    const lines = changedLines(
      result({ answersLeftBehind: [{ offenseId: 'o1', offenseCode: '23F', elements: ['8A', '9', '24'] }] }),
      report(),
      theft(),
    );
    expect(lines).toEqual([
      'Taken off: 23F and Charge burglary.',
      'Put on: 23C.',
      'Your answers that went with 23F, and are on no other offense: bias, the kind of place and which victims it is connected to.',
      'Check 23C in the NIBRS part: what was filled in on the old offense is asked again there.',
    ]);
  });
  it('says what stayed though it was asked to go, and nothing of what did not happen', () => {
    const lines = changedLines(
      result({ removedOffenseIds: [], keptOffenseIds: ['o1'], removedChargeIds: [], addedOffenses: [] }),
      report(),
      theft(),
    );
    expect(lines).toEqual(['Kept, since somebody changed it meanwhile: 23F.']);
  });
  it('speaks of no old offense where none came off', () => {
    const lines = changedLines(result({ removedOffenseIds: [], removedChargeIds: [] }), report(), theft());
    expect(lines).toEqual(['Put on: 23C.', 'Check 23C in the NIBRS part: what else it needs is asked there.']);
  });
});
