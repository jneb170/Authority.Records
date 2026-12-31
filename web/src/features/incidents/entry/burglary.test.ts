// The rules of a burglary and of vandalism on the entry page (roadmap 4.13, entry by type, "Burglary", "Vandalism"): each answer
// the page fills in, attempted and completed, what it asks and never fills in, and what stays on the page when the type changes.
import { describe, expect, it } from 'vitest';
import { holdsBurglary, methodOf, noBurglaryAnswers, premisesTyped } from './burglary';
import {
  answersAfterChange,
  asksForce,
  asksPremises,
  chargeIsOutside,
  crimeState,
  holdsTheft,
  itemGoesWith,
  itemsSaved,
  noCrimeAnswers,
  openQuestions,
  placesOffered,
  robberyBeside,
  whyNoOffense,
  withItems,
  type Crime,
  type CrimeAnswers,
  type FillContext,
  type StagedItem,
} from './fills';

const laptop: StagedItem = {
  ref: 'i1',
  descriptionCode: '07',
  descriptionLabel: 'Computer Hardware/Software',
  make: 'Dell',
  model: '',
  color: '',
  value: '900',
  attached: false,
};
const truck: StagedItem = { ...laptop, ref: 'i2', descriptionCode: '37', descriptionLabel: 'Trucks', make: 'Ford' };
const ctx: FillContext = { placePremiseType: undefined, reportsCargoTheft: true, victimRefs: ['p1'], suspectRefs: [] };
const page = (with_: Partial<CrimeAnswers> = {}): CrimeAnswers => ({ ...noCrimeAnswers, ...with_ });
const filledOf = (crime: Crime, a: CrimeAnswers, c: FillContext = ctx) =>
  crimeState(crime, a, c).filled.map((f) => `${f.rule} ${f.answer}${f.ref ? `@${f.ref}` : ''}=${f.value} ${f.kind}`);
const offenseOf = (crime: Crime, a: CrimeAnswers, c: FillContext = ctx) => crimeState(crime, a, c).offenses[0];

