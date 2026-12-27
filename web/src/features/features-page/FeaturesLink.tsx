// Home's link to the features page, for a visitor of the demo: nothing where the demo sign-in is off, since the page
// is not there either.
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { signInOptionsQuery } from '../../auth/session';

export function FeaturesLink() {
  const { data } = useQuery(signInOptionsQuery);
  if (!data?.demoSignIn) return null;
  return (
    <p>
      New here?{' '}
      <Link className="standaloneLink" to="/features">
        See what the app does, with pictures
      </Link>
    </p>
  );
}
