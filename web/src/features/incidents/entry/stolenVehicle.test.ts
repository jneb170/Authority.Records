// The rules of a stolen vehicle on the entry page (roadmap 4.13, entry by type, "Stolen vehicle"): each kind's offense, permission,
// force, attempted and completed, found again, and how the vehicle goes on the report.
import { describe, expect, it } from 'vitest';
import { vehicleTypes } from '../../vehicles/display';
import { vehicleServerFields } from '../../vehicles/vehicleForm';
import {
  crimeState,
  noCrimeAnswers,
  openQuestions,
  whyNoOffense,
  asksForce,
  type CrimeAnswers,
  type FillContext,
} from './fills';
import {
  emptyVehicle,
  holdsVehicle,
  kindOfDescription,
  kindsOfVehicle,
  missingVehicleRole,
  onFileOf,
  refusedVehicle,
  vehicleClass,
  vehicleOffenses,
  vehicleParts,
  vehicleProblems,
  vehicleWords,
  type VehicleAnswers,
  type VehicleOnFile,
} from './stolenVehicle';

const camry: VehicleOnFile = {
  id: 'veh-1',
  recordNumber: 12,
  title: '2019 Toyota Camry · Blue',
  plate: 'KST 4821',
  year: '2019',
  make: 'Toyota',
  model: 'Camry',
  color: 'Blue',
  kind: 'Automobile',
};
const roles = { stolen: 'r-7', recovered: 'r-5', victimVehicle: 'r-victim' };
const ctx: FillContext = { placePremiseType: undefined, reportsCargoTheft: true, victimRefs: ['p1'], suspectRefs: [] };
const page = (with_: Partial<CrimeAnswers> = {}): CrimeAnswers => ({
  ...noCrimeAnswers,
  vehicleOnFile: camry,
  vehicleKind: 'Automobile',
  ...with_,
});
const stateOf = (a: CrimeAnswers, c: FillContext = ctx) => crimeState('StolenVehicle', a, c);
const filledOf = (a: CrimeAnswers, c: FillContext = ctx) =>
  stateOf(a, c).filled.map((f) => `${f.rule} ${f.answer}${f.ref ? `@${f.ref}` : ''}=${f.value} ${f.kind}`);
const asks = (a: CrimeAnswers, c: FillContext = ctx) => openQuestions('StolenVehicle', a, c).map((q) => q.ask);

describe('the kind of vehicle', () => {
  it('has a row for every kind the index has but Other', () => {
    expect(kindsOfVehicle.map((k) => k.id).sort()).toEqual(vehicleTypes.filter((t) => t !== 'Other').sort());
  });

  it.each(kindsOfVehicle)(
    '$id is $offense with an item of description $description',
    ({ id, offense, description }) => {
      const a = page({ vehicleKind: id, tookVehicle: 'yes' });
      const state = stateOf(a);
      expect(state.offenses.map((o) => [o.offenseCode, o.details.attemptedCompleted])).toEqual([[offense, 'C']]);
      expect(filledOf(a)).toContain(
        offense === '240'
          ? 'vehicle-type offense@offense-240=240 FromType'
          : 'vehicle-kind offense@offense-23H=23H FromEntries',
      );
      expect(state.victims[0]?.details).toEqual({ victimType: 'I', offenseCodes: [offense] });
      const parts = vehicleParts(a, roles);
      expect(parts?.property[0]?.new?.details?.propertyDescriptionCode).toBe(description);
      // A motor vehicle is the item that names it, in no role of its own (D24); any other is an item of its own and the vehicle in a role.
      expect(parts?.property[0]?.vehicleRef).toBe(offense === '240' ? 'vehicle' : undefined);
      expect(parts?.vehicles[0]?.roles).toEqual(offense === '240' ? [] : [{ roleId: 'r-victim' }]);
      expect(kindOfDescription(description)).toBe(id);
    },
  );

  it('asks of Other whether it drives on land by its own motor, and files nothing before that', () => {
    const other = page({ vehicleKind: 'Other', tookVehicle: 'yes' });
    expect(vehicleOffenses(other)).toEqual([]);
    expect(whyNoOffense('StolenVehicle', other, ctx)).toBe('kind');
    expect(asks(other)).toEqual(['kind']);
    expect(filledOf({ ...other, ownMotor: 'yes' })).toContain('vehicle-kind offense@offense-240=240 FromEntries');
    expect(vehicleClass({ ...other, ownMotor: 'yes' })).toEqual({ offense: '240', description: '24' });
    expect(vehicleClass({ ...other, ownMotor: 'no' })).toEqual({ offense: '23H', description: '77' });
  });

  it('is the type’s own offense while no kind was said', () => {
    const none = page({ vehicleOnFile: undefined, vehicleKind: '' });
    expect(stateOf(none).offenses.map((o) => o.offenseCode)).toEqual(['240']);
    expect(filledOf(none)).toContain('vehicle-type offense@offense-240=240 FromType');
  });
});

