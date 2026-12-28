// The records release screens' routes (Documents/specs/1.19-records-release.md, "UI"). The queue's filters and page are
// search parameters (codes only); the requester's details are never in an address. A user who cannot read the log
// gets "Page not found" on every one of them; where the agency has switched the module off, the page says so instead
// (requireRead with ModuleCatalog's key, layout/areas.ts).
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { LetterScreen } from './LetterScreen';
import { LetterWordingScreen } from './LetterWordingScreen';
import { LogRequestScreen } from './LogRequestScreen';
import { ReleaseCopyScreen } from './ReleaseCopyScreen';
import { ReleaseQueueScreen } from './ReleaseQueueScreen';
import { ReleaseRequestScreen } from './ReleaseRequestScreen';
import { releaseListSearch, withDefaults } from './listSearch';

/** ModuleCatalog.Release: the module an agency can switch off. */
const module = 'release';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.releaseRead, module);

const list = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/release',
  beforeLoad: readable,
  validateSearch: releaseListSearch,
  component: function ReleaseQueueRoute() {
    return <ReleaseQueueScreen params={withDefaults(list.useSearch())} />;
  },
});

// Logging needs release.write and, to read what was logged, release.read. A static segment, ranked before $requestId.
const create = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/release/new',
  beforeLoad: ({ context }) => {
    requireRead(context.user, Permissions.releaseRead, module);
    requireRead(context.user, Permissions.releaseWrite);
  },
  component: LogRequestScreen,
});

// A copy is the incident's content: the workbench needs incident.read too (the server refuses without it).
const copy = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/release/copies/$copyId',
  beforeLoad: ({ context }) => {
    requireRead(context.user, Permissions.releaseRead, module);
    requireRead(context.user, Permissions.incidentRead, 'incidents');
  },
  component: function ReleaseCopyRoute() {
    const { copyId } = copy.useParams();
    return <ReleaseCopyScreen key={copyId} id={copyId} />;
  },
});

const detail = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/release/$requestId',
  beforeLoad: readable,
  component: function ReleaseRequestRoute() {
    const { requestId } = detail.useParams();
    return <ReleaseRequestScreen key={requestId} id={requestId} />;
  },
});

// A letter to the requester (Documents/specs/3.4-letters-and-fees.md): release.read, as its request.
const letter = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/release/$requestId/letters/$letterId',
  beforeLoad: readable,
  component: function ReleaseLetterRoute() {
    const { requestId, letterId } = letter.useParams();
    return <LetterScreen key={letterId} requestId={requestId} letterId={letterId} />;
  },
});

// The agency's wording of the letters: an administrator's page (admin.config), and it stays reachable while the
// module is switched off, as the server's requests do. A static segment, ranked before $requestId.
const letterWording = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/release/letter-wording',
  beforeLoad: ({ context }) => requireRead(context.user, Permissions.adminConfig),
  component: LetterWordingScreen,
});

export const releaseRoutes = [list, create, letterWording, copy, detail, letter] as const;
