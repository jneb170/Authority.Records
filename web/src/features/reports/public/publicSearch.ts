// What the prepare screens start from, as URL search parameters, so a correction can link to the same day or the same
// table and period: a blotter's `date` (an agency-local date), and a table's `table` (a catalogue key), `period` (Month,
// Quarter or Year) and `start` (its first day). Codes and dates only, never text about a person. Every value is
// optional and a bad one falls back to its default. Nothing here prepares anything: Prepare does, when pressed.
import { z } from 'zod';

const isoDate = /^\d{4}-\d{2}-\d{2}$/;
const tableKey = /^[a-z0-9-]{1,64}$/;

export const blotterSearch = z.object({
  date: z.string().regex(isoDate).optional().catch(undefined),
});

export type BlotterSearch = z.infer<typeof blotterSearch>;

export const statisticsSearch = z.object({
  table: z.string().regex(tableKey).optional().catch(undefined),
  period: z.enum(['Month', 'Quarter', 'Year']).optional().catch(undefined),
  start: z.string().regex(isoDate).optional().catch(undefined),
});

export type StatisticsSearch = z.infer<typeof statisticsSearch>;
