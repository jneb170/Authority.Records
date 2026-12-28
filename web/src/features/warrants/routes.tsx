// The warrant screens' routes. The list's codes, sort and page are search parameters, so a list can be bookmarked,
// shared and restored with Back; a warrant, court case or record number is never one (it rides in the history entry's
// state, components/typedSearch.ts). A user who cannot read warrants gets "Page not found" on every one of them; where
// the agency has switched the module off, the page says so instead (requireRead with ModuleCatalog's key,
// layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { dropTypedFromAddress, urlSearchWithout } from '../../components/typedSearch';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { ValidationWorklistScreen } from './ValidationWorklistScreen';
import { WarrantCreateScreen } from './WarrantCreateScreen';
import { WarrantListScreen } from './WarrantListScreen';
import { WarrantByNumberScreen, WarrantScreen } from './WarrantScreen';
import { warrantListSearch, warrantTypedKeys, withDefaults, worklistSearch } from './listSearch';

/** ModuleCatalog.Warrants: the module an agency can switch off. */
const module = 'warrants';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.warrantRead, module);

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/warrants',
  beforeLoad: (ctx) => {
    // First: a page this user may not open still loses the typed number from its address.
    dropTypedFromAddress(ctx.location, warrantTypedKeys);
    readable(ctx);
    return openList(ctx.context.queryClient, ctx.location, 'warrants');
  },
  validateSearch: urlSearchWithout(warrantListSearch, warrantTypedKeys),
  component: function WarrantListRoute() {
    return <WarrantListScreen params={withDefaults(list.useSearch())} />;
  },
});

// Entering a warrant needs warrant.write, read (to open what was entered) and name.read (the subject is chosen from the
// name index; the server refuses without it); anyone else gets "Page not found". A static segment, ranked before
// $warrantId.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/warrants/new',
  beforeLoad: ({ context }) => {
    requireRead(context.user, Permissions.warrantRead, module);
    requireRead(context.user, Permissions.warrantWrite);
    requireRead(context.user, Permissions.nameRead);
  },
  component: WarrantCreateScreen,
});

// The validation worklist: for readers (it is a list), its Validate action only for warrant.validate.
const worklist = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/warrants/validation',
  beforeLoad: readable,
  validateSearch: worklistSearch,
  component: function ValidationWorklistRoute() {
    return <ValidationWorklistScreen search={worklist.useSearch()} />;
  },
});

// A static segment: the router ranks it before $warrantId. The audit log and the command palette link by number.
const byNumber = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/warrants/by-number/$recordNumber',
  beforeLoad: readable,
  component: function WarrantByNumberRoute() {
    const { recordNumber } = byNumber.useParams();
    return <WarrantByNumberScreen recordNumber={recordNumber} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/warrants/$warrantId',
  beforeLoad: readable,
  component: function WarrantRoute() {
    const { warrantId } = detail.useParams();
    // Keyed by the warrant: what one page held (the create's advisories) never carries over to the next.
    return <WarrantScreen key={warrantId} id={warrantId} />;
  },
});

export const warrantRoutes = [list, create, worklist, byNumber, detail] as const;
