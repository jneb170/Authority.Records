// What stands at the location (roadmap 1.12, D17): the premise type, a NIBRS location type code, and the floors (LocationRules).
import { z } from 'zod';

export const premisesSection = {
  id: 'premises',
  shape: {
    premiseTypeCode: z.string(),
    floors: z
      .string()
      .refine((v) => !v.trim() || (/^\s*\d+\s*$/.test(v) && Number(v) <= 200), 'Enter a whole number from 0 to 200.'),
  },
  labels: { premiseTypeCode: 'Premise type', floors: 'Floors' },
  serverFields: { premisetypecode: 'premiseTypeCode', floors: 'floors' },
} as const;
