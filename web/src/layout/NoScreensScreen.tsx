// /app for a user who can read none of its screens and is not sent to the Super pages (homeBeforeLoad, layout/areas.ts).
// Two cases (classic retirement A1b, when the site's root began to send every sign-in here):
// - a session that works in no agency, not a Super user: in practice one whose agency was deactivated or taken away,
//   which holds no agency's permissions, so the menu has My settings alone and the classic pages refuse it too (a
//   jurisdiction administrator in no agency keeps its role's permissions and has the home page). The shell's banner above
//   says why, in the classic layout's words (NoAgencyBanner, layout/noAgency.ts); the page names the state and points
//   nowhere;
// - any other: every area it uses is still a classic page, each an entry of the menu. No link to the site's root, which
//   redirects back here. A role that opens nothing at all has My settings alone in the menu, and is told whom to ask.
import { PageHeader } from '../components/PageHeader';
import { useCurrentUser } from '../auth/session';
import { visibleNavigation } from './navigation';
import { noAgencyMessage } from './noAgency';

export function NoScreensScreen() {
  const user = useCurrentUser();
  // The banner carries the message, so the page does not repeat it.
  if (noAgencyMessage(user)) return <PageHeader title="No active agency" />;
  const opensSomething = visibleNavigation(user.permissions, false).some((s) => s.entries.some((e) => !e.everyone));
  if (!opensSomething)
    return (
      <>
        <PageHeader title="Nothing here for your role yet" meta="Your role in this agency opens no pages." />
        <p>Ask your agency’s administrator if you expected some.</p>
      </>
    );
  return (
    <>
      <PageHeader
        title="Nothing here for your role yet"
        meta="The areas you work in are on the classic pages for now."
      />
      <p>Open them from the menu.</p>
    </>
  );
}
