// The rules of a fraud on the entry page (roadmap 4.13, entry by type, "Fraud or identity theft"): each kind's offense, attempted and
// completed, online, cargo theft, and what stays on the page when the type changes.
import { describe, expect, it } from 'vitest';
import {
  crimeState,
  itemGoesWith,
  itemOffenses,
  itemsSaved,
  locationTypeOf,
  noCrimeAnswers,
  openQuestions,
  placesOffered,
  takesPlace,
  whyNoOffense,
  type CrimeAnswers,
  type FillContext,
  type StagedItem,
} from './fills';
import { asksIdentityLaw, fraudOf, hasNoValue, isPaperOrNumber, kindsOfFraud, lostFirst } from './fraud';

const money: StagedItem = {
  ref: 'i1',
  descriptionCode: '20',
  descriptionLabel: 'Money',
  make: '',
  model: '',
  color: '',
  value: '500',
  attached: false,
};
const ctx: FillContext = { placePremiseType: undefined, reportsCargoTheft: true, victimRefs: ['p1'], suspectRefs: [] };
const page = (with_: Partial<CrimeAnswers> = {}): CrimeAnswers => ({ ...noCrimeAnswers, ...with_ });
const filledOf = (a: CrimeAnswers, c: FillContext = ctx) =>
  crimeState('Fraud', a, c).filled.map((f) => `${f.rule} ${f.answer}${f.ref ? `@${f.ref}` : ''}=${f.value} ${f.kind}`);
const offenseOf = (a: CrimeAnswers, c: FillContext = ctx) => crimeState('Fraud', a, c).offenses[0];

