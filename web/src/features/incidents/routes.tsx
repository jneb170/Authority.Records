// The incident screens' routes. Filters, sort and page are search parameters, so a list view can be bookmarked,
// shared and restored with Back. A user who cannot read incidents (the module switched off, or incident.read not in
// their role) gets "Page not found" on every one of them (requireRead, layout/areas.ts).
import { createRoute, notFound } from '@tanstack/react-router';
import { agencySettingsQuery } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { z } from 'zod';
import { IncidentByNumberScreen } from './IncidentByNumberScreen';
import { IncidentCreateScreen } from './IncidentCreateScreen';
import { IncidentListScreen } from './IncidentListScreen';
import { IncidentScreen } from './IncidentScreen';
import { EntryScreen } from './entry/EntryScreen';
import { WhatHappenedScreen } from './entry/WhatHappenedScreen';
import { listSearch, withDefaults } from './listSearch';
import { RecordsCheckScreen } from './RecordsCheckScreen';
import { recordsCheckSearch } from './recordsCheckSearch';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.incidentRead, 'incidents');

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/incidents',
  beforeLoad: (ctx) => {
    readable(ctx);
    return openList(ctx.context.queryClient, ctx.location, 'incidents');
  },
  validateSearch: listSearch,
  component: function IncidentListRoute() {
    return <IncidentListScreen params={withDefaults(list.useSearch())} />;
  },
});

// A new incident needs incident.write, as the classic create page did (classic retirement A1, finding 12): a role that
// may create but not read reaches it, and one that may only read does not.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/incidents/new',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.incidentWrite, 'incidents'),
  // The call it is started from (roadmap 1G.0, D12): its id, never its number.
  validateSearch: z.object({ call: z.guid().optional().catch(undefined) }),
  component: function IncidentCreateRoute() {
    const { call } = create.useSearch();
    // Another call, or none, is another report: what was typed for the first is not carried into it.
    return <IncidentCreateScreen key={call ?? ''} callId={call} />;
  },
});

// "What happened?" (roadmap 4.13, entry by type, E7): where New leads. The agency's list of reports to start from, with the
// blank report below it; the same permission as the create, and the call carried on to whichever is chosen.
const start = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/incidents/start',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.incidentWrite, 'incidents'),
  validateSearch: z.object({ call: z.guid().optional().catch(undefined) }),
  component: function WhatHappenedRoute() {
    const { call } = start.useSearch();
    return <WhatHappenedScreen key={call ?? ''} callId={call} />;
  },
});

// A type's entry page (E9): the type by its id, and the call the report is started from carried on. A type that is off,
// or whose pattern has no page yet, leads on to the list or the blank report from the screen itself.
const entry = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/incidents/start/$typeId',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.incidentWrite, 'incidents'),
  validateSearch: z.object({ call: z.guid().optional().catch(undefined) }),
  component: function EntryRoute() {
    const { typeId } = entry.useParams();
    const { call } = entry.useSearch();
    // Another type or another call is another report: nothing typed for the first is carried into it.
    return <EntryScreen key={`${typeId} ${call ?? ''}`} typeId={typeId} callId={call} />;
  },
});

// ?edit=1 (or true) opens the editor editing: it takes the lock on arrival, as the classic page's ?autoModify=true. The
// by-number route carries it on (the classic address's redirect writes it, classic retirement B4).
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
  beforeLoad: readable,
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
  beforeLoad: readable,
  validateSearch: detailSearch,
  component: function IncidentByNumberRoute() {
    const { recordNumber } = byNumber.useParams();
    const { edit } = byNumber.useSearch();
    return <IncidentByNumberScreen recordNumber={recordNumber} edit={edit === true} />;
  },
});

// Records' list of approved reports to check (post-MVP item 14): for who may check and read incidents, and only while
// the agency has the check on. Off means off: the address is then not found, as the server's list is (404).
const recordsCheck = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/incidents/records-check',
  beforeLoad: async ({ context }) => {
    requireRead(context.user, Permissions.incidentRead, 'incidents');
    requireRead(context.user, Permissions.incidentRecordsCheck);
    // A refused or failed read of the settings shows nothing either: the page can't say the check is on.
    const settings = await context.queryClient.ensureQueryData(agencySettingsQuery).catch(() => undefined);
    if (!settings?.recordsReviewOn) throw notFound();
  },
  validateSearch: recordsCheckSearch,
  component: function RecordsCheckRoute() {
    return <RecordsCheckScreen search={recordsCheck.useSearch()} />;
  },
});

export const incidentRoutes = [list, create, start, entry, recordsCheck, byNumber, detail] as const;
