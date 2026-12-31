import { describe, expect, it } from 'vitest';
import {
  answersAfterChange,
  attachedAhead,
  cargoAsked,
  chargeIsOutside,
  fillTable,
  filledLocationType,
  holdsCrime,
  itemGoesWith,
  kindsOfPlace,
  kindsOfTheft,
  noCrimeAnswers,
  openQuestions,
  placesOffered,
  vehicleBurglaryOffenses,
  crimeState,
  asksForce,
  whyNoOffense,
  type FillContext,
  type StagedItem,
  type CrimeAnswers,
} from './fills';

const laptop: StagedItem = {
  ref: 'i1',
  descriptionCode: '07',
  descriptionLabel: 'Computer Hardware/Software',
  make: 'Dell',
  model: 'Latitude',
  color: 'Black',
  value: '900',
  attached: false,
};
const converter: StagedItem = {
  ...laptop,
  ref: 'i2',
  descriptionCode: '38',
  make: '',
  model: '',
  color: '',
  attached: true,
};

const ctx: FillContext = { placePremiseType: undefined, reportsCargoTheft: true, victimRefs: ['p1'], suspectRefs: [] };
const page = (with_: Partial<CrimeAnswers> = {}): CrimeAnswers => ({
  ...noCrimeAnswers,
  ...with_,
});
const filledOf = (a: CrimeAnswers, c: FillContext = ctx) =>
  crimeState('VehicleBurglary', a, c).filled.map(
    (f) => `${f.rule} ${f.answer}${f.ref ? `@${f.ref}` : ''}=${f.value} ${f.kind}`,
  );

describe('the fill table', () => {
  it('has one row per rule, each with an answer, a kind and its values', () => {
    expect(new Set(fillTable.map((r) => r.id)).size).toBe(fillTable.length);
    expect(fillTable.map((r) => r.answer)).not.toContain('8A');
    for (const row of fillTable) expect(row.values.length).toBeGreaterThan(0);
  });
});

describe('the offenses of a vehicle burglary', () => {
  it('is a theft from a motor vehicle while nothing is listed (offense-type)', () => {
    expect(vehicleBurglaryOffenses(page())).toEqual(['23F']);
    expect(filledOf(page())).toContain('offense-type offense@offense-23F=23F FromType');
  });
  it('follows the items: 23F for what was not attached (offense-items)', () => {
    const a = page({ anythingTaken: 'yes', items: [laptop] });
    expect(vehicleBurglaryOffenses(a)).toEqual(['23F']);
    expect(filledOf(a)).toContain('offense-items offense@offense-23F=23F FromEntries');
  });
  it('is 23G for what was attached, and both when both kinds were taken', () => {
    expect(vehicleBurglaryOffenses(page({ anythingTaken: 'yes', items: [converter] }))).toEqual(['23G']);
    expect(vehicleBurglaryOffenses(page({ anythingTaken: 'yes', items: [laptop, converter] }))).toEqual(['23F', '23G']);
  });
  it('never files a burglary or a vandalism for the broken window', () => {
    const state = crimeState('VehicleBurglary', page({ anythingTaken: 'yes', items: [laptop, converter] }), ctx);
    expect(state.offenses.map((o) => o.offenseCode)).not.toContain('220');
    expect(state.offenses.map((o) => o.offenseCode)).not.toContain('290');
  });
  it('answers "attached" ahead as Yes only for vehicle parts', () => {
    expect(attachedAhead('38')).toBe(true);
    expect(attachedAhead('07')).toBe(false);
  });
  it('leaves the items out once the answer is "nothing taken"', () => {
    expect(vehicleBurglaryOffenses(page({ anythingTaken: 'no', items: [converter] }))).toEqual(['23F']);
  });
});

