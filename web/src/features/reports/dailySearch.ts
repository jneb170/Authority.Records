// The daily activity report's date or shift as URL search parameters: `date` (an agency-local date), or `from` and `to`
// (wall-clock times in the agency's zone, as GET /reports/daily-activity reads them). Every value is optional and a bad
// one falls back to its default: no date is yesterday (the server's default, D15).
import { z } from 'zod';
import type { DailyWindow } from './api';

const isoDate = /^\d{4}-\d{2}-\d{2}$/;
const wallTime = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/;

export const dailySearch = z.object({
  date: z.string().regex(isoDate).optional().catch(undefined),
  from: z.string().regex(wallTime).optional().catch(undefined),
  to: z.string().regex(wallTime).optional().catch(undefined),
});

export type DailySearch = z.infer<typeof dailySearch>;

/** What the screen asks for: the shift when both ends are given, else the date (yesterday when none). */
export function toDailyWindow(s: DailySearch): DailyWindow {
  if (s.from && s.to) return { from: s.from, to: s.to };
  return s.date ? { date: s.date } : {};
}
