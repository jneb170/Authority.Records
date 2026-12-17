// The Names screens' routes. The search's code filters, sort and page are search parameters, so a search can be
// bookmarked and restored with Back; what is typed (part of a name, dates of birth, ages, heights, weights) is kept in
// the history entry's state, so Back restores it too but it is never in an address (listSearch.ts). No identifier
// (SSN, licence) is ever either: the URL is kept in browser history and proxy logs. A user who cannot read names gets "Page not found" on every one of them
// (requireRead, layout/areas.ts), except the new-name form for a role that may create names without reading them.
import { createRoute } from '@tanstack/react-router';
import { dropTypedFromAddress, urlSearchWithout, useTypedSearch } from '../../components/typedSearch';
import { signedInRoute } from '../../routes/base';
import { creatable, readable } from './guards';
import { NameByNumberScreen } from './NameByNumberScreen';
import { NameCreateScreen } from './NameCreateScreen';
import { NameListScreen } from './NameListScreen';
import { NameScreen } from './NameScreen';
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

export const nameRoutes = [list, create, byNumber, detail] as const;