describe('attempted or completed (7) and the loss (14)', () => {
  it('is completed when something was taken (attempted)', () => {
    const a = page({ anythingTaken: 'yes', items: [laptop] });
    expect(filledOf(a)).toContain('attempted 7@offense-23F=C FromEntries');
    expect(crimeState('VehicleBurglary', a, ctx).offenses[0]?.propertyLoss).toBeNull();
  });
  it('fills in no loss None beside another answer than attempted the officer chose (error 081)', () => {
    const nothing = (own: CrimeAnswers['own']) =>
      crimeState('VehicleBurglary', page({ anythingTaken: 'no', own }), ctx);
    for (const attempted of ['C', 'U']) {
      const state = nothing({ attempted });
      expect(state.offenses[0]).toMatchObject({ details: { attemptedCompleted: attempted }, propertyLoss: null });
      expect(state.filled.some((f) => f.answer === '14')).toBe(false);
    }
    expect(nothing({ attempted: 'A' }).offenses[0]?.propertyLoss).toBe('1');
  });
  it('is attempted with loss None when nothing was taken (nothing-taken)', () => {
    const a = page({ anythingTaken: 'no' });
    expect(filledOf(a)).toEqual(
      expect.arrayContaining(['attempted 7@offense-23F=A FromEntries', 'nothing-taken 14@offense-23F=1 FromEntries']),
    );
    const offense = crimeState('VehicleBurglary', a, ctx).offenses[0];
    expect(offense?.details.attemptedCompleted).toBe('A');
    expect(offense?.propertyLoss).toBe('1');
  });
  it('is not filled in before the question is answered', () => {
    expect(filledOf(page()).some((f) => f.startsWith('attempted') || f.startsWith('nothing-taken'))).toBe(false);
    expect(crimeState('VehicleBurglary', page(), ctx).offenses[0]?.details.attemptedCompleted).toBeNull();
  });
});

describe('the location type (9)', () => {
  it.each(kindsOfPlace.filter((k) => k.locationType && k.id !== 'online'))(
    'is $locationType for "$label" (place)',
    (kind) => {
      const a = page({ kindOfPlace: kind.id });
      expect(filledLocationType(a, ctx, ['23F'])).toBe(kind.locationType);
      const rule = ['07', '08', '12', '24'].includes(kind.locationType ?? '')
        ? 'place-store'
        : ['05', '14', '19'].includes(kind.locationType ?? '')
          ? 'place-building'
          : 'place';
      expect(filledOf(a)).toContain(`${rule} 9@offense-23F=${kind.locationType} FromEntries`);
    },
  );
  it('is the place’s own premise type before the page’s question', () => {
    expect(filledLocationType(page({ kindOfPlace: 'street' }), { placePremiseType: '05' }, ['23F'])).toBe('05');
  });
  it.each(['', '14', '25'])(
    'is the officer’s own with "Other" and "%s" from the full list: never filled in',
    (code) => {
      const a = page({ kindOfPlace: 'other', otherLocationType: code });
      expect(filledLocationType(a, ctx, ['23F'])).toBeUndefined();
      expect(crimeState('VehicleBurglary', a, ctx).offenses[0]?.details.locationType).toBe(code || null);
      expect(crimeState('VehicleBurglary', a, ctx).filled.map((f) => f.answer)).not.toContain('9');
      // The place's own kind still goes first, and that is filled in.
      expect(filledOf(a, { ...ctx, placePremiseType: '05' })).toContain('place-building 9@offense-23F=05 FromEntries');
    },
  );
});