describe('a stolen vehicle', () => {
  it('is attempted with None where they did not take it, and says neither before the question is answered', () => {
    const tried = stateOf(page({ tookVehicle: 'no' })).offenses[0];
    expect([tried?.details.attemptedCompleted, tried?.propertyLoss]).toEqual(['A', '1']);
    const open = stateOf(page()).offenses[0];
    expect([open?.details.attemptedCompleted ?? null, open?.propertyLoss ?? null]).toEqual([null, null]);
  });

  it('answers "not a cargo theft" where the agency reports it', () => {
    expect(filledOf(page())).toContain('not-cargo 2A=N Usual');
    expect(stateOf(page(), { ...ctx, reportsCargoTheft: false }).cargoTheft).toBeNull();
  });

  it('asks about permission of somebody known alone, and files nothing after a Yes', () => {
    expect(asks(page({ whoDidIt: 'nobody' }))).toEqual(['bias']);
    expect(asks(page({ whoDidIt: 'seen' }))).toEqual(['force', 'bias']);
    expect(asks(page({ whoDidIt: 'known' }))).toEqual(['permission', 'force', 'bias']);
    const had = page({ whoDidIt: 'known', hadPermission: 'yes' });
    expect(whyNoOffense('StolenVehicle', had, ctx)).toBe('permission');
    expect(stateOf(had).offenses).toEqual([]);
    expect(asks(had)).toEqual([]);
    // An answer kept from before "somebody known" was changed says nothing.
    expect(whyNoOffense('StolenVehicle', { ...had, whoDidIt: 'nobody' }, ctx)).toBeUndefined();
  });

  it('is no motor vehicle theft where it was taken by force, which is a robbery', () => {
    const robbed = page({ whoDidIt: 'seen', force: 'yes', tookVehicle: 'yes' });
    expect(whyNoOffense('StolenVehicle', robbed, ctx)).toBe('force');
    expect(stateOf(robbed).offenses).toEqual([]);
    // The question stays in sight with its answer, whatever is said of who did it afterwards.
    expect(asksForce('StolenVehicle', [], 'yes', 'nobody')).toBe(true);
    expect(asksForce('StolenVehicle', ['240'], '', 'nobody')).toBe(false);
  });

  it('is not filled in beside another offense’s charge', () => {
    expect(whyNoOffense('StolenVehicle', page(), { ...ctx, noOffense: true })).toBe('charge');
  });
});

