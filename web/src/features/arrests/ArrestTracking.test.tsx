import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem } from '../../api/problems';
import type { ArrestTrackingNumbers, RecordCharge } from './api';
import { fromRead } from './chargeLines';

const texas = {
  stateTrackingNumber: 'Tracking number (TRN)',
  shortStateTrackingNumber: 'TRN',
  stateIdNumber: 'State ID number (SID)',
  chargeNumber: 'Charge suffix (TRS)',
  shortChargeNumber: 'TRS',
  stateTrackingNumberHint: 'Nine digits and a check digit.',
  stateIdNumberHint: 'Up to eight digits.',
  chargeNumberHint: 'A001 for the first charge.',
};
const elsewhere = {
  stateTrackingNumber: 'State tracking number',
  shortStateTrackingNumber: 'Tracking number',
  stateIdNumber: 'State ID number (SID)',
  chargeNumber: 'Charge tracking number',
  shortChargeNumber: 'Charge tracking',
  stateTrackingNumberHint: null,
  stateIdNumberHint: null,
  chargeNumberHint: null,
};
const blank: ArrestTrackingNumbers = {
  bookingNumber: null,
  stateTrackingNumber: null,
  stateIdNumber: null,
  chargeNumbers: [],
  version: null,
  labels: texas,
  sameNumber: [],
  missingDueOn: null,
  saidByOthers: [],
};
let stored: ArrestTrackingNumbers;
let refusal: ApiProblem | undefined;
/** The arrest's charges as the server has them now. */
let onArrest: RecordCharge[] = [];
const sent: unknown[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, params }: { children: React.ReactNode; params?: { arrestId?: string } }) => (
    <a href={`/arrests/${params?.arrestId}`}>{children}</a>
  ),
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  arrestTrackingQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'tracking'],
    queryFn: () => Promise.resolve(stored),
  }),
  arrestChargesQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'charges'],
    queryFn: () => Promise.resolve(onArrest),
  }),
  saveArrestTracking: (_id: string, body: unknown) => {
    sent.push(body);
    return refusal ? Promise.reject(refusal) : Promise.resolve(undefined);
  },
}));

const { ArrestTracking } = await import('./ArrestTracking');

const line = (lineId: string, offenseName: string, counts = 1) =>
  ({
    chargeId: 'c1',
    offenseName,
    arrestLine: { lineId, sequence: 1, counts, offenseDate: null, familyViolence: null },
  }) as unknown as RecordCharge;
const lines = fromRead([line('l1', 'Robbery'), line('l2', 'Theft', 2)]);

function mount(props: Partial<React.ComponentProps<typeof ArrestTracking>> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ArrestTracking arrestId="a1" lines={lines} mayChange settings={{} as AgencySettings} {...props} />
    </QueryClientProvider>,
  );
}
const edit = async () => userEvent.click(await screen.findByRole('button', { name: 'Edit the numbers' }));
const save = () => userEvent.click(screen.getByRole('button', { name: 'Save the numbers' }));
const box = (name: RegExp | string) => screen.getByRole('textbox', { name });