describe('the victim (24, 25)', () => {
  it('connects every victim to every offense, as an individual (victim-offenses, victim-type)', () => {
    const a = page({ anythingTaken: 'yes', items: [laptop, converter] });
    const state = crimeState('VehicleBurglary', a, { ...ctx, victimRefs: ['p1', 'p2'] });
    expect(state.victims).toEqual([
      { ref: 'victim-p1', personRef: 'p1', details: { victimType: 'I', offenseCodes: ['23F', '23G'] } },
      { ref: 'victim-p2', personRef: 'p2', details: { victimType: 'I', offenseCodes: ['23F', '23G'] } },
    ]);
    expect(filledOf(a)).toEqual(
      expect.arrayContaining([
        'victim-offenses 24@victim-p1=23F,23G FromEntries',
        'victim-type 25@victim-p1=I FromEntries',
      ]),
    );
  });
  it.each(['26', '27', '28'])('never lists age, sex or race (%s)', (answer) => {
    expect(crimeState('VehicleBurglary', page(), ctx).victims).toHaveLength(1);
    expect(crimeState('VehicleBurglary', page(), ctx).filled.map((f) => f.answer)).not.toContain(answer);
  });
});

describe('the offender (36) and "suspected of using" (8)', () => {
  it('files the unknown offender and the usual answer only on "Nobody saw anyone" (nobody-seen, not-using)', () => {
    const a = page({ whoDidIt: 'nobody' });
    const state = crimeState('VehicleBurglary', a, ctx);
    expect(state.unknownOffender).toBe(true);
    expect(state.offenders).toEqual([]);
    expect(state.offenses[0]?.details.offenderSuspectedOfUsing).toEqual(['N']);
    expect(filledOf(a)).toEqual(
      expect.arrayContaining(['nobody-seen 36=00 FromEntries', 'not-using 8@offense-23F=N Usual']),
    );
  });
  it.each(['known', 'seen', ''] as const)('asks, and fills in nothing, on "%s"', (whoDidIt) => {
    const a = page({ whoDidIt, own: { suspectedOfUsing: ['A'] } });
    const state = crimeState('VehicleBurglary', a, { ...ctx, suspectRefs: ['p9'] });
    expect(state.unknownOffender).toBe(false);
    expect(state.offenders).toEqual([{ ref: 'offender-p9', personRef: 'p9', details: {} }]);
    expect(state.offenses[0]?.details.offenderSuspectedOfUsing).toEqual(['A']);
    expect(state.filled.map((f) => f.answer)).not.toEqual(expect.arrayContaining(['8']));
    expect(state.filled.map((f) => f.answer)).not.toEqual(expect.arrayContaining(['36']));
  });
  it.each(['known', 'seen', 'nobody', ''] as const)(
    'keeps the officer’s answer to it on "%s", whichever it was given on',
    (whoDidIt) => {
      const state = crimeState('VehicleBurglary', page({ whoDidIt, own: { suspectedOfUsing: ['A'] } }), ctx);
      expect(state.offenses[0]?.details.offenderSuspectedOfUsing).toEqual(['A']);
      expect(state.filled.map((f) => f.answer)).not.toContain('8');
    },
  );
  it('never sends a suspect beside the unknown offender', () => {
    expect(
      crimeState('VehicleBurglary', page({ whoDidIt: 'nobody' }), { ...ctx, suspectRefs: ['p9'] }).offenders,
    ).toEqual([]);
  });
});

describe('cargo theft (2A)', () => {
  it('is "not a cargo theft" where the agency reports it and an offense asks it (not-cargo)', () => {
    expect(crimeState('VehicleBurglary', page(), ctx).cargoTheft).toBe(false);
    expect(filledOf(page())).toContain('not-cargo 2A=N Usual');
  });
  it('is not filled in where the agency does not report cargo theft', () => {
    const state = crimeState('VehicleBurglary', page(), { ...ctx, reportsCargoTheft: false });
    expect(state.cargoTheft).toBeNull();
    expect(state.filled.map((f) => f.answer)).not.toContain('2A');
  });
  it('goes with the last offense that asks it, the officer’s own answer too', () => {
    const partsOnly = page({ anythingTaken: 'yes', items: [converter] });
    expect(cargoAsked(['23G'], ctx)).toBe(false);
    expect(crimeState('VehicleBurglary', partsOnly, ctx).cargoTheft).toBeNull();
    expect(crimeState('VehicleBurglary', { ...partsOnly, own: { cargoTheft: true } }, ctx).cargoTheft).toBeNull();
    expect(filledOf(partsOnly).some((f) => f.startsWith('not-cargo'))).toBe(false);
  });
});