describe('the vehicle in the one save', () => {
  it('is nothing without a vehicle', () => {
    expect(vehicleParts(noCrimeAnswers, roles)).toBeUndefined();
    expect(
      missingVehicleRole(noCrimeAnswers, { stolen: undefined, recovered: undefined, victimVehicle: undefined }),
    ).toBe(undefined);
  });

  it('is on file by its id, with its value, and found again on a day at a place', () => {
    const a = page({
      tookVehicle: 'yes',
      vehicleValue: '$18,500',
      vehicleFound: 'yes',
      foundOn: '2026-12-28',
      foundLocationId: 'loc-1',
    });
    const parts = vehicleParts(a, roles);
    expect(parts?.vehicles).toEqual([{ ref: 'vehicle', vehicleId: 'veh-1', roles: [] }]);
    expect(parts?.property[0]?.roles).toEqual([
      { roleId: 'r-7', facts: { value: 18500, isValueUnknown: false } },
      {
        roleId: 'r-5',
        involvedOn: '2026-12-28',
        facts: { value: 18500, isValueUnknown: false, locationId: 'loc-1' },
      },
    ]);
    // An item that names the vehicle says nothing of its make: the vehicle's own record does.
    expect(parts?.property[0]?.new?.details).toMatchObject({ make: null, model: null, isIdentifiable: false });
  });

  it('is on the report in a role where nobody took it, with no item, and no day it was found', () => {
    const parts = vehicleParts(page({ tookVehicle: 'no', vehicleFound: 'yes', foundOn: '2026-12-28' }), roles);
    expect(parts?.property).toEqual([]);
    expect(parts?.vehicles[0]?.roles).toEqual([{ roleId: 'r-victim' }]);
  });

  it('of a trailer is an item with its own words, since it names no vehicle', () => {
    const trailer = page({
      vehicleKind: 'Trailer',
      tookVehicle: 'yes',
      vehicleOnFile: { ...camry, make: 'Big Tex', model: '70PI', color: 'Black' },
    });
    expect(vehicleParts(trailer, roles)?.property[0]?.new?.details).toMatchObject({
      propertyDescriptionCode: '78',
      make: 'Big Tex',
      model: '70PI',
      color: 'Black',
    });
    expect(vehicleParts(trailer, roles)?.property[0]?.roles?.[0]?.facts).toEqual({ value: null, isValueUnknown: true });
  });

  it('typed as new holds its plate, its VIN state, its kind and the answer to its question', () => {
    const typed = emptyVehicle({ plateNumber: 'KST 4821' });
    const parts = vehicleParts(
      page({
        vehicleOnFile: undefined,
        newVehicle: {
          ...typed,
          values: { ...typed.values, plateStateCode: 'TX', modelYear: '2019' },
          review: { reviewedMatchVehicleIds: ['veh-9'], notDuplicateReason: 'Another plate' },
        },
      }),
      roles,
    );
    const sent = parts?.vehicles[0]?.new;
    expect(sent?.details).toMatchObject({ vehicleTypeCode: 'Automobile', vinState: 'Unknown', modelYear: 2019 });
    expect(sent?.plate).toMatchObject({ number: 'KST 4821', stateCode: 'TX' });
    expect(sent).toMatchObject({ reviewedMatchVehicleIds: ['veh-9'], notDuplicateReason: 'Another plate' });
  });

  it('says which role the agency’s lists lack', () => {
    const none = { stolen: undefined, recovered: undefined, victimVehicle: undefined };
    expect(missingVehicleRole(page({ tookVehicle: 'yes' }), none)).toMatch(/property roles .* stolen/);
    const found = page({ tookVehicle: 'yes', vehicleFound: 'yes' });
    expect(missingVehicleRole(found, { ...none, stolen: 'r-7' })).toMatch(/recovered/);
    expect(missingVehicleRole(page({ tookVehicle: 'no' }), none)).toMatch(/vehicle roles/);
    expect(missingVehicleRole(page({ tookVehicle: 'yes' }), { ...none, stolen: 'r-7' })).toBeUndefined();
  });
});

