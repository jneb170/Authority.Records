// The region's picklist screens with the API replaced: the lists and their state; editing one and what is sent; that a
// publish is reviewed by agency first; the lock; a list somebody else published meanwhile; the agencies a publish missed.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { RegionPicklist, RegionPicklistAgency, RegionPicklistEffect, RegionPicklistSummary } from './api';

const mock = vi.hoisted(() => ({
  lists: vi.fn(),
  list: vi.fn(),
  preview: vi.fn(),
  publish: vi.fn(),
  withdraw: vi.fn(),
}));

vi.mock('@tanstack/react-router', () => ({
  Link: ({ to, params, children }: { to: string; params?: { type: string }; children: ReactNode }) => (
    <a href={`/app${params ? to.replace('$type', params.type) : to}`}>{children}</a>
  ),
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  regionPicklistsQuery: { queryKey: ['region', 'picklists', 'all'], queryFn: () => mock.lists() as unknown },
  regionPicklistQuery: (type: string) => ({
    queryKey: ['region', 'picklists', type],
    queryFn: () => mock.list(type) as unknown,
  }),
  previewRegionPicklist: (...args: unknown[]) => mock.preview(...args) as unknown,
  publishRegionPicklist: (...args: unknown[]) => mock.publish(...args) as unknown,
  withdrawRegionPicklist: (...args: unknown[]) => mock.withdraw(...args) as unknown,
}));

const { RegionPicklistsScreen } = await import('./RegionPicklistsScreen');
const { RegionPicklistScreen } = await import('./RegionPicklistScreen');

const effect = (over: Partial<RegionPicklistEffect> = {}): RegionPicklistEffect => ({
  hasList: true,
  added: [],
  changed: [],
  switchedOff: [],
  keepsOwnLabel: [],
  stillOffered: [],
  keptOff: [],
  notForItsState: [],
  ownStops: [],
  ownItems: 0,
  ownItemsStop: 0,
  ownResumes: 0,
  ...over,
});
const agency = (name: string, over: Partial<RegionPicklistEffect> = {}): RegionPicklistAgency => ({
  agencyId: name,
  name,
  effect: effect(over),
});
const jails: RegionPicklist = {
  type: 'BookingFacility',
  name: 'Booking Facility',
  description: 'Where people are taken.',
  published: true,
  locked: false,
  edition: 3,
  items: [
    { value: 'County', label: 'County jail', isActive: true, published: true, cannotBeSwitchedOff: false },
    { value: 'City', label: 'City holding', isActive: true, published: true, cannotBeSwitchedOff: false },
    { value: 'Fixed', label: 'Hospital', isActive: true, published: true, cannotBeSwitchedOff: true },
  ],
  agencies: [agency('Allen PD', { keepsOwnLabel: ['County jail'] }), agency('Plano PD')],
};
const summary: RegionPicklistSummary = {
  type: 'BookingFacility',
  name: 'Booking Facility',
  description: 'Where people are taken.',
  groupKey: 'records',
  groupName: 'Records',
  published: true,
  locked: true,
  itemCount: 3,
  agenciesWithout: 0,
};

function show(ui: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{ui}</QueryClientProvider>);
}
const screenOf = async (list: Partial<RegionPicklist> = {}) => {
  mock.list.mockResolvedValue({ ...jails, ...list });
  const view = show(<RegionPicklistScreen type="BookingFacility" />);
  await screen.findByRole('heading', { level: 1, name: 'Booking Facility' });
  return view;
};
const button = (name: string | RegExp) => screen.getByRole('button', { name });
/** A dialog that is done gives the focus back some frames later: waited for, or it lands in the next test's screen. */
const focusGivenBack = () => waitFor(() => expect(button('Review and publish')).toHaveFocus());

beforeEach(() => {
  Object.values(mock).forEach((m) => m.mockReset());
  mock.preview.mockResolvedValue([agency('Allen PD', { hasList: false, added: ['Annex'] }), agency('Plano PD')]);
  mock.publish.mockResolvedValue({ edition: 4, copiedTo: ['Allen PD'], notCopiedTo: [] });
  mock.withdraw.mockResolvedValue({ edition: 4, copiedTo: [], notCopiedTo: [] });
});

