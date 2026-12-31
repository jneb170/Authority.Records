// What was found, and the state report's answers from it (roadmap 4.13, entry by type, "Drugs or weapon found"): each kind alone, in
// pairs and all three, both ways.
import {
  amountProblem,
  drugInWords,
  emptyFound,
  foundOffenses,
  foundRoleId,
  holdsTypedFound,
  isChargeOfNothingFound,
  missingFoundRole,
  weaponsOf,
  withActivity,
  withoutFound,
} from './found';
import {
  biasAskedOf,
  crimeState,
  itemsSaved,
  noCrimeAnswers,
  openQuestions,
  type CrimeAnswers,
  type FillContext,
  type StagedItem,
} from './fills';

const bare = { make: '', model: '', color: '', value: '', attached: false, descriptionLabel: '' };
const marijuana: StagedItem = {
  ...bare,
  ref: 'd1',
  descriptionCode: '10',
  drug: { typeId: 'id-E', typeCode: 'E', measurementId: 'id-GM', measurementCode: 'GM', amount: '2.5' },
};
const pipe: StagedItem = { ...bare, ref: 'e1', descriptionCode: '11' };
const weapon = (code: string, ref = code): StagedItem => ({ ...bare, ref, descriptionCode: '13', weapon: code });
const ctx: FillContext = {
  placePremiseType: undefined,
  reportsCargoTheft: true,
  victimRefs: [],
  suspectRefs: ['s1'],
};
const page = (found: readonly StagedItem[], over: Partial<CrimeAnswers> = {}): CrimeAnswers => ({
  ...noCrimeAnswers,
  found,
  ...over,
});
const state = (a: CrimeAnswers, c = ctx) => crimeState('DrugsOrWeapon', a, c);
const codesOf = (found: readonly StagedItem[]) => state(page(found)).offenses.map((o) => o.offenseCode);

describe('the offenses of what was found', () => {
  it.each([
    ['nothing', [], []],
    ['a drug', [marijuana], ['35A']],
    ['drug equipment', [pipe], ['35B']],
    ['a weapon', [weapon('12')], ['520']],
    ['a drug and equipment', [pipe, marijuana], ['35A', '35B']],
    ['a drug and a weapon', [weapon('12'), marijuana], ['35A', '520']],
    ['equipment and a weapon', [weapon('12'), pipe], ['35B', '520']],
    ['all three', [weapon('12'), pipe, marijuana], ['35A', '35B', '520']],
    ['two drugs', [marijuana, { ...marijuana, ref: 'd2' }], ['35A']],
  ])('of %s', (_, found, codes) => {
    expect(codesOf(found)).toEqual(codes);
    expect(foundOffenses({ found })).toEqual(codes);
  });

  it('take the type’s charge along only where it is of one of them, or of none that is known', () => {
    const possession = { nibrsCodes: ['35A'], outsidePattern: false };
    expect(isChargeOfNothingFound(possession, { found: [] })).toBe(false);
    expect(isChargeOfNothingFound(possession, { found: [weapon('12')] })).toBe(true);
    expect(isChargeOfNothingFound(possession, { found: [weapon('12'), marijuana] })).toBe(false);
    expect(isChargeOfNothingFound({ nibrsCodes: [] }, { found: [weapon('12')] })).toBe(false);
    expect(isChargeOfNothingFound({ nibrsCodes: ['23H'], outsidePattern: true }, { found: [weapon('12')] })).toBe(
      false,
    );
  });

  it('are completed, against society alone, with the weapon on 520 and each its own activities', () => {
    const a = page([marijuana, weapon('12'), weapon('12', 'w2'), weapon('20')], {
      activities: { '35A': ['P', 'D'], '520': ['P'], '35B': ['U'] },
    });
    // Somebody in the role Victim is on the report as that, and is no victim of these.
    const s = state(a, { ...ctx, victimRefs: ['v1'] });
    expect(s.offenses.map((o) => [o.offenseCode, o.details.attemptedCompleted, o.details.criminalActivities])).toEqual([
      ['35A', 'C', ['P', 'D']],
      ['520', 'C', ['P']],
    ]);
    expect(s.offenses.map((o) => o.details.weapons)).toEqual([
      undefined,
      [
        { code: '12', automatic: false },
        { code: '20', automatic: false },
      ],
    ]);
    expect(s.offenses.every((o) => o.propertyLoss === null || o.propertyLoss === undefined)).toBe(true);
    expect(s.victims).toEqual([
      { ref: expect.any(String) as unknown, details: { victimType: 'S', offenseCodes: ['35A', '520'] } },
    ]);
    expect(s.victims[0]).not.toHaveProperty('personRef');
    const listed = s.filled.map((f) => [f.answer, f.value]);
    expect(listed).toEqual(
      expect.arrayContaining([
        ['offense', '35A'],
        ['offense', '520'],
        ['13', '12,20'],
        ['24', '35A,520'],
        ['25', 'S'],
      ]),
    );
    // The officer's own, and never listed as filled in.
    expect(listed.map(([answer]) => answer)).not.toContain('12');
  });

  it('ask what they were doing with each, and one bias answer for them all', () => {
    const asked = (a: CrimeAnswers) =>
      openQuestions('DrugsOrWeapon', a, ctx).map((q) => (q.ask === 'activity' ? `activity ${q.offenseCode}` : q.ask));
    expect(asked(page([]))).toContain('kind');
    const both = page([marijuana, pipe], { activities: { '35A': ['P'] } });
    expect(asked(both)).toEqual(expect.arrayContaining(['activity 35B']));
    expect(asked(both)).not.toContain('activity 35A');
    expect(asked(both)).not.toContain('kind');
    expect(asked(both).filter((q) => q === 'bias')).toHaveLength(1);
    expect(biasAskedOf('DrugsOrWeapon', ['35A', '35B', '520'])).toEqual(['35A']);
  });

  it('never answer "not suspected of using" where somebody used the drugs or their equipment', () => {
    const using = (activities: CrimeAnswers['activities'], over: Partial<CrimeAnswers> = {}) => {
      const s = state(page([marijuana, pipe, weapon('12')], { whoDidIt: 'nobody', activities, ...over }));
      return [s.offenses.map((o) => o.details.offenderSuspectedOfUsing), s.filled.some((f) => f.answer === '8')];
    };
    expect(using({ '35A': ['P'], '35B': ['P'], '520': ['U'] })).toEqual([[['N'], ['N'], ['N']], true]);
    expect(using({ '35A': ['P', 'U'] })).toEqual([[[], [], []], false]);
    expect(using({ '35B': ['U'] })).toEqual([[[], [], []], false]);
    expect(using({ '35A': ['U'] }, { own: { suspectedOfUsing: ['D'] } })).toEqual([[['D'], ['D'], ['D']], false]);
  });

  it('are the drug or weapon page’s alone: a theft saves none of what was found', () => {
    expect(itemsSaved('Theft', page([marijuana]))).toEqual([]);
    expect(itemsSaved('DrugsOrWeapon', page([marijuana]))).toEqual([marijuana]);
  });
});

