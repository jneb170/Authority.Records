import { describe, expect, it } from 'vitest';
import {
  attachedAhead,
  biasUnanswered,
  canBeTakenFromACar,
  cargoAsked,
  chargeIsOutside,
  fillTable,
  filledLocationType,
  kindsOfPlace,
  noVehicleBurglaryAnswers,
  vehicleBurglaryOffenses,
  vehicleBurglaryState,
  type FillContext,
  type StagedItem,
  type VehicleBurglaryAnswers,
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
const page = (with_: Partial<VehicleBurglaryAnswers> = {}): VehicleBurglaryAnswers => ({
  ...noVehicleBurglaryAnswers,
  ...with_,
});
const filledOf = (a: VehicleBurglaryAnswers, c: FillContext = ctx) =>
  vehicleBurglaryState(a, c).filled.map((f) => `${f.rule} ${f.answer}${f.ref ? `@${f.ref}` : ''}=${f.value} ${f.kind}`);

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
    const state = vehicleBurglaryState(page({ anythingTaken: 'yes', items: [laptop, converter] }), ctx);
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
    expect(vehicleBurglaryState(a, ctx).offenses[0]?.propertyLoss).toBeNull();
  });
  it('is attempted with loss None when nothing was taken (nothing-taken)', () => {
    const a = page({ anythingTaken: 'no' });
    expect(filledOf(a)).toEqual(
      expect.arrayContaining(['attempted 7@offense-23F=A FromEntries', 'nothing-taken 14@offense-23F=1 FromEntries']),
    );
    const offense = vehicleBurglaryState(a, ctx).offenses[0];
    expect(offense?.details.attemptedCompleted).toBe('A');
    expect(offense?.propertyLoss).toBe('1');
  });
  it('is not filled in before the question is answered', () => {
    expect(filledOf(page()).some((f) => f.startsWith('attempted') || f.startsWith('nothing-taken'))).toBe(false);
    expect(vehicleBurglaryState(page(), ctx).offenses[0]?.details.attemptedCompleted).toBeNull();
  });
});

describe('the location type (9)', () => {
  it.each(kindsOfPlace.filter((k) => k.locationType))('is $locationType for "$label" (place)', (kind) => {
    const a = page({ kindOfPlace: kind.id });
    expect(filledLocationType(a, ctx)).toBe(kind.locationType);
    expect(filledOf(a)).toContain(`place 9@offense-23F=${kind.locationType} FromEntries`);
  });
  it('is the place’s own premise type before the page’s question', () => {
    expect(filledLocationType(page({ kindOfPlace: 'street' }), { placePremiseType: '05' })).toBe('05');
  });
  it.each(['', '14', '25'])(
    'is the officer’s own with "Other" and "%s" from the full list: never filled in',
    (code) => {
      const a = page({ kindOfPlace: 'other', otherLocationType: code });
      expect(filledLocationType(a, ctx)).toBeUndefined();
      expect(vehicleBurglaryState(a, ctx).offenses[0]?.details.locationType).toBe(code || null);
      expect(vehicleBurglaryState(a, ctx).filled.map((f) => f.answer)).not.toContain('9');
      // The place's own kind still goes first, and that is filled in.
      expect(filledOf(a, { ...ctx, placePremiseType: '05' })).toContain('place 9@offense-23F=05 FromEntries');
    },
  );
});

describe('the victim (24, 25)', () => {
  it('connects every victim to every offense, as an individual (victim-offenses, victim-type)', () => {
    const a = page({ anythingTaken: 'yes', items: [laptop, converter] });
    const state = vehicleBurglaryState(a, { ...ctx, victimRefs: ['p1', 'p2'] });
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
    expect(vehicleBurglaryState(page(), ctx).victims).toHaveLength(1);
    expect(vehicleBurglaryState(page(), ctx).filled.map((f) => f.answer)).not.toContain(answer);
  });
});

describe('the offender (36) and "suspected of using" (8)', () => {
  it('files the unknown offender and the usual answer only on "Nobody saw anyone" (nobody-seen, not-using)', () => {
    const a = page({ whoDidIt: 'nobody' });
    const state = vehicleBurglaryState(a, ctx);
    expect(state.unknownOffender).toBe(true);
    expect(state.offenders).toEqual([]);
    expect(state.offenses[0]?.details.offenderSuspectedOfUsing).toEqual(['N']);
    expect(filledOf(a)).toEqual(
      expect.arrayContaining(['nobody-seen 36=00 FromEntries', 'not-using 8@offense-23F=N Usual']),
    );
  });
  it.each(['known', 'seen', ''] as const)('asks, and fills in nothing, on "%s"', (whoDidIt) => {
    const a = page({ whoDidIt, own: { suspectedOfUsing: ['A'] } });
    const state = vehicleBurglaryState(a, { ...ctx, suspectRefs: ['p9'] });
    expect(state.unknownOffender).toBe(false);
    expect(state.offenders).toEqual([{ ref: 'offender-p9', personRef: 'p9', details: {} }]);
    expect(state.offenses[0]?.details.offenderSuspectedOfUsing).toEqual(['A']);
    expect(state.filled.map((f) => f.answer)).not.toEqual(expect.arrayContaining(['8']));
    expect(state.filled.map((f) => f.answer)).not.toEqual(expect.arrayContaining(['36']));
  });
  it.each(['known', 'seen', 'nobody', ''] as const)(
    'keeps the officer’s answer to it on "%s", whichever it was given on',
    (whoDidIt) => {
      const state = vehicleBurglaryState(page({ whoDidIt, own: { suspectedOfUsing: ['A'] } }), ctx);
      expect(state.offenses[0]?.details.offenderSuspectedOfUsing).toEqual(['A']);
      expect(state.filled.map((f) => f.answer)).not.toContain('8');
    },
  );
  it('never sends a suspect beside the unknown offender', () => {
    expect(vehicleBurglaryState(page({ whoDidIt: 'nobody' }), { ...ctx, suspectRefs: ['p9'] }).offenders).toEqual([]);
  });
});

