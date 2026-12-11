// /app for a user who can read none of its screens. Two cases (classic retirement A1b, when the site's root began to send
// every sign-in here):
// - a session that works in no agency, not a Super user (its agency was deactivated, or the account has none): it holds
//   no agency's permissions, so the menu is empty and the classic pages refuse it too. It says what the classic layout's
//   banner said (MainLayout.razor, AgencyBannerMessage) and points nowhere;
// - any other (a Super user, whose pages are classic): every area it uses is still a classic page, each an entry of the
//   menu. No link to the site's root, which redirects back here, or for a Super user to the Super pages.
import { PageHeader } from '../components/PageHeader';
import { useCurrentUser } from '../auth/session';

/** The Super role's name, as the session lists it (RoleNames.Super): a Super user works in no agency by design. */
const superRole = 'Super';

export function NoScreensScreen() {
  const user = useCurrentUser();
  if (!user.agencyId && !user.roles.includes(superRole))
    return (
      <PageHeader
        title="No active agency"
        meta={
          user.homeAgencyId
            ? 'No active agency is available for this session, so its pages are unavailable until an administrator restores your agency access.'
            : 'No active agency is available for this session. Record creation is disabled until an administrator assigns you a default agency and agency access.'
        }
      />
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
