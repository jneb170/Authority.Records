// The city, state, ZIP, county and country section. Lengths are CreateLocationCommandValidator's and LocationRules'; whether the
// kind needs a city is locationForm.ts's (LocationRules.Check). The county is text: a court's venue and state reports ask for it (D5).
import { z } from 'zod';
import { maxLength } from './rules';

export const citySection = {
  id: 'city',
  shape: {
    city: maxLength(100),
    stateId: z.string(),
    zip: maxLength(10),
    county: maxLength(100),
    countryId: z.string(),
  },
  labels: {
    city: 'City',
    stateId: 'State',
    zip: 'ZIP',
    county: 'County',
    countryId: 'Country',
  },
  serverFields: {
    city: 'city',
    stateid: 'stateId',
    zip: 'zip',
    county: 'county',
    countryid: 'countryId',
  },
} as const;