describe('cargo theft (2A)', () => {
  it('is "not a cargo theft" where the agency reports it and an offense asks it (not-cargo)', () => {
    expect(vehicleBurglaryState(page(), ctx).cargoTheft).toBe(false);
    expect(filledOf(page())).toContain('not-cargo 2A=N Usual');
  });
  it('is not filled in where the agency does not report cargo theft', () => {
    const state = vehicleBurglaryState(page(), { ...ctx, reportsCargoTheft: false });
    expect(state.cargoTheft).toBeNull();
    expect(state.filled.map((f) => f.answer)).not.toContain('2A');
  });
  it('goes with the last offense that asks it, the officer’s own answer too', () => {
    const partsOnly = page({ anythingTaken: 'yes', items: [converter] });
    expect(cargoAsked(['23G'], ctx)).toBe(false);
    expect(vehicleBurglaryState(partsOnly, ctx).cargoTheft).toBeNull();
    expect(vehicleBurglaryState({ ...partsOnly, own: { cargoTheft: true } }, ctx).cargoTheft).toBeNull();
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
    const state = vehicleBurglaryState(a, ctx);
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
    const answers = vehicleBurglaryState(a, ctx).filled.map((f) => f.answer);
    expect(answers).not.toContain('7');
    expect(answers).not.toContain('9');
  });
});

describe('a charge of another offense (E3)', () => {
  it('is one whose known codes hold none of this page’s, as the server says it', () => {
    expect(chargeIsOutside({ ucrCode: '290' })).toBe(true);
    expect(chargeIsOutside({ ucrCode: '290', nibrsCandidateCodes: '220,240' })).toBe(true);
    expect(chargeIsOutside({ ucrCode: '', nibrsCandidateCodes: '23F,23H' })).toBe(false);
    expect(chargeIsOutside({ ucrCode: ' 23g ', nibrsCandidateCodes: null })).toBe(false);
    // Codes nobody knows warn of nothing.
    expect(chargeIsOutside({ ucrCode: '', nibrsCandidateCodes: null })).toBe(false);
  });
  it('alone on the page fills in no offense, nor what hangs on one; who did it stays answered', () => {
    const a = page({ anythingTaken: 'yes', items: [laptop], kindOfPlace: 'street', whoDidIt: 'nobody' });
    const state = vehicleBurglaryState(a, { ...ctx, noOffense: true });
    expect(state).toEqual({
      offenses: [],
      victims: [],
      offenders: [],
      unknownOffender: true,
      cargoTheft: null,
      filled: [{ rule: 'nobody-seen', answer: '36', value: '00', kind: 'FromEntries' }],
    });
    expect(biasUnanswered(a, { noOffense: true })).toEqual([]);
  });
});

describe('the kinds of item', () => {
  it('leave out motor vehicles and structures, which these offenses cannot have stolen (error 390)', () => {
    for (const code of ['03', '05', '24', '28', '37', '29', '35']) expect(canBeTakenFromACar(code)).toBe(false);
    for (const code of ['07', '13', '20', '38', '77']) expect(canBeTakenFromACar(code)).toBe(true);
  });
});

describe('bias (8A)', () => {
  it('is never filled in, and is sent only as answered', () => {
    const a = page({ bias: { '23F': { answer: 'no', kinds: [] } } });
    const state = vehicleBurglaryState(a, ctx);
    expect(state.offenses[0]?.details.biasMotivations).toEqual(['88']);
    expect(state.filled.map((f) => f.answer)).not.toContain('8A');
    expect(vehicleBurglaryState(page(), ctx).offenses[0]?.details.biasMotivations).toEqual([]);
    expect(
      vehicleBurglaryState(page({ bias: { '23F': { answer: 'yes', kinds: ['12', '21'] } } }), ctx).offenses[0]?.details
        .biasMotivations,
    ).toEqual(['12', '21']);
    expect(
      vehicleBurglaryState(page({ bias: { '23F': { answer: 'unknown', kinds: [] } } }), ctx).offenses[0]?.details
        .biasMotivations,
    ).toEqual(['99']);
  });
  it('is unanswered until each offense has an answer, and Yes has a kind', () => {
    const both = { anythingTaken: 'yes' as const, items: [laptop, converter] };
    expect(biasUnanswered(page(both))).toEqual(['23F', '23G']);
    expect(biasUnanswered(page({ ...both, bias: { '23F': { answer: 'no', kinds: [] } } }))).toEqual(['23G']);
    expect(biasUnanswered(page({ bias: { '23F': { answer: 'yes', kinds: [] } } }))).toEqual(['23F']);
    expect(biasUnanswered(page({ bias: { '23F': { answer: 'yes', kinds: ['12'] } } }))).toEqual([]);
  });
});
