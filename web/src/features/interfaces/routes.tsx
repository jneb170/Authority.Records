// The interface engine's routes (roadmap 1G.0 PR 6), under Admin, Interfaces: the agency's connections, the connector
// catalog, one connection, and under it (PR 7) its fields, its codes and the sample test, (PR 15b) a version tried on recent messages and
// what was sent against what is due, (PR 8) a test file and (PR 9) its messages by day, (PR 11) the keys its system calls in with and (PR 14) the rule that says what it is sent; and the message monitor (PR 9) and what was sent (PR 14, for holders of interface.audit), of every connection or one. The import of a live connection's file is under Calls
// (calls/routes.tsx). For holders of interface.read; anyone else gets "Page not found", and where the agency has switched the
// module off the page says so (requireRead with ModuleCatalog's key, layout/areas.ts). React only: there is no classic
// interfaces page.
import { createRoute } from '@tanstack/react-router';
import { z } from 'zod';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { CatalogScreen } from './CatalogScreen';
import { ConnectionNotFound, ConnectionScreen } from './ConnectionScreen';
import { DeliveryRecordsScreen } from './DeliveryRecordsScreen';
import { InterfacesScreen } from './InterfacesScreen';
import { KeysScreen } from './KeysScreen';
import { LedgerScreen } from './LedgerScreen';
import {
  deliveryRecordsSearch,
  interfacesSearch,
  ledgerSearch,
  matchSearch,
  messagesSearch,
  sentAgainstDueSearch,
  trafficSearch,
} from './listSearch';
import { MatchCodesScreen } from './MatchCodesScreen';
import { MatchFieldsScreen } from './MatchFieldsScreen';
import { MessagesScreen } from './MessagesScreen';
import { RecentMessagesScreen } from './RecentMessagesScreen';
import { RulesScreen } from './RulesScreen';
import { SampleTestScreen } from './SampleTestScreen';
import { SentAgainstDueScreen } from './SentAgainstDueScreen';
import { TestFileScreen } from './TestFileScreen';
import { TrafficScreen } from './TrafficScreen';

/** ModuleCatalog.Interfaces: the module an agency can switch off. */
const module = 'interfaces';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.interfaceRead, module);

const home = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces',
  beforeLoad: readable,
  validateSearch: interfacesSearch,
  component: function InterfacesRoute() {
    return <InterfacesScreen includeRetired={home.useSearch().retired === true} />;
  },
});

const catalog = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/catalog',
  beforeLoad: readable,
  component: CatalogScreen,
});

const connection = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId',
  beforeLoad: readable,
  component: function ConnectionRoute() {
    const { connectionId } = connection.useParams();
    // An address that is no id is not asked for: the route takes a GUID, and anything else would read as our error.
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <ConnectionScreen key={connectionId} connectionId={connectionId} />;
  },
});

const fields = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId/fields',
  beforeLoad: readable,
  validateSearch: matchSearch,
  component: function FieldsRoute() {
    const { connectionId } = fields.useParams();
    const search = fields.useSearch();
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <MatchFieldsScreen key={connectionId} connectionId={connectionId} search={search} />;
  },
});

const codes = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId/codes',
  beforeLoad: readable,
  validateSearch: matchSearch,
  component: function CodesRoute() {
    const { connectionId } = codes.useParams();
    const search = codes.useSearch();
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <MatchCodesScreen key={connectionId} connectionId={connectionId} search={search} />;
  },
});

const sample = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId/sample',
  beforeLoad: readable,
  validateSearch: matchSearch,
  component: function SampleRoute() {
    const { connectionId } = sample.useParams();
    const search = sample.useSearch();
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <SampleTestScreen key={connectionId} connectionId={connectionId} search={search} />;
  },
});

const recent = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId/recent',
  beforeLoad: readable,
  validateSearch: matchSearch,
  component: function RecentRoute() {
    const { connectionId } = recent.useParams();
    const search = recent.useSearch();
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <RecentMessagesScreen key={connectionId} connectionId={connectionId} search={search} />;
  },
});

const keys = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId/keys',
  beforeLoad: readable,
  component: function KeysRoute() {
    const { connectionId } = keys.useParams();
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <KeysScreen key={connectionId} connectionId={connectionId} />;
  },
});

const rules = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId/rules',
  beforeLoad: readable,
  component: function RulesRoute() {
    const { connectionId } = rules.useParams();
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <RulesScreen key={connectionId} connectionId={connectionId} />;
  },
});

const testFile = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId/test-file',
  beforeLoad: readable,
  // The upload being followed, so its result can be come back to.
  validateSearch: z.object({ batch: z.guid().optional().catch(undefined) }),
  component: function TestFileRoute() {
    const { connectionId } = testFile.useParams();
    const { batch } = testFile.useSearch();
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <TestFileScreen key={connectionId} connectionId={connectionId} batchId={batch} />;
  },
});

const messages = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/messages',
  beforeLoad: readable,
  validateSearch: messagesSearch,
  component: function MessagesRoute() {
    return <MessagesScreen search={messages.useSearch()} />;
  },
});

const traffic = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId/traffic',
  beforeLoad: readable,
  validateSearch: trafficSearch,
  component: function TrafficRoute() {
    const { connectionId } = traffic.useParams();
    const search = traffic.useSearch();
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <TrafficScreen key={connectionId} connectionId={connectionId} search={search} />;
  },
});

/** The auditor's page: interface.audit alone opens it, whether or not the connections may be read. */
const ledger = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/ledger',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.interfaceAudit, module),
  validateSearch: ledgerSearch,
  component: function LedgerRoute() {
    return <LedgerScreen search={ledger.useSearch()} />;
  },
});

const deliveryRecords = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId/records',
  beforeLoad: readable,
  validateSearch: deliveryRecordsSearch,
  component: function DeliveryRecordsRoute() {
    const { connectionId } = deliveryRecords.useParams();
    const search = deliveryRecords.useSearch();
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <DeliveryRecordsScreen key={connectionId} connectionId={connectionId} search={search} />;
  },
});

/** What was sent against what is due (PR 15b): interface.audit beside reading the connection. The server refuses who may not know of court orders. */
const sentAgainstDue = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/admin/interfaces/connections/$connectionId/check',
  beforeLoad: ({ context }) => {
    requireRead(context.user, Permissions.interfaceRead, module);
    requireRead(context.user, Permissions.interfaceAudit, module);
  },
  validateSearch: sentAgainstDueSearch,
  component: function SentAgainstDueRoute() {
    const { connectionId } = sentAgainstDue.useParams();
    const search = sentAgainstDue.useSearch();
    if (!z.guid().safeParse(connectionId).success) return <ConnectionNotFound />;
    return <SentAgainstDueScreen key={connectionId} connectionId={connectionId} search={search} />;
  },
});

export const interfaceRoutes = [
  home,
  catalog,
  connection,
  fields,
  codes,
  sample,
  recent,
  keys,
  rules,
  testFile,
  messages,
  traffic,
  ledger,
  deliveryRecords,
  sentAgainstDue,
] as const;
