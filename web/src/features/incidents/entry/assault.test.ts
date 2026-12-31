import { describe, expect, it } from 'vitest';
import {
  fromFullList,
  injuriesAsked,
  joinedAssault,
  kindsOfAssault,
  mostInjuries,
  mostWeapons,
  noAssaultAnswers,
  notAskedOf,
  pairKey,
  waysKnown,
  weaponsAsked,
  withCode,
  type AssaultAnswers,
} from './assault';
import {
  answersAfterChange,
  asksForce,
  crimeState,
  fillTable,
  noCrimeAnswers,
  openQuestions,
  whyNoOffense,
  type CrimeAnswers,
  type FillContext,
} from './fills';

const ctx: FillContext = {
  placePremiseType: undefined,
  reportsCargoTheft: true,
  victimRefs: ['v1'],
  suspectRefs: ['s1'],
};
const page = (with_: Partial<CrimeAnswers> = {}): CrimeAnswers => ({
  ...noCrimeAnswers,
  whatTheyDid: 'HitPushedOrGrabbed',
  whoDidIt: 'known',
  ...with_,
});
const assault = (with_: Partial<CrimeAnswers> = {}, over: Partial<FillContext> = {}) =>
  crimeState('Assault', page(with_), { ...ctx, ...over });
const said = (state: ReturnType<typeof assault>) =>
  state.filled.map((f) => `${f.rule} ${f.answer}${f.ref ? `@${f.ref}` : ''}=${f.value} ${f.kind}`);

describe('what an assault’s page fills in', () => {
  it.each(kindsOfAssault)('is $offense for $id, completed, from the answer or from the type', ({ id, offense }) => {
    const ref = `offense-${offense}`;
    const answered = assault({ whatTheyDid: id });
    expect(answered.offenses.map((o) => [o.offenseCode, o.details.attemptedCompleted, o.propertyLoss])).toEqual([
      [offense, 'C', null],
    ]);
    expect(said(answered)).toEqual([
      `assault-kind offense@${ref}=${offense} FromEntries`,
      `assault-completed 7@${ref}=C FromType`,
      `victim-assault 24@victim-v1=${offense} FromEntries`,
      'victim-type 25@victim-v1=I FromEntries',
    ]);
    // The type's own kind comes first, whatever was answered before the type was changed.
    expect(said(assault({ whatTheyDid: 'Threat' }, { typeKind: id }))[0]).toBe(
      `assault-type offense@${ref}=${offense} FromType`,
    );
  });

  it('fills in nothing before what they did is known, and asks for it before it is submitted', () => {
    expect(assault({ whatTheyDid: '' })).toMatchObject({ offenses: [], victims: [], filled: [] });
    expect(whyNoOffense('Assault', page({ whatTheyDid: '' }), ctx)).toBe('kind');
    expect(openQuestions('Assault', page({ whatTheyDid: '' }), ctx)).toEqual([{ ask: 'kind' }]);
    expect(openQuestions('Assault', page(), ctx)).toEqual([{ ask: 'bias', offenseCode: '13B' }]);
  });

  it('never works the class out from a weapon or an injury', () => {
    const worst = assault({ weapons: ['20'], injuries: { v1: ['L'] } });
    expect(worst.offenses.map((o) => o.offenseCode)).toEqual(['13B']);
  });

  it('follows the weapon and each victim’s injuries, several codes in one value', () => {
    const state = assault(
      { weapons: ['40', '85'], injuries: { v1: ['M', 'U'], v2: ['N'] } },
      { victimRefs: ['v1', 'v2'] },
    );
    expect(state.offenses[0]?.details.weapons).toEqual([
      { code: '40', automatic: false },
      { code: '85', automatic: false },
    ]);
    expect(state.victims.map((v) => v.details?.injuries)).toEqual([['M', 'U'], ['N']]);
    expect(said(state)).toEqual(
      expect.arrayContaining([
        'weapon 13@offense-13B=40,85 FromEntries',
        'injury 33@victim-v1=M,U FromEntries',
        'injury 33@victim-v2=N FromEntries',
      ]),
    );
  });

  it('files a weapon from the state’s full list as the officer’s own, with every other one chosen', () => {
    const state = assault({ weapons: ['40'], otherWeapon: '65' });
    expect(state.offenses[0]?.details.weapons?.map((w) => w.code)).toEqual(['40', '65']);
    expect(state.filled.map((f) => f.answer)).not.toContain('13');
  });

  it('takes no weapon and no injury on a threat, and keeps them for the way back', () => {
    const state = assault({ whatTheyDid: 'Threat', weapons: ['40'], injuries: { v1: ['M'] } });
    expect(state.offenses[0]?.details.weapons).toBeUndefined();
    expect(state.victims[0]?.details?.injuries).toEqual([]);
    expect(state.filled.map((f) => f.answer)).not.toEqual(expect.arrayContaining(['13']));
    expect(state.filled.map((f) => f.answer)).not.toEqual(expect.arrayContaining(['33']));
  });

  it('files the circumstances of an aggravated assault as the officer’s own, and of no other', () => {
    const circumstances = { v1: ['01', '08'] };
    const aggravated = assault({ whatTheyDid: 'ChokedOrSeriousRisk', circumstances });
    expect(aggravated.victims[0]?.details?.circumstances).toEqual(['01', '08']);
    expect(aggravated.filled.map((f) => f.answer)).not.toContain('31');
    expect(assault({ circumstances }).victims[0]?.details?.circumstances).toEqual([]);
  });

  it('names no organization as a victim, and asks nothing of one', () => {
    const shop = { victimRefs: ['v1', 'shop'], organizationRefs: ['shop'] };
    const state = assault({ victimTypes: { shop: 'B' } }, shop);
    expect(state.victims.map((v) => v.personRef)).toEqual(['v1']);
    expect(openQuestions('Assault', page(), { ...ctx, ...shop })).toEqual([{ ask: 'bias', offenseCode: '13B' }]);
  });

  it('takes nothing from what a theft’s page was told: no loss, no attempt, no robbery and no cargo answer', () => {
    const state = assault({
      force: 'yes',
      anythingTaken: 'no',
      own: { attempted: 'A', cargoTheft: true },
      kindOfTheft: 'Shoplifting',
    });
    expect(state.offenses[0]).toMatchObject({ propertyLoss: null, details: { attemptedCompleted: 'C' } });
    expect(state.cargoTheft).toBeNull();
    expect(state.filled.map((f) => f.answer)).not.toContain('14');
    expect(asksForce('Assault', ['13B'], 'yes')).toBe(false);
  });
});