describe('what goes on the report', () => {
  const roles = { seized: 'r6', evidence: 'rE' };
  it('puts drugs and equipment on as seized and a weapon as evidence, which 520 takes no property for', () => {
    expect([marijuana, pipe, weapon('12')].map((i) => foundRoleId(i, roles))).toEqual(['r6', 'r6', 'rE']);
  });
  it('says which role the agency lacks, only for what needs it', () => {
    expect(missingFoundRole([marijuana], { seized: undefined, evidence: 'rE' })).toBe('seized property');
    expect(missingFoundRole([weapon('12')], { seized: undefined, evidence: 'rE' })).toBeUndefined();
    expect(missingFoundRole([weapon('12')], { seized: 'r6', evidence: undefined })).toBe('evidence');
    expect(missingFoundRole([], { seized: undefined, evidence: undefined })).toBeUndefined();
  });
  it('names three kinds of weapon at most, each once', () => {
    expect(weaponsOf({ found: ['12', '12', '13', '14', '20'].map((c, i) => weapon(c, String(i))) })).toEqual([
      '12',
      '13',
      '14',
    ]);
  });
  it('takes what they were doing with it off with the last thing of its kind, and no sooner', () => {
    const activities = { '35A': ['P'], '520': ['U'] };
    const a = { found: [marijuana, weapon('12'), weapon('20')], activities };
    expect(withoutFound(a, [marijuana, weapon('20')]).activities).toEqual(activities);
    expect(withoutFound(a, [marijuana])).toEqual({ found: [marijuana], activities: { '35A': ['P'] } });
    expect(withoutFound(a, []).activities).toEqual({});
  });
  it('takes three activities, and no fourth', () => {
    const three = { activities: { '35A': ['P', 'U', 'D'] } };
    expect(withActivity(three, '35A', 'T', true)['35A']).toEqual(['P', 'U', 'D']);
    expect(withActivity(three, '35A', 'U', false)['35A']).toEqual(['P', 'D']);
    expect(withActivity(three, '520', 'P', true)).toEqual({ '35A': ['P', 'U', 'D'], '520': ['P'] });
  });
});

describe('an amount', () => {
  it.each(['', '0', '-1', 'some', '1.2345', '1000000000000'])('of "%s" is refused, and never guessed', (typed) => {
    expect(amountProblem(typed)).toBeDefined();
  });
  it.each(['1', '0.5', '28.349'])('of "%s" is taken', (typed) => {
    expect(amountProblem(typed)).toBeUndefined();
  });
  it('is in the words of a sentence, one or several, or left out where nobody knows it', () => {
    const of = (amount: string, measurementCode = 'GM', typeCode = 'E') =>
      drugInWords({ typeCode, measurementCode, amount });
    expect([of('2.5'), of('1', 'OZ', 'B'), of('', 'XX', 'D')]).toEqual([
      '2.5 grams of marijuana',
      '1 ounce of cocaine',
      'heroin',
    ]);
  });
});

it('holds a save for a thing typed in, and for open equipment, which has nothing that must be typed', () => {
  expect(holdsTypedFound(undefined)).toBe(false);
  expect(holdsTypedFound(emptyFound('drug'))).toBe(false);
  expect(holdsTypedFound({ ...emptyFound('drug'), notWeighed: true })).toBe(true);
  expect(holdsTypedFound({ ...emptyFound('weapon'), make: 'Glock' })).toBe(true);
  expect(holdsTypedFound(emptyFound('equipment'))).toBe(true);
});
