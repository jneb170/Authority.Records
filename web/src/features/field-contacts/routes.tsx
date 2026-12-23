// The field contact screens' routes (roadmap 1.17 PR 8a). The list's filters are search parameters. A user who cannot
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
import { fieldContactListSearch, withDefaults } from './listSearch';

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

export const fieldContactRoutes = [list, create, byNumber, detail] as const;
