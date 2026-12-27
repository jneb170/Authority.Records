// The public pages about the product exist only beside the demo: with the demo sign-in off, their addresses are not found.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRouter, RouterProvider } from '@tanstack/react-router';
import { render, screen } from '@testing-library/react';
import { signInOptionsQuery, type SignInOptions } from '../auth/session';

vi.hoisted(() => {
  // theme/preferences.ts reads it as the module loads; jsdom has none.
  window.matchMedia = (() => ({ matches: false, addEventListener: () => {} })) as unknown as typeof window.matchMedia;
});

const { aboutRoute, featuresRoute, rootRoute } = await import('./base');

function open(path: string, demoSignIn: boolean) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } });
  queryClient.setQueryData(signInOptionsQuery.queryKey, { demoSignIn } as SignInOptions);
  const router = createRouter({
    routeTree: rootRoute.addChildren([aboutRoute, featuresRoute]),
    context: { queryClient },
    history: createMemoryHistory({ initialEntries: [path] }),
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router as never} />
    </QueryClientProvider>,
  );
}

it.each([
  ['/features', 'One app, desk to street'],
  ['/about', 'About this demo'],
])('%s is there with the demo, and not found without it', async (path, heading) => {
  const { unmount } = open(path, true);
  expect(await screen.findByRole('heading', { level: 1 })).toHaveTextContent(heading);
  unmount();

  open(path, false);
  expect(await screen.findByRole('heading', { level: 1 })).toHaveTextContent('Page not found');
});
