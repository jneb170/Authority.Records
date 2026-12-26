// The field contact screens' routes (roadmap 1.17 PRs 8a and 8b). The list's filters are search parameters. A user who cannot
// read field contacts gets "Page not found" on every one of them; where the agency has switched the module off, the page
// says so instead (requireRead with ModuleCatalog's key, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { openList } from '../../lists/listSettings';
import { FieldContactCreateScreen } from './FieldContactCreateScreen';
import { FieldContactListScreen } from './FieldContactListScreen';
import { FieldContactByNumberScreen, FieldContactScreen } from './FieldContactScreen';
import { dropTypedFromAddress, urlSearchWithout, useTypedSearch } from '../../components/typedSearch';
import {
  contactSearchUrl,
  contactTypedKeys,
  readContactTyped,
  typedContactSearch,
  type ContactCriteria,
  type ContactSearchUrl,
} from './contactSearch';
import { FieldContactRetentionScreen } from './FieldContactRetentionScreen';
import { FieldContactReviewScreen } from './FieldContactReviewScreen';
import { FieldContactSearchScreen } from './FieldContactSearchScreen';
import { fieldContactListSearch, withDefaults } from './listSearch';
import { RetainedContactScreen } from './RetainedContactScreen';
import { pageSearch, retentionParams, retentionSearch } from './retentionSearch';

/** ModuleCatalog.FieldContacts: the module an agency can switch off. */
const module = 'field-contacts';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.fieldContactRead, module);

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/field-contacts',
  beforeLoad: (ctx) => {
    readable(ctx);
    return openList(ctx.context.queryClient, ctx.location, 'field-contacts');
  },
  validateSearch: fieldContactListSearch,
  component: function FieldContactListRoute() {
    return <FieldContactListScreen params={withDefaults(list.useSearch())} />;
  },
});

// Recording one needs fieldcontact.write, the read to open it, and location.read: its place is one of the location index
// (the server refuses a contact without it). A static segment, ranked before $contactId.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/field-contacts/new',
  beforeLoad: ({ context }) => {
    requireRead(context.user, Permissions.fieldContactRead, module);
    requireRead(context.user, Permissions.fieldContactWrite);
    requireRead(context.user, Permissions.locationRead);
  },
  component: FieldContactCreateScreen,
});

// What is typed is in the history entry's state, never the address (contactSearch.ts).
const search = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/field-contacts/search',
  beforeLoad: (ctx) => {
    // First: a page this user may not open still loses the typed text from its address.
    dropTypedFromAddress(ctx.location, contactTypedKeys);
    readable(ctx);
  },
  validateSearch: urlSearchWithout(contactSearchUrl, contactTypedKeys),
  component: function FieldContactSearchRoute() {
    const { page, size }: ContactSearchUrl = search.useSearch();
    const typed = useTypedSearch<ContactCriteria>(typedContactSearch);
    return (
      <FieldContactSearchScreen params={{ criteria: readContactTyped(typed), page: page ?? 1, size: size ?? 50 }} />
    );
  },
});

const review = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/field-contacts/review',
  beforeLoad: ({ context }) => {
    requireRead(context.user, Permissions.fieldContactRead, module);
    requireRead(context.user, Permissions.fieldContactReview);
  },
  validateSearch: pageSearch,
  component: function FieldContactReviewRoute() {
    const { page, size } = review.useSearch();
    return <FieldContactReviewScreen page={page ?? 1} size={size ?? 50} />;
  },
});

// Holds, the retention queue and disposal: fieldcontact.manage, with the read that the screens' lists need.
const manageable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) => {
  requireRead(context.user, Permissions.fieldContactRead, module);
  requireRead(context.user, Permissions.fieldContactManage);
};

const retention = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/field-contacts/retention',
  beforeLoad: manageable,
  validateSearch: retentionSearch,
  component: function FieldContactRetentionRoute() {
    return <FieldContactRetentionScreen params={retentionParams(retention.useSearch())} />;
  },
});

const retained = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/field-contacts/retention/$contactId',
  beforeLoad: manageable,
  component: function RetainedContactRoute() {
    const { contactId } = retained.useParams();
    return <RetainedContactScreen key={contactId} id={contactId} />;
  },
});

const byNumber = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/field-contacts/by-number/$recordNumber',
  beforeLoad: readable,
  component: function FieldContactByNumberRoute() {
    const { recordNumber } = byNumber.useParams();
    return <FieldContactByNumberScreen recordNumber={recordNumber} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/field-contacts/$contactId',
  beforeLoad: readable,
  component: function FieldContactRoute() {
    const { contactId } = detail.useParams();
    // Keyed by the contact: nothing typed or asked for on one carries over to the next.
    return <FieldContactScreen key={contactId} id={contactId} />;
  },
});

export const fieldContactRoutes = [list, create, search, review, retention, retained, byNumber, detail] as const;
