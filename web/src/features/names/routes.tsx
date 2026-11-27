// The Names screens' routes. The search's filters, sort and page are search parameters, so a search can be
// bookmarked, shared and restored with Back. No identifier (SSN, licence) is ever a search parameter: the URL is
// kept in browser history and proxy logs.
import { createRoute } from '@tanstack/react-router';
import { signedInRoute } from '../../routes/base';
import { NameCreateScreen } from './NameCreateScreen';
import { NameListScreen } from './NameListScreen';
import { NameScreen } from './NameScreen';
import { nameListSearch, newNameSearch, withDefaults } from './listSearch';

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names',
  validateSearch: nameListSearch,
  component: function NameListRoute() {
    const search = list.useSearch();
    return <NameListScreen params={withDefaults(search)} search={search} />;
  },
});

const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names/new',
  validateSearch: newNameSearch,
  component: function NewNameRoute() {
    return <NameCreateScreen seed={create.useSearch()} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names/$nameId',
  component: function NameRoute() {
    const { nameId } = detail.useParams();
    return <NameScreen id={nameId} />;
  },
});

export const nameRoutes = [list, create, detail] as const;
