// The NIBRS routes: the work queue (roadmap 1.2 PR 9) and the agency's submissions (roadmap 1.15 PR 8). Each list's state
// (tab, page, page size) is in search parameters, so it can be bookmarked and restored with Back. A user without
// nibrs.report gets "Page not found" (requireRead, layout/areas.ts). NIBRS belongs to the core "On every record" module
// (ModuleCatalog.Records, area "nibrs"), which an agency cannot switch off; its key is given all the same, so the page
// would say the module is switched off if it ever were, and /auth/me leaves nibrs.report out of the session whenever its
// module is off. Sending is nibrs.submit's: the screens offer it only to its holders, and the server refuses everyone else.
import { createRoute } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { requireRead } from '../../layout/areas';
import { signedInRoute } from '../../routes/base';
import { NibrsQueueScreen } from './NibrsQueueScreen';
import { NibrsSubmissionScreen } from './NibrsSubmissionScreen';
import { NibrsSubmissionsScreen } from './NibrsSubmissionsScreen';
import {
  nibrsQueueSearch,
  nibrsSubmissionSearch,
  nibrsSubmissionsSearch,
  submissionViewOf,
  withDefaults,
} from './listSearch';

/** ModuleCatalog.Records: the module that owns the nibrs permissions. */
const module = 'records';

const readable = ({ context }: { context: { user: Parameters<typeof requireRead>[0] } }) =>
  requireRead(context.user, Permissions.nibrsReport, module);

const queue = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/nibrs/queue',
  beforeLoad: readable,
  validateSearch: nibrsQueueSearch,
  component: function NibrsQueueRoute() {
    return <NibrsQueueScreen view={withDefaults(queue.useSearch())} />;
  },
});

const submissions = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/nibrs/submissions',
  beforeLoad: readable,
  validateSearch: nibrsSubmissionsSearch,
  component: function NibrsSubmissionsRoute() {
    const search = submissions.useSearch();
    return <NibrsSubmissionsScreen page={search.page ?? 1} size={search.size ?? 50} />;
  },
});

const submission = createRoute({
  getParentRoute: () => signedInRoute,
  path: '/nibrs/submissions/$submissionId',
  beforeLoad: readable,
  validateSearch: nibrsSubmissionSearch,
  component: function NibrsSubmissionRoute() {
    const { submissionId } = submission.useParams();
    return (
      <NibrsSubmissionScreen key={submissionId} id={submissionId} view={submissionViewOf(submission.useSearch())} />
    );
  },
});

export const nibrsRoutes = [queue, submissions, submission] as const;
