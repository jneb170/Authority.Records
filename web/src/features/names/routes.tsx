// The Names screens' routes. The search's filters, sort and page are search parameters, so a search can be
// bookmarked, shared and restored with Back. No identifier (SSN, licence) is ever a search parameter: the URL is
// kept in browser history and proxy logs. A user who cannot read names gets "Page not found" on every one of them
// (requireRead, layout/areas.ts), except the new-name form for a role that may create names without reading them.
import { createRoute } from '@tanstack/react-router';
import { signedInRoute } from '../../routes/base';
import { creatable, readable } from './guards';
import { NameCreateScreen } from './NameCreateScreen';
import { NameListScreen } from './NameListScreen';
import { NameScreen } from './NameScreen';
import { nameListSearch, newNameSearch, withDefaults } from './listSearch';

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names',
  beforeLoad: readable,
  validateSearch: nameListSearch,
  component: function NameListRoute() {
    const search = list.useSearch();
    return <NameListScreen params={withDefaults(search)} search={search} />;
  },
});

const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/names/new',
  beforeLoad: creatable,
  validateSearch: newNameSearch,
  component: function NewNameRoute() {
    return <NameCreateScreen seed={create.useSearch()} />;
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

export const nameRoutes = [list, create, detail] as const;
