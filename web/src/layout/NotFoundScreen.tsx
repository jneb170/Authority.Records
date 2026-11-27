// "Page not found": an address that is not a screen, and a screen of a record type the user cannot read (areas.ts);
// where the agency has switched the area's module off, it says so instead. It links to where the user would land, not to
// a screen they may not be able to read.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { sessionQuery } from '../auth/session';
import { PageHeader } from '../components/PageHeader';
import { isWithheldArea, landingEntry, switchedOffSentence } from './areas';

/** Inside the signed-in layout, whose frame already holds the page's `<main>`. `data` is what `notFound()` carried. */
export function NotFoundScreen({ data }: { data?: unknown }) {
  const { data: user } = useQuery(sessionQuery);
  const landing = landingEntry(user);
  const off = isWithheldArea(data) ? data.switchedOff : undefined;
  const title = off ? `${off.name} is switched off` : 'Page not found';
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);
  return (
    <>
      <PageHeader
        title={title}
        meta={off ? switchedOffSentence(off) : 'There is no page at this address in the new interface.'}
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
