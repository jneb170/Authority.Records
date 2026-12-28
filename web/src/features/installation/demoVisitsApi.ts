// Who has tried the public demo (roadmap 0.1; Modules.Records.UI/Api/InstallationApiEndpoints.cs), for Super: when, in which
// roles, from which address and roughly where that is. The visitors, or this project's own automatic checks of the site.
import { keepPreviousData, queryOptions } from '@tanstack/react-query';
import { z } from 'zod';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { usersSearch, withDefaults } from '../users/usersSearch';
import { utcInstant } from '../../time/zonedTime';

export type DemoVisit = components['schemas']['DemoVisitDto'];

/** The list's search parameters: nothing typed, so all three may live in the URL. */
export const demoVisitsSearch = usersSearch.extend({ checks: z.boolean().optional().catch(undefined) });

export type DemoVisitsSearch = z.infer<typeof demoVisitsSearch>;

export const demoVisitsParams = (s: DemoVisitsSearch) => ({ ...withDefaults(s), checks: s.checks ?? false });

export type DemoVisitsParams = ReturnType<typeof demoVisitsParams>;

/** Read again whenever the page opens: somebody may be trying it now. */
export const demoVisitsQuery = ({ page, size, checks }: DemoVisitsParams) =>
  queryOptions({
    queryKey: ['installation', 'demo-visits', { page, size, checks }],
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/installation/demo-visits', {
          params: { query: { automatic: checks, page, pageSize: size } },
          signal,
        }),
      ),
    placeholderData: keepPreviousData,
    staleTime: 0,
  });

/** The last sign of a visitor is written about once a minute and copied to the visit once a minute more. */
const STILL_HERE_MS = 5 * 60_000;

/** How long a visit lasted, from the demo button to the last thing done, or that it is still going on. */
export function stayed(visit: Pick<DemoVisit, 'startedUtc' | 'lastActiveUtc'>, now: number): string {
  const last = utcInstant(visit.lastActiveUtc);
  if (now - last < STILL_HERE_MS) return 'Here now';
  const minutes = Math.floor((last - utcInstant(visit.startedUtc)) / 60_000);
  if (minutes < 1) return 'Under a minute';
  if (minutes < 60) return minutes === 1 ? '1 minute' : `${minutes} minutes`;
  return `${Math.floor(minutes / 60)} h ${minutes % 60} min`;
}

/** "Plano, Texas, United States", with what is known; undefined when nothing is. A city named as its country is said once. */
export function placeOf(visit: Pick<DemoVisit, 'city' | 'region' | 'country'>): string | undefined {
  const parts = [visit.city, visit.region, visit.country].filter((p): p is string => Boolean(p));
  return parts.filter((p, i) => parts.indexOf(p) === i).join(', ') || undefined;
}
