// The order form's own rules (each mirrors a server rule it names) and the bodies it sends.
import {
  emptyOrder,
  emptyParty,
  orderFormSchema,
  serverField,
  toCreateBody,
  toDetails,
  type OrderFormValues,
} from './orderForm';

function complete(overrides: Partial<OrderFormValues> = {}): OrderFormValues {
  return {
    ...emptyOrder('2026-11-27'),
    typeId: 't1',
    issuingCourtName: '  Magistrate, Precinct 2 ',
    issuedOn: '2026-11-26',
    restrained: emptyParty('n1', 'ROE, RAY'),
    protectedParties: [emptyParty('n2', 'DOE, JANE')],
    expiresOn: '2027-01-15',
    ...overrides,
  };
}

const errorsOf = (v: OrderFormValues) => {
  const result = orderFormSchema.safeParse(v);
  return result.success ? [] : result.error.issues.map((i) => `${i.path.join('.')}: ${i.message}`);
};

describe('the order form', () => {
  it('accepts a complete order', () => {
    expect(errorsOf(complete())).toEqual([]);
  });

  it('asks for the type, the court, the issue date, the restrained person and a protected person', () => {
    const errors = errorsOf({ ...emptyOrder('2026-11-27'), expiresOn: '' });
    expect(errors).toEqual(
      expect.arrayContaining([
        "typeId: Choose the order's type.",
        'issuingCourtName: The issuing court is required.',
        'issuedOn: The issue date is required.',
        'restrained: Choose the restrained person from the name index.',
        'protectedParties: Add the protected person from the name index.',
        'expiresOn: An expiry date is required when the order states one.',
      ]),
    );
  });

  it('refuses one person on both sides, an effective date before issue, and an expiry not after issue', () => {
    expect(errorsOf(complete({ protectedParties: [emptyParty('n1', 'ROE, RAY')] }))).toContain(
      'protectedParties: A person may be named on an order only once.',
    );
    expect(errorsOf(complete({ effectiveOn: '2026-11-25' }))).toContain(
      'effectiveOn: It cannot take effect before it was issued.',
    );
    expect(errorsOf(complete({ expiresOn: '2026-11-26' }))).toContain(
      'expiresOn: The expiry date must be after the issue date.',
    );
    expect(errorsOf(complete({ expiryKind: 'NotStated', expiresOn: '' }))).toEqual([]);
  });

  it('wants a distance’s unit, and a court ORI of nine characters', () => {
    const place = {
      placeId: null,
      kind: 'Residence' as const,
      minimumDistance: '500',
      distanceUnit: '',
      descriptionOmittedByCourt: false,
    };
    expect(errorsOf(complete({ places: [place] }))).toContain(
      'places.0.distanceUnit: Choose the unit of the distance.',
    );
    expect(errorsOf(complete({ issuingCourtOri: 'TX123' }))).toContain('issuingCourtOri: A court ORI is 9 characters.');
  });
});

describe('the bodies it sends', () => {
  it('sends every field, blanks as null, the restrained person first, and the expiry as the API takes it', () => {
    const body = toCreateBody(
      complete({
        expiresAtTime: '17:00',
        conditions: [{ conditionId: 'c1', appliesTo: 'RestrainedPerson', details: '' }],
        places: [
          {
            placeId: null,
            kind: 'Residence',
            minimumDistance: '500',
            distanceUnit: 'Feet',
            descriptionOmittedByCourt: false,
          },
        ],
      }),
    );
    expect(body.details.issuingCourtName).toBe('Magistrate, Precinct 2');
    expect(body.details.judgeName).toBeNull();
    expect(body.details.effectiveOn).toBeNull();
    expect(body.details.restrainedAddress).toBeNull();
    expect(body.details.parties?.map((p) => [p.role, p.nameId])).toEqual([
      ['Restrained', 'n1'],
      ['Protected', 'n2'],
    ]);
    expect(body.details.conditions?.[0]?.details).toBeNull();
    expect(body.details.places?.[0]).toEqual(expect.objectContaining({ minimumDistance: 500, distanceUnit: 'Feet' }));
    expect(body.expiry).toEqual({ kind: 'Date', expiresOn: '2027-01-15', expiresAtTime: '17:00:00' });
  });

  it('never sends a withheld restrained address, so the server keeps the stored one', () => {
    const v = complete({ restrainedStreet: '1 Main St', restrainedCity: 'Austin' });
    expect(toDetails(v).restrainedAddress?.street).toBe('1 Main St');
    expect(toDetails(v, true).restrainedAddress).toBeNull();
  });

  it('sends the stored county code back while the county is unchanged, and drops it when the county changes', () => {
    const stored = {
      street: '1 Main St',
      city: 'Austin',
      state: 'TX',
      zip: null,
      county: 'Travis',
      countyCode: '227',
      isEmpty: false,
    };
    const same = complete({ restrainedStreet: '1 Main St', restrainedCity: 'Austin', restrainedCounty: ' travis ' });
    expect(toDetails(same, false, stored).restrainedAddress?.countyCode).toBe('227');
    const moved = complete({ restrainedStreet: '1 Main St', restrainedCity: 'Austin', restrainedCounty: 'Williamson' });
    expect(toDetails(moved, false, stored).restrainedAddress?.countyCode).toBeNull();
    expect(toDetails(same).restrainedAddress?.countyCode).toBeNull();
  });

  it('puts the server’s field names on the form’s fields', () => {
    expect(serverField('Details.IssuingCourtName')).toBe('issuingCourtName');
    expect(serverField('Details.RestrainedAddress.Zip')).toBe('restrainedZip');
    expect(serverField('Details.Conditions[2].Details')).toBe('conditions.2.details');
    expect(serverField('Expiry.ExpiresOn')).toBe('expiresOn');
    expect(serverField('Details.Parties')).toBe('protectedParties');
    expect(serverField('Something.Else')).toBeUndefined();
  });
});
