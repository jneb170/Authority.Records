// The Citations screens' routes. Filters, sort and page are search parameters, so a list view can be bookmarked,
// shared and restored with Back (the description search rides in the history entry's state instead). /citations/
// by-number/{n} serves links that know the record number (Blazor pages, other records) and replaces itself with the id
// route. A user who cannot read citations gets "Page not found" on each of them, or "Citations is switched off" where
// the agency has switched the module off (requireRead, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { CitationByNumberScreen, CitationScreen } from './CitationScreen';
import { CitationCreateScreen } from './CitationCreateScreen';
import { CitationListScreen } from './CitationListScreen';
import { citationListSearch, withDefaults } from './listSearch';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.citationRead, 'citations');

const list = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: (ctx) => {
    readable(ctx);
    return openList(ctx.context.queryClient, ctx.location, 'citations');
  },
  path: '/citations',
  validateSearch: citationListSearch,
  component: function CitationListRoute() {
    return <CitationListScreen params={withDefaults(list.useSearch())} />;
  },
});

// ?incident=<id>: opened from that incident, whose breadcrumb it shows. The by-number route passes it on.
const detailSearch = z.object({ incident: z.string().uuid().optional().catch(undefined) });

// A new citation needs citation.write, not citation.read, as the classic create does: a role that may create but not
// read reaches it. A static segment: the router ranks it before $citationId.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.citationWrite, 'citations'),
  path: '/citations/new',
  validateSearch: detailSearch,
  component: function CitationCreateRoute() {
    const { incident } = create.useSearch();
    return <CitationCreateScreen incidentId={incident} />;
  },
});

// A static segment: the router ranks it before $citationId.
const byNumber = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: readable,
  path: '/citations/by-number/$recordNumber',
  validateSearch: detailSearch,
  component: function CitationByNumberRoute() {
    const { recordNumber } = byNumber.useParams();
    const { incident } = byNumber.useSearch();
    return <CitationByNumberScreen recordNumber={recordNumber} incidentId={incident} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  beforeLoad: readable,
  path: '/citations/$citationId',
  validateSearch: detailSearch,
  component: function CitationRoute() {
    const { citationId } = detail.useParams();
    const { incident } = detail.useSearch();
    return <CitationScreen id={citationId} incidentId={incident} />;
  },
});

export const citationRoutes = [list, create, byNumber, detail] as const;
