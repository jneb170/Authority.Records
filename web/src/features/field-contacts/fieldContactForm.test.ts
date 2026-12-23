import {
  asksReason,
  contactValues,
  emptyContact,
  emptyPerson,
  emptyVehicle,
  fieldContactSchema,
  lineErrors,
  nextRole,
  offeredActions,
  serverField,
  toDetails,
  type FieldContactValues,
  type FormContext,
} from './fieldContactForm';
import { contact, contactOptions } from './testData';

const ctx: FormContext = {
  zone: 'America/Chicago',
  modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' },
  stopHasOwnReason: true,
  locationHidden: false,
};
const stored = contact({
  persons: [
    {
      lineId: 'p1',
      nameId: 'n1',
      role: 'Contacted',
      snapshot: { displayName: 'Doe, Jo', dateOfBirth: '1990-01-02' },
      vehicleNumber: 2,
    },
    { lineId: 'p2', role: 'Companion', nameWithheld: true, pseudonym: 'Victim 1', descriptionAtTime: 'Red cap' },
  ] as never,
  vehicles: [
    { lineId: 'v1', plateNumber: 'ABC123', plateStateCode: 'TX' },
    { lineId: 'v2', vehicleHidden: true },
  ] as never,
  actions: [{ actionId: 'a1', label: 'Frisk', basis: 'A bulge.' }] as never,
});
const values = (change: Partial<FieldContactValues> = {}): FieldContactValues => ({
  ...contactValues(stored),
  ...change,
});
const problems = (v: FieldContactValues, c: Partial<FormContext> = {}) => {
  const r = fieldContactSchema({ ...ctx, ...c }).safeParse(v);
  return r.success ? [] : r.error.issues.map((i) => i.path.join('.'));
};

describe('the rules that need no server', () => {
  it('takes a contact as it stands', () => expect(problems(values())).toEqual([]));

  it('asks for the kind, the reason, the time, the place and somebody or something', () => {
    expect(
      problems(values({ kind: '', reasonId: '', contactedAt: '', locationId: null, persons: [], vehicles: [] })),
    ).toEqual(['kind', 'contactedAt', 'locationId', 'persons']);
    // The reason once there is a kind, since it is on the form only then.
    expect(problems(values({ reasonId: '' }))).toEqual(['reasonId']);
  });

  it('asks no reason of a stop, whose reason is among the state’s questions (A7)', () => {
    expect(problems(values({ kind: 'MotorVehicleStop', reasonId: '' }))).toEqual([]);
    expect(asksReason('MotorVehicleStop', ctx)).toBe(false);
    // Where the state asks nothing of a stop, the agency's own reasons are offered.
    expect(asksReason('MotorVehicleStop', { stopHasOwnReason: false })).toBe(true);
    expect(asksReason('Detention', ctx)).toBe(true);
  });

  it('does not say a place is missing that the reader is not shown', () => {
    expect(problems(values({ locationId: null }), { locationHidden: true })).toEqual([]);
  });

  it('holds the times to their order, the clock and the hour the clocks skip', () => {
    expect(problems(values({ endedAt: '2026-11-20T13:00' }))).toEqual(['endedAt']);
    expect(problems(values({ contactedAt: '2999-01-01T00:00' }))).toEqual(['contactedAt']);
    expect(problems(values({ contactedAt: '2026-03-08T02:30' }))).toEqual(['contactedAt']);
    expect(problems(values({ contactedAt: '2026-11-01T01:30' }))).toEqual(['contactedAtChoice']);
  });

  it('asks a description of a person nobody identified, and an age range the right way round', () => {
    const nobody = { ...emptyPerson('Contacted'), estimatedAgeLow: '40', estimatedAgeHigh: '30' };
    expect(problems(values({ persons: [nobody] }))).toEqual([
      'persons.0.descriptionAtTime',
      'persons.0.estimatedAgeHigh',
    ]);
  });

  it('asks a plate or a description of a vehicle that is not from the index, and takes each once', () => {
    const bare = emptyVehicle('TX');
    const chosen = { ...emptyVehicle(''), vehicleId: 'x' };
    expect(problems(values({ vehicles: [bare] }))).toEqual(['vehicles.0.plateNumber']);
    expect(problems(values({ vehicles: [chosen, { ...chosen, key: 'other' }] }))).toEqual(['vehicles.1.plateNumber']);
  });
});

it('begins a new contact now, in the hour it is when the clocks repeat one', () => {
  const at = (iso: string) => emptyContact(ctx.zone, Date.parse(iso));
  expect(at('2026-11-20T20:05:30Z')).toMatchObject({ contactedAt: '2026-11-20T14:05', contactedAtChoice: undefined });
  expect(at('2026-11-01T06:30:00Z')).toMatchObject({ contactedAt: '2026-11-01T01:30', contactedAtChoice: 'earlier' });
  expect(at('2026-11-01T07:30:00Z')).toMatchObject({ contactedAt: '2026-11-01T01:30', contactedAtChoice: 'later' });
});

