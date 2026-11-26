// The city, state, ZIP and country section. Lengths and required fields are CreateLocationCommandValidator's.
import { z } from 'zod';
import { maxLength, requiredText } from './rules';

export const citySection = {
  id: 'city',
  title: 'City, state and ZIP',
  shape: {
    city: requiredText('Enter the city.', 100),
    stateId: z.string(),
    zip: maxLength(10),
    countryId: z.string(),
  },
  labels: {
    city: 'City',
    stateId: 'State',
    zip: 'ZIP',
    countryId: 'Country',
  },
  serverFields: {
    city: 'city',
    stateid: 'stateId',
    zip: 'zip',
    countryid: 'countryId',
  },
} as const;
