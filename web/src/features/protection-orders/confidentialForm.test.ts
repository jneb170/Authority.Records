// The confidential details' form model: one row per protected person and place on the order, the save's body for the
// order as it stands after a correction, and the server's field names on the form's fields.
import { anOrder } from './testOrder';
import {
  confidentialServerField,
  confidentialValues,
  toConfidentialBody,
  type ConfidentialDetails,
} from './confidentialForm';

const details: ConfidentialDetails = {
  protectionOrderId: 'o1',
  contacts: [
    {
      partyId: 'p2',
      address: {
        street: '9 Hidden Way',
        city: 'Springfield',
        state: 'TX',
        zip: null,
        county: 'Collin',
        countyCode: '085',
        isEmpty: false,
      },
      phone: '555-0100',
      workplaceName: null,
      workplaceAddress: null,
      childCareOrSchool: null,
    },
  ],
  places: [],
  advisories: [],
  restrainedAddress: null,
  servicePlaces: [],
};

describe('the confidential details form', () => {
  it('has a row for every protected person, with what was recorded and blanks for the rest', () => {
    const v = confidentialValues(anOrder(), details);
    expect(v.contacts).toHaveLength(1);
    expect(v.contacts[0]).toMatchObject({ partyId: 'p2', phone: '555-0100', workplaceName: '' });
    expect(v.contacts[0]?.home).toMatchObject({ street: '9 Hidden Way', countyCode: '085' });
    expect(confidentialValues(anOrder(), undefined).contacts[0]?.phone).toBe('');
  });

  it('sends blanks as null, keeps the county code, and leaves out a person the correction removed', () => {
    const v = confidentialValues(anOrder(), details);
    const body = toConfidentialBody(v, anOrder());
    expect(body.contacts).toEqual([
      {
        partyId: 'p2',
        address: {
          street: '9 Hidden Way',
          city: 'Springfield',
          state: 'TX',
          zip: null,
          county: 'Collin',
          countyCode: '085',
        },
        phone: '555-0100',
        workplaceName: null,
        workplaceAddress: null,
        childCareOrSchool: null,
      },
    ]);
    const removed = anOrder({ parties: anOrder().parties.filter((p) => p.role === 'Restrained') });
    expect(toConfidentialBody(v, removed).contacts).toEqual([]);
  });

  it('puts the server’s field names on the form’s fields', () => {
    expect(confidentialServerField('Contacts[0].Phone')).toBe('contacts.0.phone');
    expect(confidentialServerField('Contacts[1].Address.Street')).toBe('contacts.1.home.street');
    expect(confidentialServerField('Contacts[0].WorkplaceAddress.Zip')).toBe('contacts.0.work.zip');
    expect(confidentialServerField('Places[2].Description')).toBe('places.2.description');
    expect(confidentialServerField('Contacts')).toBeUndefined();
  });
});