describe('what is sent', () => {
  it('sends an untouched contact back as it was read, its hidden lines by their ids', () => {
    const sent = toDetails(values(), ctx, { stored });
    expect(sent.contactedAt).toBe(stored.contactedAt);
    expect(sent.officers).toBeNull();
    expect(sent.persons).toEqual([
      expect.objectContaining({ lineId: 'p1', nameId: 'n1', vehicleNumber: 2 }),
      expect.objectContaining({ lineId: 'p2', nameId: null, descriptionAtTime: 'Red cap', vehicleNumber: null }),
    ]);
    expect(sent.vehicles?.[1]).toMatchObject({ lineId: 'v2', vehicleId: null, plateNumber: null });
  });

  it('sends a withheld vehicle back by its line, saying so, and asks no plate of it', () => {
    const [first, second] = values().vehicles;
    if (!first || !second) throw new Error('Two vehicles');
    const withheld = {
      ...second,
      hidden: true,
      vehicleWithheld: true,
      vehicleId: null,
      plateNumber: '',
      plateStateCode: '',
      description: '',
    };
    const v = values({ vehicles: [first, withheld] });
    expect(problems(v)).toEqual([]);
    const sent = toDetails(v, ctx, { stored }).vehicles ?? [];
    expect(sent[1]).toMatchObject({
      lineId: 'v2',
      vehicleId: null,
      plateNumber: null,
      plateStateCode: null,
      vehicleWithheld: true,
    });
    expect(sent[0]).toMatchObject({ vehicleWithheld: false });
  });

  it('keeps a person in their vehicle when an earlier one is taken off', () => {
    const v = values();
    expect(toDetails({ ...v, vehicles: v.vehicles.slice(1) }, ctx).persons?.[0]?.vehicleNumber).toBe(1);
    expect(toDetails({ ...v, vehicles: v.vehicles.slice(0, 1) }, ctx).persons?.[0]?.vehicleNumber).toBeNull();
  });

  it('sends no agency reason of a contact made a stop, whose reason is the state’s question', () => {
    expect(values().reasonId).toBe('r1');
    expect(toDetails(values({ kind: 'MotorVehicleStop' }), ctx, { stored }).reasonId).toBeNull();
    // One a stop was recorded with stays, and where the state asks nothing it is the stop's reason.
    const stop = { ...stored, kind: 'MotorVehicleStop' as const };
    expect(toDetails(values({ kind: 'MotorVehicleStop' }), ctx, { stored: stop }).reasonId).toBe('r1');
    const elsewhere = { ...ctx, stopHasOwnReason: false };
    expect(toDetails(values({ kind: 'MotorVehicleStop' }), elsewhere, { stored }).reasonId).toBe('r1');
  });

  it('sends no state without a plate, and no estimated age of a person whose birth date is known', () => {
    const v = values({ vehicles: [{ ...emptyVehicle('tx'), description: 'Red pickup' }] });
    const [p] = v.persons;
    const sent = toDetails({ ...v, persons: p ? [{ ...p, estimatedAgeLow: '20' }] : [] }, ctx);
    expect(sent.vehicles?.[0]).toMatchObject({ plateStateCode: null, description: 'Red pickup' });
    expect(sent.persons?.[0]?.estimatedAgeLow).toBeNull();
  });
});

it('names the first person of a stop its driver, and elsewhere the one contacted', () => {
  expect(nextRole('MotorVehicleStop', [])).toBe('Driver');
  expect(nextRole('MotorVehicleStop', [{ role: 'Driver' }])).toBe('Passenger');
  expect(nextRole('Detention', [])).toBe('Contacted');
  expect(nextRole('Detention', [{ role: 'Contacted' }])).toBe('Companion');
});

it('offers an action the agency has retired only where the contact has it', () => {
  const retired = contact({ actions: [{ actionId: 'old', label: 'Pat down', basis: 'Seen.' }] as never });
  expect(offeredActions(contactOptions()).map((a) => a.id)).toEqual(['a1', 'a2']);
  expect(offeredActions(contactOptions(), retired)).toContainEqual({ id: 'old', label: 'Pat down', needsBasis: true });
});

it('places the server’s errors on their fields and lines', () => {
  expect(serverField('Details.LocationId')).toBe('locationId');
  expect(serverField('Details.Persons[1].NameId')).toBe('persons.1.role');
  expect(serverField('Details.Vehicles[0].LineId')).toBe('vehicles.0.plateNumber');
  expect(serverField('Details.Actions[2]')).toBe('actions.2.basis');
  expect(serverField('StopData.Result')).toBeUndefined();
  expect(lineErrors({ persons: [undefined, { descriptionAtTime: { message: 'Describe them.' } }] })).toEqual({
    errors: { 'persons.1.descriptionAtTime': { message: 'Describe them.' } },
    labels: { 'persons.1.descriptionAtTime': 'Person 2, description' },
  });
});