describe('a burglary', () => {
  it('is 220 from the type alone, with its victim, and no other offense for what was taken (burglary-type, victim-burglary)', () => {
    const a = page({ gotIn: 'yes', anythingTaken: 'yes', items: [laptop, truck] });
    const state = crimeState('Burglary', a, ctx);
    expect(state.offenses.map((o) => o.offenseCode)).toEqual(['220']);
    expect(state.victims[0]?.details).toEqual({ victimType: 'I', offenseCodes: ['220'] });
    expect(filledOf('Burglary', a)).toEqual(
      expect.arrayContaining([
        'burglary-type offense@offense-220=220 FromType',
        'victim-burglary 24@victim-p1=220 FromEntries',
        'victim-type 25@victim-p1=I FromEntries',
      ]),
    );
  });

  it.each([
    ['yes', 'C'],
    ['no', 'A'],
  ] as const)('answers attempted or completed from "Did they get in?" %s: %s', (gotIn, code) => {
    // What was taken is another question: they got in, and nothing was.
    const a = page({ gotIn, anythingTaken: 'no' });
    expect(offenseOf('Burglary', a)?.details.attemptedCompleted).toBe(code);
    expect(filledOf('Burglary', a)).toContain(`attempted 7@offense-220=${code} FromEntries`);
  });
  it('answers neither it nor the method until "Did they get in?" is answered', () => {
    const a = page({ anythingTaken: 'yes', items: [laptop], methodOfEntry: 'F' });
    expect(offenseOf('Burglary', a)?.details.attemptedCompleted).toBeNull();
    expect(offenseOf('Burglary', a)?.details.methodOfEntry).toBeUndefined();
    expect(filledOf('Burglary', a).filter((f) => / (7|11)@/.test(f))).toEqual([]);
  });

  it.each([
    ['yes', 'F'],
    ['yes', 'N'],
    ['no', 'F'],
    ['no', 'N'],
  ] as const)('has the method of entry whether or not they got in: %s, %s (entry-method)', (gotIn, methodOfEntry) => {
    const a = page({ gotIn, methodOfEntry });
    expect(offenseOf('Burglary', a)?.details.methodOfEntry).toBe(methodOfEntry);
    expect(filledOf('Burglary', a)).toContain(`entry-method 11@offense-220=${methodOfEntry} FromEntries`);
  });

  it('answers None where they did not get in, and where they got in and took nothing (nothing-taken)', () => {
    for (const a of [page({ gotIn: 'no' }), page({ gotIn: 'yes', anythingTaken: 'no' })]) {
      expect(offenseOf('Burglary', a)?.propertyLoss).toBe('1');
      expect(filledOf('Burglary', a)).toContain('nothing-taken 14@offense-220=1 FromEntries');
    }
    expect(offenseOf('Burglary', page({ gotIn: 'yes' }))?.propertyLoss).toBeNull();
    // The state takes None beside a completed burglary, so the officer's own "completed" takes nothing of it away.
    expect(offenseOf('Burglary', page({ gotIn: 'no', own: { attempted: 'C' } }))?.propertyLoss).toBe('1');
  });

  it('saves nothing taken where they did not get in, and keeps it on the page', () => {
    const a = page({ gotIn: 'no', anythingTaken: 'yes', items: [laptop] });
    expect(itemsSaved('Burglary', a)).toEqual([]);
    expect(offenseOf('Burglary', a)?.propertyLoss).toBe('1');
    expect(itemsSaved('Burglary', { ...a, gotIn: 'yes' })).toEqual([laptop]);
    expect(itemsSaved('Burglary', { ...a, gotIn: '' })).toEqual([laptop]);
  });

  it('takes a vehicle as one of its items, and no building', () => {
    for (const code of ['03', '05', '24', '28', '37', '07']) expect(itemGoesWith(code, ['220'])).toBe(true);
    for (const code of ['29', '35']) expect(itemGoesWith(code, ['220'])).toBe(false);
  });

  it('asks how many rooms or units at a hotel and at rented storage, and never fills it in', () => {
    for (const kindOfPlace of ['hotel', 'storage'] as const) {
      const a = page({ kindOfPlace });
      expect(asksPremises('Burglary', a, ctx)).toBe(true);
      expect(openQuestions('Burglary', a, ctx)).toContainEqual({ ask: 'premises' });
      const answered = { ...a, premisesEntered: '11' };
      expect(openQuestions('Burglary', answered, ctx)).not.toContainEqual({ ask: 'premises' });
      expect(offenseOf('Burglary', answered)?.details.premisesEntered).toBe(11);
      expect(crimeState('Burglary', answered, ctx).filled.map((f) => f.answer)).not.toContain('10');
    }
    // From the place's own kind, and from the location type the officer chose, too.
    expect(asksPremises('Burglary', page(), { placePremiseType: '19' })).toBe(true);
    expect(asksPremises('Burglary', page({ kindOfPlace: 'home', own: { locationType: '14' } }), ctx)).toBe(true);
    // Anywhere else the state takes no number: one typed before stays on the page.
    const home = page({ kindOfPlace: 'home', premisesEntered: '3' });
    expect(asksPremises('Burglary', home, ctx)).toBe(false);
    expect(offenseOf('Burglary', home)?.details.premisesEntered).toBeUndefined();
    expect(asksPremises('Theft', page({ kindOfPlace: 'hotel' }), ctx)).toBe(false);
  });

  it('is in a building: no street and no parking lot, but for one answered before', () => {
    const ids = placesOffered('Burglary', ['220'], '').map((k) => k.id);
    expect(ids).toEqual(['home', 'convenienceStore', 'specialtyStore', 'office', 'hotel', 'storage', 'other']);
    expect(placesOffered('Burglary', ['220'], 'street').map((k) => k.id)).toContain('street');
    expect(placesOffered('Burglary', ['220'], '').find((k) => k.id === 'home')?.label).toBe(
      'Home, or its garage or shed',
    );
    expect(placesOffered('Vandalism', ['290'], '').map((k) => k.id)).toEqual(['street', 'parkingLot', 'home', 'other']);
  });

  it('asks about cargo theft where the agency reports it (not-cargo)', () => {
    expect(filledOf('Burglary', page())).toContain('not-cargo 2A=N Usual');
    expect(crimeState('Burglary', page(), { ...ctx, reportsCargoTheft: false }).cargoTheft).toBeNull();
  });

  it('is filed with a force question answered Yes before the type was changed, and a robbery belongs beside it', () => {
    expect(asksForce('Burglary', ['220'], '')).toBe(false);
    expect(asksForce('Burglary', ['220'], 'yes')).toBe(true);
    const forced = page({ force: 'yes' });
    expect(whyNoOffense('Burglary', forced, ctx)).toBeUndefined();
    // Nothing fills the robbery in: the page says that it is owed.
    expect(crimeState('Burglary', forced, ctx).offenses.map((o) => o.offenseCode)).toEqual(['220']);
    expect(robberyBeside('Burglary', forced)).toBe(true);
    expect(robberyBeside('Burglary', page({ force: 'no' }))).toBe(false);
    // A theft with the same answer is the robbery itself, and still files nothing.
    expect(robberyBeside('Theft', forced)).toBe(false);
    expect(whyNoOffense('Theft', page({ force: 'yes', kindOfTheft: 'Other' }), ctx)).toBe('force');
    // A charge of another offense still goes first.
    expect(crimeState('Burglary', forced, { ...ctx, noOffense: true }).offenses).toEqual([]);
  });

  it('is what a burglary’s charge is of, and a burglary of a vehicle is not', () => {
    expect(chargeIsOutside({ nibrsCandidateCodes: '220', ucrCode: '' }, 'Burglary')).toBe(false);
    expect(chargeIsOutside({ nibrsCandidateCodes: '23F', ucrCode: '' }, 'Burglary')).toBe(true);
  });
});