describe('an answer the officer chose', () => {
  it('is sent as theirs and leaves the list', () => {
    const a = page({
      anythingTaken: 'yes',
      items: [laptop],
      kindOfPlace: 'street',
      whoDidIt: 'nobody',
      own: { attempted: 'A', locationType: '18', cargoTheft: true, suspectedOfUsing: ['D'] },
    });
    const state = crimeState('VehicleBurglary', a, ctx);
    expect(state.offenses[0]?.details).toMatchObject({
      attemptedCompleted: 'A',
      locationType: '18',
      offenderSuspectedOfUsing: ['D'],
    });
    expect(state.cargoTheft).toBe(true);
    expect(state.filled.map((f) => f.answer).sort()).toEqual(['24', '25', '36', 'offense']);
  });
  it('stays off the list when changed back to what the page would fill in: values are never compared', () => {
    const a = page({
      anythingTaken: 'yes',
      items: [laptop],
      kindOfPlace: 'street',
      own: { attempted: 'C', locationType: '13' },
    });
    const answers = crimeState('VehicleBurglary', a, ctx).filled.map((f) => f.answer);
    expect(answers).not.toContain('7');
    expect(answers).not.toContain('9');
  });
});

describe('a charge of another offense (E3)', () => {
  it('is one whose known codes hold none of this page’s, as the server says it', () => {
    expect(chargeIsOutside({ ucrCode: '290' }, 'VehicleBurglary')).toBe(true);
    expect(chargeIsOutside({ ucrCode: '290', nibrsCandidateCodes: '220,240' }, 'VehicleBurglary')).toBe(true);
    expect(chargeIsOutside({ ucrCode: '', nibrsCandidateCodes: '23F,23H' }, 'VehicleBurglary')).toBe(false);
    expect(chargeIsOutside({ ucrCode: ' 23g ', nibrsCandidateCodes: null }, 'VehicleBurglary')).toBe(false);
    // Codes nobody knows warn of nothing.
    expect(chargeIsOutside({ ucrCode: '', nibrsCandidateCodes: null }, 'VehicleBurglary')).toBe(false);
  });
  it('alone on the page fills in no offense, nor what hangs on one; who did it stays answered', () => {
    const a = page({ anythingTaken: 'yes', items: [laptop], kindOfPlace: 'street', whoDidIt: 'nobody' });
    const state = crimeState('VehicleBurglary', a, { ...ctx, noOffense: true });
    expect(state).toEqual({
      offenses: [],
      victims: [],
      offenders: [],
      unknownOffender: true,
      cargoTheft: null,
      filled: [{ rule: 'nobody-seen', answer: '36', value: '00', kind: 'FromEntries' }],
    });
    expect(openQuestions('VehicleBurglary', a, { ...ctx, noOffense: true })).toEqual([]);
  });
});

describe('the kinds of item', () => {
  it('leave out motor vehicles and structures, which these offenses cannot have stolen (error 390)', () => {
    for (const code of ['03', '05', '24', '28', '37', '29', '35']) expect(itemGoesWith(code)).toBe(false);
    for (const code of ['07', '13', '20', '38', '77']) expect(itemGoesWith(code)).toBe(true);
  });
});