describe('a fraud', () => {
  it.each(kindsOfFraud)('is $offense of the answer $id, or of the type’s own kind', ({ id, offense }) => {
    const a = page({ kindOfFraud: id, anythingTaken: 'yes', items: [money] });
    const state = crimeState('Fraud', a, ctx);
    expect(state.offenses.map((o) => [o.offenseCode, o.details.attemptedCompleted])).toEqual([[offense, 'C']]);
    expect(state.victims[0]?.details).toEqual({ victimType: 'I', offenseCodes: [offense] });
    expect(filledOf(a)).toEqual(
      expect.arrayContaining([
        `fraud-kind offense@offense-${offense}=${offense} FromEntries`,
        `victim-fraud 24@victim-p1=${offense} FromEntries`,
      ]),
    );
    // The type's own kind goes before an answer kept from another type.
    const other = page({ kindOfFraud: id === 'FalseStory' ? 'IdentityUsed' : 'FalseStory' });
    expect(filledOf(other, { ...ctx, typeKind: id })).toContain(
      `fraud-type offense@offense-${offense}=${offense} FromType`,
    );
  });

  it('files nothing before its kind is said, nor on a robbery or another offense’s charge', () => {
    expect(whyNoOffense('Fraud', page(), ctx)).toBe('kind');
    expect(crimeState('Fraud', page({ kindOfPlace: 'home' }), ctx).offenses).toEqual([]);
    expect(openQuestions('Fraud', page(), ctx).map((q) => q.ask)).toContain('kind');
    const said = page({ kindOfFraud: 'FalseStory' });
    expect(whyNoOffense('Fraud', { ...said, force: 'yes' }, ctx)).toBe('force');
    expect(whyNoOffense('Fraud', said, { ...ctx, noOffense: true })).toBe('charge');
    expect(fraudOf(noCrimeAnswers, 'NotOne')).toBeUndefined();
  });

  it('is attempted with None where they got nothing, and says neither before the question is answered', () => {
    const tried = offenseOf(page({ kindOfFraud: 'WireOrPhone', anythingTaken: 'no', items: [money] }));
    expect([tried?.details.attemptedCompleted, tried?.propertyLoss]).toEqual(['A', '1']);
    expect(itemsSaved('Fraud', page({ anythingTaken: 'no', items: [money] }))).toEqual([]);
    const open = offenseOf(page({ kindOfFraud: 'WireOrPhone' }));
    expect([open?.details.attemptedCompleted ?? null, open?.propertyLoss ?? null]).toEqual([null, null]);
  });

  it('answers "not a cargo theft" on every kind the state asks, and not of a benefit claim', () => {
    for (const { id } of kindsOfFraud) {
      const filled = filledOf(page({ kindOfFraud: id }));
      expect(filled.includes('not-cargo 2A=N Usual')).toBe(id !== 'BenefitClaim');
    }
    expect(
      crimeState('Fraud', page({ kindOfFraud: 'WireOrPhone' }), { ...ctx, reportsCargoTheft: false }).cargoTheft,
    ).toBeNull();
  });

  it('is at Cyberspace when it was online, also at a place on file with a kind of its own', () => {
    const online = page({ kindOfFraud: 'WireOrPhone', kindOfPlace: 'online' });
    expect(offenseOf(online)?.details.locationType).toBe('58');
    expect(filledOf(online)).toContain('place-online 9@offense-26E=58 FromEntries');
    const home = { ...ctx, placePremiseType: '20' };
    expect(offenseOf(online, home)?.details.locationType).toBe('58');
    // Any other kind of place gives way to the place's own.
    expect(offenseOf(page({ kindOfFraud: 'WireOrPhone', kindOfPlace: 'office' }), home)?.details.locationType).toBe(
      '20',
    );
  });

  it('never answers "not suspected of using" where a phone or a computer was the means', () => {
    const using = (with_: Partial<CrimeAnswers>) => {
      const a = page({ whoDidIt: 'nobody', ...with_ });
      return [offenseOf(a)?.details.offenderSuspectedOfUsing, filledOf(a).some((f) => f.startsWith('not-using'))];
    };
    expect(using({ kindOfFraud: 'FalseStory', kindOfPlace: 'home' })).toEqual([['N'], true]);
    expect(using({ kindOfFraud: 'FalseStory', kindOfPlace: 'online' })).toEqual([[], false]);
    expect(using({ kindOfFraud: 'WireOrPhone' })).toEqual([[], false]);
    expect(using({ kindOfFraud: 'AccountBrokenInto' })).toEqual([[], false]);
    expect(using({ kindOfFraud: 'WireOrPhone', own: { suspectedOfUsing: ['C'] } })).toEqual([['C'], false]);
  });

  it('keeps "Online", and an officer’s own Cyberspace, off an offense the state refuses it on (error 205)', () => {
    const online = page({ kindOfTheft: 'Other', kindOfPlace: 'online' });
    expect(crimeState('Theft', online, ctx).offenses[0]?.details.locationType).toBeNull();
    expect(crimeState('Theft', online, { ...ctx, placePremiseType: '20' }).offenses[0]?.details.locationType).toBe(
      '20',
    );
    const own = page({ kindOfPlace: 'home', own: { locationType: '58' } });
    expect(locationTypeOf(own, ctx, ['23H'])).toBe('20');
    expect(locationTypeOf(own, ctx, ['26A'])).toBe('58');
    expect(['26A', '290', '13C'].map((code) => takesPlace('58', [code]))).toEqual([true, true, true]);
    expect(['23H', '220', '13B', '240'].map((code) => takesPlace('58', [code]))).toEqual([false, false, false, false]);
  });

  it('offers the victim’s home, online, an office and a store', () => {
    const offered = placesOffered('Fraud', [], '');
    expect(offered.map((k) => k.id)).toEqual(['home', 'online', 'specialtyStore', 'office', 'other']);
    expect(offered[0]?.label).toBe('The victim’s home');
    expect(placesOffered('Theft', ['23H'], 'online').map((k) => k.id)).not.toContain('online');
    expect(placesOffered('Vandalism', ['290'], 'online').map((k) => k.id)).toContain('online');
  });

  it('takes any kind of item, a car and an identity among them, before the kind of fraud is said too', () => {
    for (const { offense } of kindsOfFraud)
      for (const code of ['03', '29', '20', '66', '77']) expect(itemGoesWith(code, [offense])).toBe(true);
    expect(itemGoesWith('03', itemOffenses('Fraud', []))).toBe(true);
    // A theft's stay as they were.
    expect(itemGoesWith('03', itemOffenses('Theft', []))).toBe(false);
  });

  it('asks no number of money, a card, an identity or a check, and no value of what the state counts at nothing', () => {
    expect(lostFirst.every(isPaperOrNumber)).toBe(true);
    expect(isPaperOrNumber('07')).toBe(false);
    expect(['20', '21', '07'].map(hasNoValue)).toEqual([false, false, false]);
    expect(['09', '65', '66'].map(hasNoValue)).toEqual([true, true, true]);
  });

  it('is about identity theft where an identity or a card was used', () => {
    expect(kindsOfFraud.filter((k) => asksIdentityLaw([k.offense])).map((k) => k.id)).toEqual([
      'CardOrCashMachine',
      'IdentityUsed',
    ]);
  });
});
