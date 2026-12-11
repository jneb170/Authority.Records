// /app for a user who can read none of its screens: every area they use is still a classic page, each an entry of the
// menu. No link to the site's root: it redirects back here (classic retirement A1b).
import { PageHeader } from '../components/PageHeader';

export function NoScreensScreen() {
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
