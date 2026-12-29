// The live connections with a problem that has lasted, and those whose automatic acceptance is stopped, at once
// (GET /api/v1/interfaces/alert, interface.read; roadmap 1G.0 PRs 9 and 23): one entry per connection, however many messages it
// holds up. The menu and the banner show it, so it lives with the shell's reads;
// the message monitor's own are in features/interfaces/messages.ts.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from './client';
import type { components } from './schema.gen';

export type InterfaceProblem = components['schemas']['InterfaceProblemDto'];

export const interfaceAlertQuery = queryOptions({
  queryKey: ['interface-alert'] as const,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/interfaces/alert', { signal })),
  staleTime: 60_000,
});