describe('bias (8A)', () => {
  it('is never filled in, and is sent only as answered', () => {
    const a = page({ bias: { '23F': { answer: 'no', kinds: [] } } });
    const state = crimeState('VehicleBurglary', a, ctx);
    expect(state.offenses[0]?.details.biasMotivations).toEqual(['88']);
    expect(state.filled.map((f) => f.answer)).not.toContain('8A');
    expect(crimeState('VehicleBurglary', page(), ctx).offenses[0]?.details.biasMotivations).toEqual([]);
    expect(
      crimeState('VehicleBurglary', page({ bias: { '23F': { answer: 'yes', kinds: ['12', '21'] } } }), ctx).offenses[0]
        ?.details.biasMotivations,
    ).toEqual(['12', '21']);
    expect(
      crimeState('VehicleBurglary', page({ bias: { '23F': { answer: 'unknown', kinds: [] } } }), ctx).offenses[0]
        ?.details.biasMotivations,
    ).toEqual(['99']);
  });
  it('is unanswered until each offense has an answer, and Yes has a kind', () => {
    const asked = (a: CrimeAnswers) =>
      openQuestions('VehicleBurglary', a, ctx).map((q) => (q.ask === 'bias' ? q.offenseCode : q.ask));
    const both = { anythingTaken: 'yes' as const, items: [laptop, converter] };
    expect(asked(page(both))).toEqual(['23F', '23G']);
    expect(asked(page({ ...both, bias: { '23F': { answer: 'no', kinds: [] } } }))).toEqual(['23G']);
    expect(asked(page({ bias: { '23F': { answer: 'yes', kinds: [] } } }))).toEqual(['23F']);
    expect(asked(page({ bias: { '23F': { answer: 'yes', kinds: ['12'] } } }))).toEqual([]);
  });
});

