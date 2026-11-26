// The incident screens' routes. Filters, sort and page are search parameters, so a list view can be bookmarked,
// shared and restored with Back.
import { createRoute } from '@tanstack/react-router';
import { pageSizes } from '../../components/Pager';
import { signedInRoute } from '../../routes/base';
import { z } from 'zod';
import { IncidentByNumberScreen } from './IncidentByNumberScreen';
import { IncidentCreateScreen } from './IncidentCreateScreen';
import { IncidentListScreen } from './IncidentListScreen';
import { IncidentScreen } from './IncidentScreen';
import { IncidentSort, type IncidentListParams } from './api';

// Every parameter is optional in the URL (a bare /incidents is valid); a bad value falls back to its default.
const listSearch = z.object({
  // A typed or bookmarked ?q=12345 arrives as a number; it is still an incident number to search for.
  q: z.union([z.string(), z.number()]).transform(String).optional().catch(undefined),
  status: z.string().optional().catch(undefined),
  from: z
    .string()
    .regex(/^\d{4}-\d{2}-\d{2}$/)
    .optional()
    .catch(undefined),
  to: z
    .string()
    .regex(/^\d{4}-\d{2}-\d{2}$/)
    .optional()
    .catch(undefined),
  sort: z
    .enum(Object.values(IncidentSort) as [string, ...string[]])
    .optional()
    .catch(undefined),
  desc: z.boolean().optional().catch(undefined),
  deleted: z.boolean().optional().catch(undefined),
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});

/** The list's defaults: newest first, 50 a page (ListPaging.DefaultPageSize), as on the classic list. */
function withDefaults(s: z.infer<typeof listSearch>): IncidentListParams {
  return { ...s, sort: s.sort ?? IncidentSort.created, desc: s.desc ?? true, page: s.page ?? 1, size: s.size ?? 50 };
}

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/incidents',
  validateSearch: listSearch,
  component: function IncidentListRoute() {
    return <IncidentListScreen params={withDefaults(list.useSearch())} />;
  },
});

const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/incidents/new',
  component: IncidentCreateScreen,
});

// ?edit=1 (or true) opens the editor editing: it takes the lock on arrival, as the classic page's ?autoModify=true.
const detailSearch = z.object({
  edit: z
    .union([z.boolean(), z.literal(1), z.literal('1')])
    .transform(Boolean)
    .optional()
    .catch(undefined),
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/incidents/$incidentId',
  validateSearch: detailSearch,
  component: function IncidentRoute() {
    const { incidentId } = detail.useParams();
    const { edit } = detail.useSearch();
    return <IncidentScreen id={incidentId} startEditing={edit === true} />;
  },
});

const byNumber = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/incidents/by-number/$recordNumber',
  component: function IncidentByNumberRoute() {
    const { recordNumber } = byNumber.useParams();
    return <IncidentByNumberScreen recordNumber={recordNumber} />;
  },
});

export const incidentRoutes = [list, create, byNumber, detail] as const;
