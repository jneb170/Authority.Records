// "Page not found": an address that is not a screen, and a screen of a record type the user cannot read (areas.ts).
// It links to where the user would land, not to a screen they may not be able to read. A module the agency has
// switched off is named as such (the rule book: never the role message), with the module it needs when that is why.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { sessionQuery } from '../auth/session';
import { PageHeader } from '../components/PageHeader';
import { landingEntry, type SwitchedOffModule } from './areas';

/** Inside the signed-in layout, whose frame already holds the page's `<main>`. */
export function NotFoundScreen({ switchedOff }: { switchedOff?: SwitchedOffModule | undefined } = {}) {
  const { data: user } = useQuery(sessionQuery);
  const landing = landingEntry(user);
  const title = switchedOff ? `${switchedOff.name} is switched off for this agency` : 'Page not found';
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);
  return (
    <>
      <PageHeader
        title={title}
        meta={
          switchedOff
            ? switchedOff.dependsOnName
              ? `It needs ${switchedOff.dependsOnName}, which is switched off for this agency. An agency administrator can switch it on.`
              : 'An agency administrator can switch it on.'
            : 'There is no page at this address in the new interface.'
        }
      />
      {landing ? (
        <Link to={landing.to} search={{}}>
          Go to {landing.label.toLowerCase()}
        </Link>
      ) : (
        <a href="/">Go to the home page</a>
      )}
    </>
  );
}

/** Outside the layout (an address no route matches before the session is known): with its own `<main>`. */
export function RootNotFoundScreen() {
  return (
    <main id="main-content" style={{ padding: 'var(--space-6)' }}>
      <NotFoundScreen />
    </main>
  );
}