describe('the booking and tracking numbers', () => {
  beforeEach(() => {
    stored = blank;
    refusal = undefined;
    sent.length = 0;
  });

  it('says when the tracking number is due, and saves every number over the version read', async () => {
    stored = {
      ...blank,
      missingDueOn: '2026-11-27',
      version: 'v1',
      chargeNumbers: [{ lineId: 'l1', numbers: ['A001'] }],
    };
    const { container } = mount();
    expect(
      await screen.findByText('Tracking number (TRN) missing. The arrest report is due at the state by Nov 27, 2026.'),
    ).toBeInTheDocument();
    expect(screen.getByRole('listitem')).toHaveTextContent('A001 on charge 1, Robbery');
    await edit();
    expect(box('Booking number')).toHaveFocus();
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.type(box('Booking number'), '26-118');
    await userEvent.type(box('Tracking number (TRN)'), '123456789X');
    await userEvent.type(box('TRS, charge 2: Theft'), 'a002, A003');
    await save();
    expect(await screen.findByText('The numbers are saved.')).toBeInTheDocument();
    expect(sent).toEqual([
      {
        expectedVersion: 'v1',
        bookingNumber: '26-118',
        stateTrackingNumber: '123456789X',
        stateIdNumber: null,
        chargeNumbers: [
          { lineId: 'l1', numbers: ['A001'] },
          { lineId: 'l2', numbers: ['a002', 'A003'] },
        ],
      },
    ]);
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Booking and tracking numbers' })).toHaveFocus());
  });

  it('shows what the jail says with whose word it is and since when, and puts none of it in the numbers', async () => {
    stored = {
      ...blank,
      saidByOthers: [
        { source: 'Example County Jail', kind: 'BookingNumber', value: '26-008812', asOfUtc: '2026-12-21T05:40:00' },
        { source: 'Example County Jail', kind: 'CustodyStatus', value: 'In custody', asOfUtc: '2026-12-21T05:40:00' },
      ],
    };
    const { container } = mount({ settings: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24' } as never });
    expect(await screen.findByRole('heading', { name: 'From other systems' })).toBeInTheDocument();
    expect(screen.getByText('Example County Jail: booking number').nextElementSibling).toHaveTextContent(
      /^26-008812, since .*23:40/,
    );
    expect(screen.getByText('Example County Jail: custody status').nextElementSibling).toHaveTextContent(
      /^In custody, since/,
    );
    expect(screen.getByText('Booking number').nextElementSibling).toHaveTextContent('Not recorded');
    expect((await axe(container)).violations).toEqual([]);
    // Still there beside the form, to type the arrest's own number from.
    await edit();
    expect(box('Booking number')).toHaveValue('');
    expect(screen.getByText('Example County Jail: booking number').nextElementSibling).toHaveTextContent('26-008812');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('keeps what was typed when someone else saved first, and starts again from the newest', async () => {
    stored = { ...blank, version: 'v1', bookingNumber: 'OLD' };
    refusal = new ApiProblem(409, { status: 409, code: 'concurrency' });
    mount();
    await edit();
    await userEvent.type(box('Booking number'), '-MINE');
    stored = { ...blank, version: 'v2', bookingNumber: 'THEIRS' };
    await save();
    expect(await screen.findByText('These numbers changed since you opened them')).toBeInTheDocument();
    expect(box('Booking number')).toHaveValue('OLD-MINE');
    expect(box('Booking number')).toHaveAttribute('readonly');
    expect(screen.getByRole('button', { name: 'Save the numbers' })).toBeDisabled();
    refusal = undefined;
    await userEvent.click(screen.getByRole('button', { name: 'Show the newest numbers' }));
    await waitFor(() => expect(box('Booking number')).toHaveValue('THEIRS'));
    await save();
    await screen.findByText('The numbers are saved.');
    expect(sent.at(-1)).toMatchObject({ expectedVersion: 'v2', bookingNumber: 'THEIRS' });
  });

  it('puts a refused number on its field, and stops more numbers than counts or one given twice', async () => {
    mount();
    await edit();
    await userEvent.type(box('TRS, charge 1: Robbery'), 'A001 A002');
    await save();
    expect(
      await screen.findByRole('link', { name: 'TRS, charge 1: Robbery: A charge of one count has one number.' }),
    ).toBeInTheDocument();
    await userEvent.clear(box(/^TRS, charge 1/));
    await userEvent.type(box(/^TRS, charge 1/), 'a001');
    await userEvent.type(box(/^TRS, charge 2/), 'A001');
    await save();
    expect(await screen.findByRole('link', { name: /A001 is on this arrest twice/ })).toBeInTheDocument();
    expect(sent).toHaveLength(0);
    await userEvent.clear(box(/^TRS, charge 2/));
    refusal = new ApiProblem(422, { status: 422, code: 'arrest.tracking.number', detail: 'That TRN is mistyped.' });
    await userEvent.type(box('Tracking number (TRN)'), '1234567890');
    await save();
    await userEvent.click(await screen.findByRole('link', { name: 'Tracking number (TRN): That TRN is mistyped.' }));
    expect(box('Tracking number (TRN)')).toHaveFocus();
  });

  it('leaves the focus in the field being corrected while another still needs attention', async () => {
    mount();
    await edit();
    await userEvent.type(box(/^TRS, charge 1/), 'A001, A002');
    await userEvent.type(box(/^TRS, charge 2/), 'A003, A004, A005');
    await save();
    expect(await screen.findByText('2 fields need attention')).toBeInTheDocument();
    await userEvent.clear(box(/^TRS, charge 1/));
    expect(box(/^TRS, charge 1/)).toHaveFocus();
    await userEvent.keyboard('A001');
    expect(box(/^TRS, charge 1/)).toHaveValue('A001');
  });

  it('leaves the focus on the section after typed numbers are discarded', async () => {
    mount();
    await edit();
    await userEvent.type(box('Booking number'), '7');
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Discard' }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Booking and tracking numbers' })).toHaveFocus());
    expect(sent).toEqual([]);
  });

  it('reads a number typed with a space as one number', async () => {
    mount();
    await edit();
    await userEvent.type(box(/^TRS, charge 1/), 'a 001');
    await userEvent.type(box(/^TRS, charge 2/), 'A 002 A003');
    await save();
    await screen.findByText('The numbers are saved.');
    expect(sent).toEqual([
      expect.objectContaining({
        chargeNumbers: [
          { lineId: 'l1', numbers: ['a001'] },
          { lineId: 'l2', numbers: ['A002', 'A003'] },
        ],
      }),
    ]);
  });

  it('sends back a number on a charge added since the charges were read, and drops one whose charge is gone', async () => {
    onArrest = [line('l1', 'Robbery'), line('l3', 'Assault')];
    stored = {
      ...blank,
      version: 'v1',
      chargeNumbers: [
        { lineId: 'l3', numbers: ['A003'] },
        { lineId: 'gone', numbers: ['A004'] },
      ],
    };
    mount();
    await edit();
    await userEvent.type(box('Booking number'), '7');
    await save();
    await screen.findByText('The numbers are saved.');
    expect(sent).toEqual([
      expect.objectContaining({
        chargeNumbers: [
          { lineId: 'l1', numbers: [] },
          { lineId: 'l2', numbers: [] },
          { lineId: 'l3', numbers: ['A003'] },
        ],
      }),
    ]);
  });

  it('keeps the Save hotkey to itself: the arrest behind it is not saved', async () => {
    const page = vi.fn();
    document.addEventListener('keydown', page);
    try {
      mount({
        settings: { hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' } } as AgencySettings,
      });
      await edit();
      await userEvent.type(box('Booking number'), '7');
      page.mockClear();
      await userEvent.keyboard('{Alt>}s{/Alt}');
      await screen.findByText('The numbers are saved.');
      expect(sent).toHaveLength(1);
      expect(page.mock.calls.filter(([e]) => (e as KeyboardEvent).key === 's')).toEqual([]);
    } finally {
      document.removeEventListener('keydown', page);
    }
  });

  it('uses the state’s own words: no TRN, TRS or hint of Texas in another state', async () => {
    stored = { ...blank, labels: elsewhere };
    const { container } = mount();
    await edit();
    expect(box('State tracking number')).toBeInTheDocument();
    expect(box('Charge tracking, charge 1: Robbery')).toBeInTheDocument();
    expect(container.textContent).not.toMatch(/TRN|TRS|Texas|DPS|CR-43/);
  });

  it('sends no charge numbers for a role that may not read charges, and offers no change without the right to', async () => {
    stored = { ...blank, chargeNumbers: null };
    const { unmount } = mount({ lines: undefined });
    await edit();
    await userEvent.type(box('Booking number'), '7');
    await save();
    await screen.findByText('The numbers are saved.');
    expect(sent).toEqual([expect.objectContaining({ bookingNumber: '7', chargeNumbers: null })]);
    unmount();
    mount({ mayChange: false });
    expect(await screen.findAllByText('Not recorded')).not.toHaveLength(0);
    expect(screen.queryByRole('button', { name: 'Edit the numbers' })).toBeNull();
  });

  it('leads to another arrest with the same tracking number', async () => {
    stored = {
      ...blank,
      stateTrackingNumber: '123456789X',
      sameNumber: [{ arrestId: 'a9', recordNumber: 30009, arrestNum: 'AR-9' }],
    };
    mount();
    expect(await screen.findByRole('link', { name: 'AR-9' })).toHaveAttribute('href', '/arrests/a9');
  });
});
