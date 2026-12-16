// The search across the indices (roadmap 1.14, Screens): /search, under records.read, the permission for what spans
// record types (D17); each group still needs its own type's read, which the server decides. The kind and page are URL
// parameters; the term is in the history entry's state, never the URL (listSearch.ts).
import { createRoute } from '@tanstack/react-router';
import { dropTypedFromAddress, urlSearchWithout, useEntrySearch, useTypedSearch } from '../../components/typedSearch';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { SearchScreen } from './SearchScreen';
import { readSearchTyped, searchTypedKeys, searchUrl, typedSearchList, withDefaults } from './listSearch';

const urlSearch = urlSearchWithout(searchUrl, searchTypedKeys);

const search = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/search',
  beforeLoad: (ctx) => {
    // First: a page this user may not open still loses the typed text from its address.
    dropTypedFromAddress(ctx.location, searchTypedKeys);
    requireRead(ctx.context.user, Permissions.recordsRead);
  },
  validateSearch: urlSearch,
  component: function SearchRoute() {
    // The term and the kind from the one entry (useEntrySearch): a search is sent from the two together.
    const typed = readSearchTyped(useTypedSearch(typedSearchList));
    return <SearchScreen params={withDefaults({ ...urlSearch(useEntrySearch()), ...typed })} />;
  },
});

export const searchRoutes = [search] as const;
