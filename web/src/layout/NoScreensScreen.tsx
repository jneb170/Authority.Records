// /app for a user who can read none of its screens: every area they use is still a classic page.
import { PageHeader } from '../components/PageHeader';

export function NoScreensScreen() {
  return (
    <>
      <PageHeader
        title="Nothing here for your role yet"
        meta="The areas you work in are on the classic pages for now."
      />
      <a href="/">Go to the home page</a>
    </>
  );
}
