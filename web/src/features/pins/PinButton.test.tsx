// The pin button on a record's page (roadmap 5.5): a toggle with aria-pressed, keyboard operable, and quiet when the user
// has no records.read or the server has not said whether the record is pinned.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';

let permissions: string[] = ['records.read'];
let pinnedNow = false;
let failPut = false;
const calls: string[] = [];

vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => {
  const actual = await original<typeof import('./api')>();
  return {
    ...actual,
    pinStatusQuery: (type: string, id: string) => ({
      ...actual.pinStatusQuery(type as never, id),
      queryFn: () => {
        calls.push(`status ${type} ${id}`);
        return Promise.resolve({ pinned: pinnedNow });
      },
    }),
    pinRecord: (type: string, id: string) => {
      calls.push(`pin ${type} ${id}`);
      if (failPut) return Promise.reject(new Error('refused'));
      pinnedNow = true;
      return Promise.resolve(undefined);
    },
    unpinRecord: (type: string, id: string) => {
      calls.push(`unpin ${type} ${id}`);
      pinnedNow = false;
      return Promise.resolve(undefined);
    },
  };
});

const { PinButton } = await import('./PinButton');

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <PinButton recordType="Incident" recordId="i1" />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  permissions = ['records.read'];
  pinnedNow = false;
  failPut = false;
  calls.length = 0;
});

describe('the pin button', () => {
  it('is a toggle button, not pressed until pinned, and passes axe', async () => {
    const { container } = mount();
    const button = await screen.findByRole('button', { name: 'Pin' });
    expect(button).toHaveAttribute('aria-pressed', 'false');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('pins with the keyboard, says so with aria-pressed, and unpins again', async () => {
    const user = userEvent.setup();
    mount();
    const button = await screen.findByRole('button', { name: 'Pin' });
    await user.tab();
    expect(button).toHaveFocus();
    await user.keyboard('{Enter}');
    await waitFor(() => expect(button).toHaveAttribute('aria-pressed', 'true'));
    expect(calls).toContain('pin Incident i1');
    await user.keyboard(' ');
    await waitFor(() => expect(button).toHaveAttribute('aria-pressed', 'false'));
    expect(calls).toContain('unpin Incident i1');
  });

  it('shows a refusal and leaves the button not pressed', async () => {
    failPut = true;
    const user = userEvent.setup();
    mount();
    const button = await screen.findByRole('button', { name: 'Pin' });
    await user.click(button);
    expect(await screen.findByText('Could not pin this record')).toBeInTheDocument();
    expect(button).toHaveAttribute('aria-pressed', 'false');
  });

  it('is not shown, and nothing is asked, without records.read', async () => {
    permissions = [];
    mount();
    await new Promise((r) => setTimeout(r, 0));
    expect(screen.queryByRole('button', { name: 'Pin' })).toBeNull();
    expect(calls).toEqual([]);
  });
});
