// The street: number, directions, street name and type, and the unit with what it numbers (roadmap 1.12, D5).
// Lengths are CreateLocationCommandValidator's; whether the kind needs a street is locationForm.ts's (LocationRules.Check).
import { z } from 'zod';
import { maxLength } from './rules';

/** LocationUnitTypes (the USPS abbreviations), as a select's options. */
export const unitTypes = [
  { id: 'APT', label: 'Apartment' },
  { id: 'STE', label: 'Suite' },
  { id: 'UNIT', label: 'Unit' },
  { id: 'LOT', label: 'Lot' },
  { id: 'BLDG', label: 'Building' },
  { id: 'FL', label: 'Floor' },
  { id: 'RM', label: 'Room' },
  { id: 'SPC', label: 'Space' },
  { id: 'TRLR', label: 'Trailer' },
];

export const streetSection = {
  id: 'street',
  shape: {
    streetNumber: maxLength(20),
    preDirectionId: z.string(),
    streetAddress: maxLength(200),
    streetTypeId: z.string(),
    postDirectionId: z.string(),
    unitType: z.string(),
    aptSuite: maxLength(50),
  },
  labels: {
    streetNumber: 'Street #',
    preDirectionId: 'Pre-direction',
    streetAddress: 'Street name',
    streetTypeId: 'Street type',
    postDirectionId: 'Post-direction',
    unitType: 'Unit type',
    aptSuite: 'Apt / suite',
  },
  serverFields: {
    streetnumber: 'streetNumber',
    predirectionid: 'preDirectionId',
    streetaddress: 'streetAddress',
    streettypeid: 'streetTypeId',
    postdirectionid: 'postDirectionId',
    unittype: 'unitType',
    aptsuite: 'aptSuite',
  },
} as const;
