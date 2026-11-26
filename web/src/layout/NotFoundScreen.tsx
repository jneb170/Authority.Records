import { Link } from '@tanstack/react-router';
import { PageHeader } from '../components/PageHeader';

export function NotFoundScreen() {
  return (
    <main id="main-content" style={{ padding: 'var(--space-6)' }}>
      <PageHeader title="Page not found" meta="There is no page at this address in the new interface." />
      <Link to="/incidents" search={{}}>
        Go to incidents
      </Link>
    </main>
  );
}