describe('a theft', () => {
  const theft = (with_: Partial<CrimeAnswers> = {}, more: Partial<FillContext> = {}) =>
    crimeState('Theft', page(with_), { ...ctx, ...more });
  const said = (state: ReturnType<typeof theft>) =>
    state.filled.map((f) => `${f.rule} ${f.answer}=${f.value} ${f.kind}`);

  it.each(kindsOfTheft)('is $offense for $id, from the type or from the answer', ({ id, offense }) => {
    const byType = theft({ force: 'no' }, { typeKind: id });
    expect(byType.offenses.map((o) => o.offenseCode)).toEqual([offense]);
    expect(said(byType)).toContain(`theft-type offense=${offense} FromType`);
    const byAnswer = theft({ kindOfTheft: id, force: 'no' });
    expect(byAnswer.offenses.map((o) => o.offenseCode)).toEqual([offense]);
    expect(said(byAnswer)).toContain(`theft-kind offense=${offense} FromEntries`);
  });

  it('goes by the kind the type chose ahead, whatever was answered before the type was changed', () => {
    const state = theft({ kindOfTheft: 'Other', force: 'no' }, { typeKind: 'FromPocket' });
    expect(state.offenses.map((o) => o.offenseCode)).toEqual(['23A']);
    expect(said(state)).toContain('theft-type offense=23A FromType');
  });

  it('is completed with what they got away with, and attempted with loss None with nothing', () => {
    const took = theft({ kindOfTheft: 'Other', anythingTaken: 'yes', items: [laptop] });
    expect(took.offenses[0]).toMatchObject({ details: { attemptedCompleted: 'C' }, propertyLoss: null });
    const nothing = theft({ kindOfTheft: 'Other', anythingTaken: 'no' });
    expect(nothing.offenses[0]).toMatchObject({ details: { attemptedCompleted: 'A' }, propertyLoss: '1' });
    expect(said(nothing)).toEqual(
      expect.arrayContaining(['attempted 7=A FromEntries', 'nothing-taken 14=1 FromEntries']),
    );
  });

  it('fills in nothing of an offense until its kind is known, and asks only that', () => {
    const state = theft({ anythingTaken: 'yes', items: [laptop], kindOfPlace: 'home', whoDidIt: 'nobody' });
    expect([state.offenses, state.victims, state.cargoTheft]).toEqual([[], [], null]);
    expect(said(state)).toEqual(['nobody-seen 36=00 FromEntries']);
    expect(whyNoOffense('Theft', page(), ctx)).toBe('kind');
    expect(openQuestions('Theft', page(), ctx)).toEqual([{ ask: 'kind' }]);
  });

  it.each(kindsOfTheft)(
    'asks about force beside a robbery alone, and files no theft with a Yes: $id',
    ({ id, offense }) => {
      const a = page({ kindOfTheft: id, bias: { theft: { answer: 'no', kinds: [] } } });
      const asks = ['23A', '23B', '23C'].includes(offense);
      expect(openQuestions('Theft', a, ctx)).toEqual(asks ? [{ ask: 'force' }] : []);
      const withForce = crimeState('Theft', { ...a, force: 'yes' }, ctx);
      // With force it is a robbery: the page files no theft, and never the robbery either. A Yes given before the kind was
      // corrected counts all the same, and its question stays in view.
      expect(withForce.offenses).toEqual([]);
      expect(whyNoOffense('Theft', { ...a, force: 'yes' }, ctx)).toBe('force');
      expect(asksForce('Theft', [offense], 'yes')).toBe(true);
      // Before it is answered, and with a No, the kind alone decides.
      expect(asksForce('Theft', [offense], '')).toBe(asks);
      expect(crimeState('Theft', { ...a, force: 'no' }, ctx).offenses.map((o) => o.offenseCode)).toEqual([offense]);
    },
  );

  it('files no theft from a car where force was answered with Yes before the type was changed', () => {
    const a = page({ anythingTaken: 'yes' });
    expect(crimeState('VehicleBurglary', { ...a, force: 'yes' }, ctx).offenses).toEqual([]);
    expect(crimeState('VehicleBurglary', { ...a, force: 'no' }, ctx).offenses.map((o) => o.offenseCode)).toEqual([
      '23F',
    ]);
    expect([asksForce('VehicleBurglary', ['23F'], ''), asksForce('VehicleBurglary', ['23F'], 'yes')]).toEqual([
      false,
      true,
    ]);
  });

  it.each([
    ['23C', 'Shoplifting'],
    ['23G', 'VehiclePart'],
    ['23A', 'FromPocket'],
  ] as const)('answers no cargo theft on %s, which does not ask it', (_, kindOfTheft) => {
    expect(theft({ kindOfTheft }).cargoTheft).toBeNull();
  });
  it.each(['FromBuilding', 'FromVehicle', 'Other'] as const)('is not a cargo theft from %s', (kindOfTheft) => {
    expect(said(theft({ kindOfTheft }))).toContain('not-cargo 2A=N Usual');
    // Not asked where the agency does not report it, and never listed once the officer answered, the same answer included.
    expect(theft({ kindOfTheft }, { reportsCargoTheft: false }).cargoTheft).toBeNull();
    const own = theft({ kindOfTheft, own: { cargoTheft: false } });
    expect(own.cargoTheft).toBe(false);
    expect(own.filled.some((f) => f.answer === '2A')).toBe(false);
  });

  it('files an individual, and an organization only as the officer said what it is', () => {
    const shop = { victimRefs: ['p1', 'shop'], organizationRefs: ['shop'] };
    const asked = theft({ kindOfTheft: 'Shoplifting', force: 'no' }, shop);
    expect(asked.victims.map((v) => [v.personRef, v.details?.victimType])).toEqual([['p1', 'I']]);
    expect(openQuestions('Theft', page({ kindOfTheft: 'Shoplifting', force: 'no' }), { ...ctx, ...shop })).toEqual([
      { ask: 'victimType', personRef: 'shop' },
      { ask: 'bias', offenseCode: '23C' },
    ]);
    const answered = theft({ kindOfTheft: 'Shoplifting', force: 'no', victimTypes: { shop: 'B' } }, shop);
    expect(answered.victims[1]?.details).toMatchObject({ victimType: 'B', offenseCodes: ['23C'] });
    expect(answered.filled.filter((f) => f.ref === 'victim-shop').map((f) => f.answer)).toEqual(['24']);
  });

  it('lists no answer the officer chose, also where it is the one the page would fill in', () => {
    const own = { attempted: 'C', locationType: '20', suspectedOfUsing: ['N'] };
    const state = theft({
      kindOfTheft: 'Other',
      anythingTaken: 'yes',
      items: [laptop],
      kindOfPlace: 'home',
      whoDidIt: 'nobody',
      own,
    });
    expect(state.offenses[0]?.details).toMatchObject({ attemptedCompleted: 'C', locationType: '20' });
    expect(state.filled.map((f) => f.answer).filter((answer) => ['7', '8', '9'].includes(answer))).toEqual([]);
  });

  it('offers the kinds of shop for a shoplifting, and keeps an answer given before among them', () => {
    const offered = (codes: string[], chosen: CrimeAnswers['kindOfPlace'] = '') =>
      placesOffered('Theft', codes, chosen).map((k) => k.id);
    expect(offered(['23C'])).toEqual(['departmentStore', 'grocery', 'convenienceStore', 'specialtyStore', 'other']);
    expect(offered(['23H'])).toEqual(['street', 'parkingLot', 'home', 'other']);
    expect(offered(['23C'], 'home')).toContain('home');
  });

  it('offers no kind of item that error 390 refuses from a shop or a pocket', () => {
    expect(itemGoesWith('01', ['23C'])).toBe(false);
    expect(itemGoesWith('01', ['23H'])).toBe(true);
    expect(itemGoesWith('66', ['23A'])).toBe(false);
    expect(itemGoesWith('66', ['23C'])).toBe(true);
  });
});

