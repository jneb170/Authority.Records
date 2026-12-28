// The Names screens' routes. The search's code filters, sort and page are search parameters, so a search can be
// bookmarked and restored with Back; what is typed (part of a name, dates of birth, ages, heights, weights) is kept in
// the history entry's state, so Back restores it too but it is never in an address (listSearch.ts). No identifier
// (SSN, licence) is ever either: the URL is kept in browser history and proxy logs. A user who cannot read names gets "Page not found" on every one of them
// (requireRead, layout/areas.ts), except the new-name form for a role that may create names without reading them, and
// the possible duplicate queue and the merge screen, which are name.merge's, as their Blazor pages were (classic
// retirement B9).
import { createRoute, redirect } from '@tanstack/react-router';
import { z } from 'zod';
import { pageSizes } from '../../components/Pager';
import { dropTypedFromAddress, urlSearchWithout, useTypedSearch } from '../../components/typedSearch';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { NameDuplicatesScreen } from './duplicates/NameDuplicatesScreen';
import { duplicatesSearch, duplicatesView, mergeSearch } from './duplicates/duplicatesSearch';
import { NameMergeScreen } from './duplicates/NameMergeScreen';
import { creatable, mergeable, readable } from './guards';
import { NameByNumberScreen } from './NameByNumberScreen';
import { NameCreateScreen } from './NameCreateScreen';
import { NameListScreen } from './NameListScreen';
import { NameScreen } from './NameScreen';
import { ClassifyOrganizationsScreen } from './organizations/ClassifyOrganizationsScreen';
import {
  nameListSearch,
  nameTypedKeys,
  newNameSearch,
  newNameTypedKeys,
  readNameTyped,
  readNewNameTyped,
  typedNameList,
  typedNewName,
  withDefaults,
} from './listSearch';

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names',
  beforeLoad: (ctx) => {
    // First: a page this user may not open still loses the typed text from its address.
    dropTypedFromAddress(ctx.location, nameTypedKeys);
    readable(ctx);
    return openList(ctx.context.queryClient, ctx.location, 'names');
  },
  validateSearch: urlSearchWithout(nameListSearch, nameTypedKeys),
  component: function NameListRoute() {
    const search = list.useSearch();
    const typed = readNameTyped(useTypedSearch(typedNameList));
    return <NameListScreen params={withDefaults({ ...search, ...typed })} search={search} typed={typed} />;
  },
});

const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names/new',
  beforeLoad: (ctx) => {
    // First: a page this user may not open still loses the typed text from its address.
    dropTypedFromAddress(ctx.location, newNameTypedKeys);
    creatable(ctx);
  },
  validateSearch: urlSearchWithout(newNameSearch, newNameTypedKeys),
  component: function NewNameRoute() {
    const typed = readNewNameTyped(useTypedSearch(typedNewName));
    return <NameCreateScreen seed={{ ...create.useSearch(), ...typed }} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names/$nameId',
  beforeLoad: readable,
  component: function NameRoute() {
    const { nameId } = detail.useParams();
    return <NameScreen id={nameId} />;
  },
});

// /names/by-number/{n}: the address that knows only the record number (the classic pages, the related-records screen),
// replaced by the id route once read. A static segment: the router ranks it before $nameId.
const byNumber = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names/by-number/$recordNumber',
  beforeLoad: readable,
  component: function NameByNumberRoute() {
    return <NameByNumberScreen recordNumber={byNumber.useParams().recordNumber} />;
  },
});

// The possible duplicate queue and the merge screen (classic retirement B9): static segments, ranked before $nameId.
const duplicates = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names/duplicates',
  beforeLoad: mergeable,
  validateSearch: duplicatesSearch,
  component: function NameDuplicatesRoute() {
    return <NameDuplicatesScreen view={duplicatesView(duplicates.useSearch())} />;
  },
});

const merge = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names/merge',
  beforeLoad: mergeable,
  validateSearch: mergeSearch,
  component: function NameMergeRoute() {
    return <NameMergeScreen search={merge.useSearch()} />;
  },
});

// "Organizations" in the menu (roadmap 1.13 PR 5a): the Names list of organizations, which says so. No screen of its own:
// an organization is a name (D1).
const organizations = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/organizations',
  beforeLoad: (ctx) => {
    readable(ctx);
    throw redirect({ to: '/names', search: { type: 'Business' }, replace: true });
  },
});

// The organizations whose type is not recorded, to classify (D20): a static segment, ranked before $nameId. Read by
// name.read; saving needs name.write, which the screen offers only to its holders.
const classifySearch = z.object({
  page: z.number().int().min(1).optional().catch(undefined),
  size: z
    .number()
    .refine((n) => (pageSizes as readonly number[]).includes(n))
    .optional()
    .catch(undefined),
});
const classify = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names/classify',
  beforeLoad: readable,
  validateSearch: classifySearch,
  component: function ClassifyOrganizationsRoute() {
    const search = classify.useSearch();
    const navigate = classify.useNavigate();
    return (
      <ClassifyOrganizationsScreen
        page={search.page ?? 1}
        size={search.size ?? 50}
        onPage={(page, size) => void navigate({ search: { page, size } })}
      />
    );
  },
});

export const nameRoutes = [list, create, byNumber, duplicates, merge, classify, organizations, detail] as const;