describe('how the victim knows them', () => {
  const two = { victimRefs: ['v1', 'v2'], suspectRefs: ['s1', 's2'] };

  it('is each suspect’s number and what the victim is to them, in the order the suspects are sent', () => {
    const known = { [pairKey('v1', 's1')]: 'SE', [pairKey('v1', 's2')]: 'FR', [pairKey('v2', 's2')]: 'ST' };
    const state = assault({ known }, two);
    expect(state.offenders.map((o) => o.ref)).toEqual(['offender-s1', 'offender-s2']);
    expect(state.victims.map((v) => v.relationships)).toEqual([
      [
        { offenderRef: 'offender-s1', code: 'SE' },
        { offenderRef: 'offender-s2', code: 'FR' },
      ],
      [{ offenderRef: 'offender-s2', code: 'ST' }],
    ]);
    expect(said(state)).toEqual(
      expect.arrayContaining([
        'relationship 35@victim-v1=01SE,02FR FromEntries',
        'relationship 35@victim-v2=02ST FromEntries',
      ]),
    );
  });

  it('is the officer’s own once one of them comes from the full list, and nothing while none was chosen there', () => {
    const known = { [pairKey('v1', 's1')]: 'SE', [pairKey('v1', 's2')]: fromFullList };
    const waiting = assault({ known }, two);
    expect(waiting.victims[0]?.relationships).toEqual([{ offenderRef: 'offender-s1', code: 'SE' }]);
    const chosen = assault({ known, knownOther: { [pairKey('v1', 's2')]: 'GP' } }, two);
    expect(chosen.victims[0]?.relationships?.map((r) => r?.code)).toEqual(['SE', 'GP']);
    expect(chosen.filled.map((f) => f.answer)).not.toContain('35');
  });

  it('is nothing where nobody was seen, and nothing of somebody to themselves', () => {
    const known = { [pairKey('v1', 's1')]: 'SE', [pairKey('v1', 'v1')]: 'FR' };
    const nobody = assault({ known, whoDidIt: 'nobody' });
    expect([nobody.victims[0]?.relationships, nobody.unknownOffender]).toEqual([[], true]);
    expect(assault({ known }, { suspectRefs: ['v1'] }).victims[0]?.relationships).toEqual([]);
  });

  it('goes with an entry that went into another one, unless that has its own answer', () => {
    const a: AssaultAnswers = {
      ...noAssaultAnswers,
      known: { [pairKey('v2', 's1')]: 'SE', [pairKey('v3', 's1')]: 'FR', [pairKey('v4', 's1')]: 'ST' },
      injuries: { v2: ['M'] },
    };
    const joined = joinedAssault(a, [{ ref: 'v1', joined: ['v2'] }, { ref: 'v3', joined: ['v4'] }, { ref: 's1' }]);
    expect(joined.known[pairKey('v1', 's1')]).toBe('SE');
    expect(joined.known[pairKey('v3', 's1')]).toBe('FR');
    expect(joined.injuries.v1).toEqual(['M']);
    expect(joinedAssault(a, [{ ref: 'v1' }])).toBe(a);
    // An answer taken back is none: it does not hold the other entry's out.
    const back = { ...a, known: { ...a.known, [pairKey('v1', 's1')]: '' }, injuries: { ...a.injuries, v1: [] } };
    const over = joinedAssault(back, [{ ref: 'v1', joined: ['v2'] }]);
    expect([over.known[pairKey('v1', 's1')], over.injuries.v1]).toEqual(['SE', ['M']]);
    // Each answer moves once: what is taken off the entry it went into stays off at the next save.
    const people = [{ ref: 'v1', joined: ['v2'] }];
    const once = joinedAssault(a, people);
    const off = {
      ...once,
      known: { ...once.known, [pairKey('v1', 's1')]: '' },
      injuries: { ...once.injuries, v1: [] },
    };
    const again = joinedAssault(off, people);
    expect([again.known[pairKey('v1', 's1')], again.injuries.v1]).toEqual(['', []]);
  });
});

