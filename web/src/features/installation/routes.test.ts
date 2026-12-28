// Demo visits is a page only of the installation that offers the demo, and only for Super (roadmap 0.1).
import { QueryClient } from '@tanstack/react-query';
import { isNotFound } from '@tanstack/react-router';
import { signInOptionsQuery, type SignInOptions } from '../../auth/session';

vi.hoisted(() => {
  // theme/preferences.ts reads it as the module loads; jsdom has none.
  window.matchMedia = (() => ({ matches: false, addEventListener: () => {} })) as unknown as typeof window.matchMedia;
});

const { installationRoutes } = await import('./routes');
const demoVisits = installationRoutes[2];

/** Whether the page is found. */
async function opens(permission: string, demoSignIn: boolean) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } });
  queryClient.setQueryData(signInOptionsQuery.queryKey, { demoSignIn } as SignInOptions);
  try {
    await demoVisits.options.beforeLoad?.({ context: { queryClient, user: { permissions: [permission] } } } as never);
    return true;
  } catch (refusal) {
    if (isNotFound(refusal)) return false;
    throw refusal;
  }
}

it('is there for Super on the demo, and not found for anyone else or without the demo', async () => {
  expect(demoVisits.options).toMatchObject({ path: '/demo-visits' });
  expect(await opens('super.audit-read', true)).toBe(true);
  expect(await opens('super.audit-read', false)).toBe(false);
  expect(await opens('audit.read', true)).toBe(false);
});