describe('what is wrong with the vehicle', () => {
  const dates = { today: '2026-12-30', occurredOn: '2026-12-20' };
  const wrong = (a: Partial<VehicleAnswers>) => vehicleProblems(page(a), dates);

  it('is its kind, on any save, once there is a vehicle', () => {
    expect(wrong({ vehicleKind: '' })).toEqual({ vehicleKind: 'Choose what kind of vehicle it is.' });
    expect(wrong({ vehicleKind: '', vehicleOnFile: undefined })).toEqual({});
  });

  it('is a value with cents or beyond the limit, of a vehicle they took', () => {
    expect(wrong({ tookVehicle: 'yes', vehicleValue: '18.50' }).vehicleValue).toMatch(/whole dollars/);
    expect(wrong({ tookVehicle: 'yes', vehicleValue: '9'.repeat(12) }).vehicleValue).toMatch(/cannot be more than/);
    expect(wrong({ tookVehicle: 'yes', vehicleValue: '$18,500' })).toEqual({});
    expect(wrong({ tookVehicle: 'no', vehicleValue: '18.50' })).toEqual({});
  });

  it('is the day it was found: missing, to come, or before it was taken', () => {
    const found = { tookVehicle: 'yes', vehicleFound: 'yes' } as const;
    expect(wrong({ ...found }).foundOn).toBe('Enter the date the vehicle was found.');
    expect(wrong({ ...found, foundOn: '2026-12-31' }).foundOn).toBeTruthy();
    expect(wrong({ ...found, foundOn: '2026-12-01' }).foundOn).toBeTruthy();
    expect(wrong({ ...found, foundOn: '2026-12-28' })).toEqual({});
  });

  it('is what the index would refuse of a new vehicle', () => {
    const typed = emptyVehicle({ plateNumber: 'KST 4821' });
    const without = vehicleProblems(page({ vehicleOnFile: undefined, newVehicle: typed }), dates);
    expect(Object.keys(without)).toEqual(['plateStateCode']);
    const vin = emptyVehicle({ vin: '1HGCM82633A004353' });
    expect(Object.keys(vehicleProblems(page({ vehicleOnFile: undefined, newVehicle: vin }), dates))).toEqual([
      'vinOverrideReason',
    ]);
  });

  it('is said by the server on the vehicle’s own fields', () => {
    const errors = {
      'Vehicles[0].New.Details.Vin': ['A VIN has 17 characters.'],
      'Vehicles[0].New.Plate.Number': ['Too long.'],
      'People[0].New.Number': ['Not a vehicle’s.'],
    };
    expect(refusedVehicle(errors, vehicleServerFields)).toEqual({
      vin: 'A VIN has 17 characters.',
      plateNumber: 'Too long.',
    });
  });
});

describe('the vehicle in words', () => {
  it('is never its plate or its VIN, and leaves out the note after a make', () => {
    const typed = emptyVehicle({ plateNumber: 'KST4821', vin: '1HGCM82633A004352' });
    const words = vehicleWords(
      page({
        vehicleOnFile: undefined,
        newVehicle: { ...typed, makeLabel: 'Ford (also see Mercury)', colorLabel: 'Blue' },
      }),
      'Automobile',
    );
    expect(words).toEqual({ year: '', color: 'Blue', make: 'Ford', model: '', kind: 'Automobile' });
    expect(JSON.stringify(words)).not.toMatch(/KST|1HGCM/);
  });

  it('of one chosen in the question is what the index has', () => {
    const candidate = {
      vehicleId: 'veh-9',
      recordNumber: 9,
      modelYear: 2019,
      makeCode: 'TOYT',
      makeLabel: 'Toyota',
      model: null,
    };
    expect(onFileOf(candidate as never, 'A title', 'Truck')).toMatchObject({
      id: 'veh-9',
      year: '2019',
      make: 'Toyota',
      model: '',
      kind: 'Truck',
    });
  });

  it('is held by the page once anything of it is answered', () => {
    expect(holdsVehicle(noCrimeAnswers)).toBe(false);
    expect(holdsVehicle({ ...noCrimeAnswers, tookVehicle: 'no' })).toBe(true);
  });
});