describe('what an assault does not ask of what was answered', () => {
  const a: AssaultAnswers = {
    ...noAssaultAnswers,
    injuries: { v1: ['M'], v2: [] },
    otherWeapon: '50',
    circumstances: { v1: ['01'] },
  };
  it('is the injury and the weapon on a threat, and what led to it on all but an aggravated assault', () => {
    expect(notAskedOf(a, ['13A'], ['v1'])).toEqual([]);
    expect(notAskedOf(a, ['13B'], ['v1'])).toEqual(['what led to it']);
    expect(notAskedOf(a, ['13C'], ['v1'])).toEqual([
      'whether somebody was hurt',
      'the weapon or force',
      'what led to it',
    ]);
  });
  it('is nothing of somebody no longer on the page, and nothing that was not answered', () => {
    expect(notAskedOf({ ...a, otherWeapon: '' }, ['13C'], ['v2', 'v3'])).toEqual([]);
    expect(notAskedOf(noAssaultAnswers, ['13C'], ['v1'])).toEqual([]);
  });
});

describe('the page’s plain choices', () => {
  it('are the rows of the fill table, each code once', () => {
    const values = (id: string) => fillTable.find((r) => r.id === id)?.values;
    expect(values('weapon')).toEqual(weaponsAsked.map((c) => c.code));
    expect(values('injury')).toEqual(injuriesAsked.map((c) => c.code));
    expect(values('relationship')).toEqual(waysKnown.map((c) => c.code));
    expect(fillTable.map((r) => r.answer)).not.toContain('31');
  });

  it('let "None" stand alone, and take no more than the state report does', () => {
    expect(withCode(['40', '85'], '99', true, mostWeapons)).toEqual(['99']);
    expect(withCode(['99'], '40', true, mostWeapons)).toEqual(['40']);
    expect(withCode(['N'], 'M', true, mostInjuries)).toEqual(['M']);
    expect(withCode(['40', '85', '20'], '30', true, mostWeapons)).toEqual(['40', '85', '20']);
    expect(withCode(['40', '85'], '40', false, mostWeapons)).toEqual(['85']);
  });
});

describe('"Change type" to and from an assault', () => {
  const no = { answer: 'no' as const, kinds: [] };
  it('takes the bias answer along, and brings it back', () => {
    const theft = page({ bias: { theft: no } });
    const changed = answersAfterChange(theft, 'Assault');
    expect(changed.bias).toEqual({ assault: no });
    expect(answersAfterChange(changed, 'Theft').bias).toEqual({ theft: no });
    expect(answersAfterChange(changed, 'VehicleBurglary').bias).toEqual({ '23F': no });
    expect(answersAfterChange(page({ bias: { '23F': no } }), 'Assault').bias).toEqual({ assault: no });
  });
  it('keeps one bias answer whatever they did', () => {
    const answered = page({ bias: { assault: no }, whatTheyDid: 'Threat' });
    expect(openQuestions('Assault', answered, ctx)).toEqual([]);
    expect(openQuestions('Assault', { ...answered, whatTheyDid: 'WeaponOrSeriousInjury' }, ctx)).toEqual([]);
  });
});