describe('answersAfterChange', () => {
  const no = { answer: 'no' as const, kinds: [] };
  const race = { answer: 'yes' as const, kinds: ['11'] };
  it('keeps everything, and takes the bias answer to the offense in place of the old one', () => {
    const a = page({ anythingTaken: 'yes', items: [converter], kindOfPlace: 'home', bias: { '23G': no } });
    expect(answersAfterChange(a, 'Theft')).toEqual({ ...a, bias: { theft: no } });
    expect(answersAfterChange(page({ bias: { theft: no } }), 'VehicleBurglary').bias).toEqual({ '23F': no });
  });
  it('keeps the bias answer of a second offense for the way back', () => {
    const both = page({ anythingTaken: 'yes', items: [laptop, converter], bias: { '23F': race, '23G': no } });
    const theft = answersAfterChange(both, 'Theft');
    expect(theft.bias).toEqual({ theft: race, '23G': no });
    expect(answersAfterChange(theft, 'VehicleBurglary').bias).toEqual(both.bias);
  });
  it('takes the last answer along where a type that is no crime came between, and changes nothing for that type', () => {
    const given = page({ bias: { theft: race } });
    const none = answersAfterChange(given, undefined);
    expect(none).toBe(given);
    const car = answersAfterChange(none, 'VehicleBurglary');
    expect(car.bias).toEqual({ '23F': race });
    // Answered again there: that one comes back, not the first.
    const changed = answersAfterChange({ ...car, bias: { '23F': no } }, undefined);
    expect(answersAfterChange(changed, 'Theft').bias).toEqual({ theft: no });
  });
  it('changes nothing within one crime, or with nothing answered', () => {
    for (const a of [page({ bias: { theft: no } }), page()]) {
      expect(answersAfterChange(a, 'Theft')).toBe(a);
    }
  });
});

describe('whether anything of a crime’s page is answered', () => {
  it('goes by what is there, not by a list that was made anew with nothing in it', () => {
    expect(holdsCrime(noCrimeAnswers)).toBe(false);
    expect(holdsCrime({ ...noCrimeAnswers, victimTypes: {}, items: [], damaged: [] })).toBe(false);
    expect(holdsCrime({ ...noCrimeAnswers, foundProperty: [laptop] })).toBe(false);
    expect(holdsCrime({ ...noCrimeAnswers, items: [laptop] })).toBe(true);
    expect(holdsCrime({ ...noCrimeAnswers, whoDidIt: 'nobody' })).toBe(true);
  });
});
