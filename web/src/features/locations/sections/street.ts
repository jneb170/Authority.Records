// The street address section: number, directions, street name and type, apartment or suite.
// Lengths and required fields are CreateLocationCommandValidator's (UpdateLocationDetailsCommandValidator has the same).
import { z } from 'zod';
import { maxLength, requiredText } from './rules';

export const streetSection = {
  id: 'street',
  title: 'Street address',
  shape: {
    streetNumber: maxLength(20),
    preDirectionId: z.string(),
    streetAddress: requiredText('Enter the street name.', 200),
    streetTypeId: z.string(),
    postDirectionId: z.string(),
    aptSuite: maxLength(50),
  },
  labels: {
    streetNumber: 'Street #',
    preDirectionId: 'Pre-direction',
    streetAddress: 'Street name',
    streetTypeId: 'Street type',
    postDirectionId: 'Post-direction',
    aptSuite: 'Apt / suite',
  },
  serverFields: {
    streetnumber: 'streetNumber',
    predirectionid: 'preDirectionId',
    streetaddress: 'streetAddress',
    streettypeid: 'streetTypeId',
    postdirectionid: 'postDirectionId',
    aptsuite: 'aptSuite',
  },
} as const;
