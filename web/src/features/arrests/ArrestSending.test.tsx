// "Sent to other systems" on the arrest: the rule in words for each answer, nothing where no rule is for the arrest, and never a word on
// whether this one was sent, waits or failed.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { joined, needsText, sentByApproval, type ArrestDestination } from './arrestDestinations';

let answer: () => Promise<unknown>;
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  arrestSendingQuery: (id: string) => ({ queryKey: ['arrests', 'detail', id, 'sending'], queryFn: () => answer() }),
}));
const { ArrestSending } = await import('./ArrestSending');

const jail = (change: Partial<ArrestDestination> = {}): ArrestDestination => ({
  connectionId: 'con-1',
  party: 'County Jail',
  jail: 'County Detention Center',
  answer: 'Goes',
  needs: [],
  reasons: [],
  stopped: false,
  ...change,
});
const mount = (children: ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      {children}
    </QueryClientProvider>,
  );
async function open(destinations: ArrestDestination[], courtOrdersLeftOut = true) {
  answer = () => Promise.resolve({ destinations, courtOrdersLeftOut });
  const view = mount(<ArrestSending arrestId="arr-1" />);
  const card = await screen.findByRole('region', { name: 'Sent to other systems' });
  return { ...view, card };
}

it('says where the arrest goes, and why, and is accessible', async () => {
  const { card, container } = await open([jail()]);
  expect(within(card).getByRole('listitem')).toHaveTextContent(
    'Goes to County Jail when it is saved, and again when something in it changes.',
  );
  // In the open, not behind "Why?": who reads "goes" may not take it that the jail has it.
  expect(
    within(card)
      .getByText(/not whether it has arrived\.$/)
      .closest('details'),
  ).toBeNull();
  expect(within(card).getByRole('group')).toHaveTextContent('goes only when something in it changes');
  expect((await axe(container)).violations).toEqual([]);
});

it('says what it lacks, in the order an officer comes to it', async () => {
  const { card } = await open([jail({ answer: 'Waits', needs: ['Person', 'Charge', 'Custody', 'Approval'] })]);
  expect(within(card).getByRole('listitem')).toHaveTextContent(
    'Goes to County Jail once the arrested person is linked, it has a charge, the custody record says that the person was taken to County Detention Center and its report is approved.',
  );
});

it('says why it is held back, and nothing of a stop there', async () => {
  const { card } = await open([
    jail({
      answer: 'HeldBack',
      stopped: true,
      reasons: [{ reason: 'RestrictedByAgency', label: 'Restricted by your agency' }],
    }),
  ]);
  expect(within(card).getByRole('listitem')).toHaveTextContent(
    /^Not sent to County Jail as it is: Restricted by your agency\.$/,
  );
});

it('warns that sending is stopped, so that somebody tells the jail', async () => {
  const { card } = await open([jail({ stopped: true })]);
  expect(card).toHaveTextContent('Sending to County Jail is stopped right now');
});

it('says that court orders are not told of to a reader who is not told, on every arrest', async () => {
  const told = await open([jail()], false);
  expect(told.card).not.toHaveTextContent('court order');
  told.unmount();
  const { card } = await open([jail()], true);
  expect(card).toHaveTextContent('A court order can hold an arrest back without this saying so.');
});

it('shows nothing where no rule is for the arrest, and says so when it could not be read', async () => {
  answer = () => Promise.resolve({ destinations: [], courtOrdersLeftOut: true });
  const none = mount(<ArrestSending arrestId="arr-1" />);
  await new Promise((r) => setTimeout(r, 0));
  expect(none.container).toBeEmptyDOMElement();
  none.unmount();
  answer = () => Promise.reject(new Error('offline'));
  mount(<ArrestSending arrestId="arr-1" />);
  expect(await screen.findByText(/Could not load where this arrest is sent/)).toBeInTheDocument();
});

describe('the words', () => {
  it('joins a list, and leaves out the need that is being answered', () => {
    expect(joined([])).toBe('');
    expect(joined(['a', 'b', 'c'])).toBe('a, b and c');
    expect(needsText(jail({ needs: ['Jail', 'Approval'], jail: null }), 'Approval')).toBe(
      'the custody record says that the jail is that one',
    );
  });

  it('counts as sent by an approval only what lacks nothing else and can be sent', () => {
    const destinations = [
      jail({ party: 'A', needs: ['Approval'] }),
      jail({ party: 'B', needs: ['Charge', 'Approval'] }),
      jail({ party: 'C', needs: ['Approval'], stopped: true }),
      jail({ party: 'D' }),
    ];
    expect(sentByApproval({ destinations, courtOrdersLeftOut: true })).toEqual(['A']);
    expect(sentByApproval(undefined)).toEqual([]);
  });
});