describe('vandalism', () => {
  const car = { ...truck, value: '1200' };
  it('is 290 from the type, completed once something is listed as damaged (vandalism-type, attempted, victim-vandalism)', () => {
    expect(offenseOf('Vandalism', page())?.details.attemptedCompleted).toBeNull();
    const a = page({ damaged: [car] });
    expect(itemsSaved('Vandalism', a)).toEqual([car]);
    expect(filledOf('Vandalism', a)).toEqual([
      'vandalism-type offense@offense-290=290 FromType',
      'attempted 7@offense-290=C FromEntries',
      'victim-vandalism 24@victim-p1=290 FromEntries',
      'victim-type 25@victim-p1=I FromEntries',
    ]);
  });
  it('fills in no None, no cargo answer and no force', () => {
    const a = page({ anythingTaken: 'no', force: 'yes' });
    const state = crimeState('Vandalism', a, ctx);
    expect(state.offenses[0]?.propertyLoss).toBeNull();
    expect(state.cargoTheft).toBeNull();
    expect(asksForce('Vandalism', ['290'], 'yes')).toBe(false);
  });
  it('takes the officer’s own "attempted"', () => {
    const a = page({ own: { attempted: 'A' } });
    expect(offenseOf('Vandalism', a)?.details.attemptedCompleted).toBe('A');
    expect(filledOf('Vandalism', a).filter((f) => f.includes(' 7@'))).toEqual([]);
  });
  it('takes any kind of thing, a car and a home among them', () => {
    for (const code of ['03', '29', '07', '77']) expect(itemGoesWith(code, ['290'])).toBe(true);
  });
  it('waits for the kind of a business that is the victim, and for bias', () => {
    const asked = openQuestions('Vandalism', page(), { ...ctx, organizationRefs: ['p1'] });
    expect(asked).toEqual([
      { ask: 'victimType', personRef: 'p1' },
      { ask: 'bias', offenseCode: '290' },
    ]);
  });
});

describe('a change of type', () => {
  it('never makes what was taken into what was damaged, or the other way round', () => {
    const a = page({ anythingTaken: 'yes', items: [laptop], damaged: [truck] });
    expect(itemsSaved('Vandalism', a)).toEqual([truck]);
    expect(itemsSaved('Theft', a)).toEqual([laptop]);
    expect(itemsSaved('Assault', a)).toEqual([]);
    expect(withItems('Vandalism', a, []).items).toEqual([laptop]);
    expect(withItems('Burglary', a, []).damaged).toEqual([truck]);
  });
  it('knows what the new type does not save', () => {
    expect(holdsTheft(page({ items: [laptop] }), 'Vandalism')).toBe(true);
    // Vandalism is attempted or completed too, so that answer is saved; an assault asks nothing of the kind.
    const own = page({ own: { attempted: 'A' } });
    expect([holdsTheft(own, 'Vandalism'), holdsTheft(own, 'Assault')]).toEqual([false, true]);
    expect(holdsBurglary(noBurglaryAnswers)).toBe(false);
    expect(holdsBurglary({ ...noBurglaryAnswers, gotIn: 'no' })).toBe(true);
  });
  it('moves the one bias answer to the new crime', () => {
    const no = { answer: 'no' as const, kinds: [] };
    expect(answersAfterChange(page({ bias: { theft: no } }), 'Burglary').bias).toEqual({ burglary: no });
    expect(answersAfterChange(page({ bias: { burglary: no } }), 'Vandalism').bias).toEqual({ vandalism: no });
    expect(answersAfterChange(page({ bias: { vandalism: no } }), 'VehicleBurglary').bias).toEqual({ '23F': no });
    expect(answersAfterChange(page({ bias: { '23F': no } }), 'Burglary').bias).toEqual({ burglary: no });
  });
});

describe('what is typed', () => {
  it.each([
    ['3', '3'],
    ['0', ''],
    ['012', '12'],
    ['123', '12'],
    ['two', ''],
  ])('takes "%s" as "%s" rooms or units', (typed, held) => expect(premisesTyped(typed)).toBe(held));
  it('holds one method under either question', () => {
    expect(methodOf({ ...noBurglaryAnswers, gotIn: 'no', methodOfEntry: 'F' })).toBe('F');
    expect(methodOf({ ...noBurglaryAnswers, methodOfEntry: 'F' })).toBe('');
  });
});
