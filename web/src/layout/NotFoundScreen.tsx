// "Page not found": an address that is not a screen, and a screen of a record type the user cannot read (areas.ts);
// where the agency has switched the area's module off, it says so instead. It links to where the user would land, not to
// a screen they may not be able to read, and for a user with no screen here, points at the menu: the site's root only
// redirects back to this app (classic retirement A1b). For a user of several agencies it adds, always, that the record may belong to
// another of them (`OtherAgencyHint`, classic B0 D20): the record screens' own not-found pages add it too.
import { agenciesOf } from '../auth/activeAgency';
import type { CurrentUser } from '../auth/session';
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { sessionQuery, useCurrentUser } from '../auth/session';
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
      {!off && <OtherAgencySentence user={user} />}
      {landing ? (
        <Link to={landing.to} search={{}}>
          Go to {landing.label.toLowerCase()}
        </Link>
      ) : (
        <p>Open the area you need from the menu.</p>
      )}
    </>
  );
}

/**
 * For a user of more than one agency, on every not-found (D20): the API cannot tell "missing" from "in another of your
 * agencies", and said every time the sentence reveals nothing. Nothing for a user of one agency. For a record screen's
 * own not-found page, inside the signed-in layout.
 */
export function OtherAgencyHint() {
  return <OtherAgencySentence user={useCurrentUser()} />;
}

function OtherAgencySentence({ user }: { user: CurrentUser | null | undefined }) {
  if (!user || agenciesOf(user).length < 2) return null;
  return (
    <p>
      You are working in {user.agencyName ?? 'one of your agencies'}. If this record belongs to another of your
      agencies, switch agency and open the link again.
    </p>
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
