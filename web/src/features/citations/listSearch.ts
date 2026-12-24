// The Citations list's search parameters: validated, every one optional, a bad value falling back to its default.
// The description search is not one of them: the API takes it in a POST body so typed text is never in an address, and
// the screen keeps it in the history entry's state instead, so Back still restores it (spec, "List").
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { CitationSort, type CitationListParams } from './api';
import { everythingParam } from '../../lists/listSettings';

const date = z
  .string()
  .regex(/^\d{4}-\d{2}-\d{2}$/)
  .optional()
  .catch(undefined);

export const citationListSearch = z.object({
  ...everythingParam,
  from: date,
  to: date,
  // ?issued=correction: issued citations that lack an element (the classic home linked here with it, so a saved link
  // or a redirected classic address may carry it).
  issued: z.enum(['issued', 'pending', 'correction']).optional().catch(undefined),
  stopDataMissing: z.boolean().optional().catch(undefined),
  sort: z
    .enum(Object.values(CitationSort) as [string, ...string[]])
    .optional()
    .catch(undefined),
  desc: z.boolean().optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

/** The list's defaults: newest record first, 50 a page (ListPaging.DefaultPageSize), as on the classic list. */
export function withDefaults(s: z.infer<typeof citationListSearch>): CitationListParams {
  return {
    ...s,
    sort: s.sort ?? CitationSort.recordNumber,
    desc: s.desc ?? true,
    page: s.page ?? 1,
    size: s.size ?? 50,
  };
}

/** The Issued filter's options, as the classic list has them. */
export const issuedOptions = [
  { id: '', label: 'Any' },
  { id: 'issued', label: 'Issued' },
  { id: 'pending', label: 'Pending' },
  { id: 'correction', label: 'Issued, needs correction' },
] as const;

/** GetCitationsPageQueryValidator: the description search is at most 200 characters. */
export const descriptionMaxLength = 200;

declare module '@tanstack/history' {
  interface HistoryState {
    /** The list's description search, kept in the history entry rather than the URL. */
    citationDescription?: string;
    /** The record number of a citation just created, shown on its record ("Citation #n created."). */
    citationCreated?: number;
    /** A citation just deleted from its record, so the list can say so and offer Undo (never the URL). */
    citationDeleted?: { id: string; recordNumber: number };
  }
}