it('lists each picklist with whether it is published, locked and in every agency', async () => {
  mock.lists.mockResolvedValue([
    summary,
    { ...summary, type: 'Court', name: 'Court', published: false, locked: false },
  ]);
  const { container } = show(<RegionPicklistsScreen />);
  const card = (await screen.findByRole('link', { name: 'Booking Facility' })).closest('li');
  expect(card).toHaveTextContent('PublishedLocked3 items');
  expect(screen.getByRole('link', { name: 'Court' })).toHaveAttribute('href', '/app/region/picklists/Court');
  expect(screen.getByText('1 of 2 lists published.')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);

  await userEvent.type(screen.getByRole('searchbox', { name: 'Find a picklist' }), 'court');
  expect(await screen.findByText('1 of 2 lists match.')).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: 'Booking Facility' })).not.toBeInTheDocument();
});

it('says what each agency has of the list and keeps of its own', async () => {
  const { container } = await screenOf();
  expect(screen.getByText('Using the list as it is: Plano PD.')).toBeInTheDocument();
  expect(screen.getByText('Keeps its own label for County jail.')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('takes a new item only with a code of its own', async () => {
  const user = userEvent.setup();
  await screenOf();
  await user.click(button('Add item'));
  const dialog = screen.getByRole('dialog', { name: 'Add an item' });
  await user.keyboard('county{Enter}');
  expect(dialog).toHaveTextContent('The list already has an item with that code.');
  expect(dialog).toHaveTextContent('Enter the label.');
  expect(within(dialog).getByRole('textbox', { name: /Code/ })).toHaveFocus();
});

it('publishes what was edited, in order, only from a review that names what changes in each agency', async () => {
  const user = userEvent.setup();
  await screenOf();
  await user.click(button('Add item'));
  await user.keyboard(' Annex {Tab}Annex{Enter}');

  await user.click(button('Change County jail'));
  let dialog = screen.getByRole('dialog', { name: 'Change “County jail”' });
  await user.clear(within(dialog).getByRole('textbox', { name: /Label/ }));
  await user.keyboard('Central jail{Enter}');

  await user.click(button('Switch off City holding'));
  await user.click(button('Move Annex up'));
  expect(screen.getByText('“Annex” is now 3 of 4.')).toBeInTheDocument();
  expect(screen.getByText('Your changes are not saved until you publish the list.')).toBeInTheDocument();
  expect(mock.preview).not.toHaveBeenCalled();

  await user.click(button('Review and publish'));
  dialog = await screen.findByRole('dialog', { name: 'Publish Booking Facility' });
  expect(within(dialog).getByRole('heading', { name: 'Check before you publish' })).toHaveFocus();
  expect(dialog).toHaveTextContent('1 of 2 agencies changes:Allen PDGets Annex.');
  expect(mock.publish).not.toHaveBeenCalled();

  await user.click(within(dialog).getByRole('button', { name: 'Publish to the region' }));
  expect(await screen.findByText('Booking Facility is published. One agency’s list changed.')).toBeInTheDocument();
  const [type, items, locked, edition] = mock.publish.mock.calls[0] as [
    string,
    RegionPicklist['items'],
    boolean,
    number,
  ];
  expect([type, locked, edition]).toEqual(['BookingFacility', false, 3]);
  expect(items.map((i) => [i.value, i.label, i.isActive])).toEqual([
    ['County', 'Central jail', true],
    ['City', 'City holding', false],
    ['Annex', 'Annex', true],
    ['Fixed', 'Hospital', true],
  ]);
  expect(screen.queryByText('Your changes are not saved until you publish the list.')).not.toBeInTheDocument();
  await focusGivenBack();
});

it('offers to remove only an item no agency has, and to switch off only one that can be', async () => {
  const user = userEvent.setup();
  await screenOf();
  expect(screen.queryByRole('button', { name: /Remove/ })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'Switch off Hospital' })).not.toBeInTheDocument();
  expect(button('Move County jail up')).toBeDisabled();
  expect(button('Move Hospital down')).toBeDisabled();

  await user.click(button('Add item'));
  await user.keyboard('New{Tab}New jail{Enter}');
  await user.click(button('Remove New jail'));
  expect(screen.queryByText('New jail')).not.toBeInTheDocument();
  await waitFor(() => expect(button('Add item')).toHaveFocus());
});

it('says what a lock means before it is placed, and lets the list go only as a whole', async () => {
  const user = userEvent.setup();
  await screenOf();
  await user.click(screen.getByRole('checkbox', { name: /Lock it for every agency/ }));
  await user.click(button('Review and publish'));
  const dialog = await screen.findByRole('dialog', { name: 'Publish Booking Facility' });
  expect(dialog).toHaveTextContent('Locked, no agency can add, change or switch off an item');
  expect((mock.preview.mock.calls[0] as [string, { locked: boolean }])[1].locked).toBe(true);
  await user.click(within(dialog).getByRole('button', { name: 'Back' }));

  // Stop publishing is not offered over edits it would discard.
  expect(screen.queryByRole('button', { name: 'Stop publishing' })).not.toBeInTheDocument();
  await user.click(button('Discard changes'));
  await user.click(button('Stop publishing'));
  const stop = await screen.findByRole('dialog', { name: 'Stop publishing Booking Facility' });
  expect(mock.preview).toHaveBeenLastCalledWith('BookingFacility', undefined);
  await user.click(within(stop).getByRole('button', { name: 'Stop publishing' }));
  expect(await screen.findByText(/The region no longer publishes Booking Facility/)).toBeInTheDocument();
  expect(mock.withdraw).toHaveBeenCalledWith('BookingFacility', 3);
  await focusGivenBack();
});

it('never publishes over a newer list, and offers to load it', async () => {
  const user = userEvent.setup();
  await screenOf();
  mock.publish.mockRejectedValue(new ApiProblem(409, { code: 'concurrency', title: 'Changed' }));
  await user.click(button('Switch off City holding'));
  await user.click(button('Review and publish'));
  const dialog = await screen.findByRole('dialog');
  await user.click(within(dialog).getByRole('button', { name: 'Publish to the region' }));
  expect(await within(dialog).findByText(/this list has changed since you opened it/)).toBeInTheDocument();
  expect(within(dialog).queryByRole('button', { name: 'Publish to the region' })).not.toBeInTheDocument();

  mock.list.mockResolvedValue({ ...jails, edition: 4, items: jails.items.slice(0, 1) });
  await user.click(within(dialog).getByRole('button', { name: 'Load the newest list' }));
  expect(await screen.findByText('This is the list as the region has it now.')).toBeInTheDocument();
  await waitFor(() => expect(screen.queryByText('City holding')).not.toBeInTheDocument());
});

it('confirms the edition that was reviewed, whatever has loaded since', async () => {
  const user = userEvent.setup();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  mock.list.mockResolvedValue(jails);
  render(
    <QueryClientProvider client={client}>
      <RegionPicklistScreen type="BookingFacility" />
    </QueryClientProvider>,
  );
  await user.click(await screen.findByRole('button', { name: 'Stop publishing' }));
  const dialog = await screen.findByRole('dialog', { name: 'Stop publishing Booking Facility' });

  // Another administrator publishes, and this window loads the list again when it is next looked at.
  mock.list.mockResolvedValue({
    ...jails,
    edition: 4,
    items: jails.items.map((i) => ({ ...i, label: `Newer ${i.label}` })),
  });
  await act(() => client.invalidateQueries());
  expect(await screen.findAllByText('Newer County jail')).not.toHaveLength(0);
  await user.click(within(dialog).getByRole('button', { name: 'Stop publishing' }));
  expect(mock.withdraw).toHaveBeenCalledWith('BookingFacility', 3);
  await focusGivenBack();
});

it('can switch on, or remove, an item of a list that was never published', async () => {
  const user = userEvent.setup();
  const items = jails.items.map((i) => ({ ...i, published: false, isActive: i.value !== 'City' }));
  await screenOf({ published: false, edition: 0, items });
  await user.click(button('Switch on City holding'));
  expect(button('Switch off City holding')).toHaveFocus();
  expect(button('Remove City holding')).toBeInTheDocument();
});

it('names the agencies a publish missed until it is published again', async () => {
  await screenOf({ agencies: [agency('Allen PD', { hasList: false, added: ['County jail'] }), agency('Plano PD')] });
  const warning = screen.getByText('Not every agency has this list').closest('[role]');
  expect(warning).toHaveTextContent('Allen PD: the list as published still has to be copied there.');
});

it('says when the region can publish no such list', async () => {
  mock.list.mockRejectedValue(new ApiProblem(404, { code: 'not-found', title: 'Not found' }));
  show(<RegionPicklistScreen type="VehicleMake" />);
  expect(await screen.findByRole('heading', { level: 1, name: 'Not a picklist' })).toBeInTheDocument();
});
