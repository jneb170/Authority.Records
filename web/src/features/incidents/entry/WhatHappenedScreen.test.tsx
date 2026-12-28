import type { ReactNode } from 'react';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { entryChoicesQuery, type EntryChoice } from './api';

const navigate = vi.fn(() => Promise.resolve());
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
  useNavigate: () => navigate,
}));
vi.mock('../../../auth/session', async (original) => ({
  ...(await original<typeof import('../../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: () => true,
}));
const { WhatHappenedScreen } = await import('./WhatHappenedScreen');

// The screen's rules are in chooser.ts and tested there. This holds what the screen itself must keep: a type is never a
// wall (E2, E7), so the blank report is reachable from every state of the page that can show a link.
const source = readFileSync(join(__dirname, 'WhatHappenedScreen.tsx'), 'utf8');

describe('WhatHappenedScreen', () => {
  it('offers the blank report beside the list and where the list could not be read', () => {
    expect(source.match(/Start with a blank report/g)).toHaveLength(2);
  });

  it('opens the blank report directly when every type is off', () => {
    expect(source).toContain('if (types.length === 0) return <Navigate to="/incidents/new"');
  });

  it('carries the call into whichever start is chosen', () => {
    expect(source.match(/to="\/incidents\/new" search=\{search\}/g)?.length).toBeGreaterThanOrEqual(3);
  });
});

describe('the box of the list', () => {
  const reachedThePage = vi.fn<(key: string) => void>();
  const listen = (e: KeyboardEvent) => reachedThePage(e.key);
  const type = { id: 't1', name: 'Other information report', group: 'NoCrime', pattern: 'Information', charges: [] };
  beforeEach(() => {
    navigate.mockClear();
    reachedThePage.mockClear();
    window.addEventListener('keydown', listen);
    return () => window.removeEventListener('keydown', listen);
  });
  const box = async () => {
    const client = new QueryClient();
    client.setQueryData(entryChoicesQuery.queryKey, { types: [type as unknown as EntryChoice] } as never);
    render(
      <QueryClientProvider client={client}>
        <WhatHappenedScreen />
      </QueryClientProvider>,
    );
    const field = await screen.findByRole('textbox', { name: 'Find a kind of report' });
    await userEvent.click(field);
  };

  it('keeps the keys that start a report, and leaves the others to the page', async () => {
    await box();
    await userEvent.keyboard('{Control>}k{/Control}');
    expect(reachedThePage).toHaveBeenCalledWith('k');
    expect(navigate).not.toHaveBeenCalled();

    await userEvent.keyboard('1');
    expect(reachedThePage).not.toHaveBeenCalledWith('1');
    expect(navigate).toHaveBeenCalledWith({
      to: '/incidents/start/$typeId',
      params: { typeId: 't1' },
      search: {},
    });
  });
});
