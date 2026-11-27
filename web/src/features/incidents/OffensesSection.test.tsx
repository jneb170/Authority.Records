// The "Not in effect" warning comes from the server's answer (GET /charges/in-effect), never from a charge's own dates:
// a row of the first state list counts as in effect before that list's date (#329).
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import type { Charge } from './api';
import { noStagedCharges, type StagedCharges } from './offenses';

const server = vi.hoisted(() => ({
  answer: (ids: readonly string[]): { chargeId: string; inEffect: boolean }[] =>
    ids.map((chargeId) => ({ chargeId, inEffect: true })),
  fail: false,
  asked: [] as { on: string; ids: readonly string[] }[],
}));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  chargesInEffectQuery: (on: string, ids: readonly string[]) => ({
    queryKey: ['charges', 'in-effect', on, ids],
    queryFn: () => {
      server.asked.push({ on, ids });
      return server.fail ? Promise.reject(new Error('down')) : Promise.resolve(server.answer(ids));
    },
  }),
}));
vi.mock('../../components/ChargePicker', () => ({ ChargePicker: () => null, chargeSummary: () => '' }));

const { OffensesSection } = await import('./OffensesSection');

// A first-list DPS charge, offered by the picker for a 2024 date: its effectiveFrom is the list's date, not the offense's.
const burglary = {
  id: 'c1',
  offenseName: 'BURGLARY OF HABITATION',
  isActive: true,
  effectiveFrom: '2025-09-01',
  effectiveTo: null,
} as unknown as Charge;
const staged = (...add: Charge[]): StagedCharges => ({ ...noStagedCharges, add });

function show(occurredOnDate: string | undefined, charges: StagedCharges = staged(burglary), canSearch = true) {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <OffensesSection
        linked={[]}
        staged={charges}
        onAdd={() => undefined}
        onRemove={() => undefined}
        onUndoRemove={() => undefined}
        isEditing
        canSearch={canSearch}
        occurredOnDate={occurredOnDate}
        pickerId="picker"
      />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  server.answer = (ids) => ids.map((chargeId) => ({ chargeId, inEffect: true }));
  server.fail = false;
  server.asked = [];
});

it('does not flag a first-list charge staged on a 2024 report when the server says it was in effect', async () => {
  show('2024-03-01');
  await vi.waitFor(() => expect(server.asked).toEqual([{ on: '2024-03-01', ids: ['c1'] }]));
  expect(screen.queryByText(/Not in effect/)).not.toBeInTheDocument();
});

it('warns where the server says the charge was not in effect on the occurred-on date', async () => {
  server.answer = (ids) => ids.map((chargeId) => ({ chargeId, inEffect: false }));
  show('2026-11-20');
  expect(await screen.findByText(/Not in effect on the occurred-on date/)).toBeInTheDocument();
});

it('asks nothing and warns nothing without a date or without charge.read', async () => {
  show(undefined);
  show('2026-11-20', staged(burglary), false);
  await new Promise((r) => setTimeout(r, 500));
  expect(server.asked).toEqual([]);
  expect(screen.queryByText(/Not in effect/)).not.toBeInTheDocument();
});

it('asks about more than 100 charges in requests of at most 100', async () => {
  const many = Array.from({ length: 101 }, (_, i) => ({ ...burglary, id: `c${String(i).padStart(3, '0')}` }) as Charge);
  show('2026-11-20', staged(...many));
  await vi.waitFor(() => expect(server.asked.map((a) => a.ids.length).sort((a, b) => a - b)).toEqual([1, 100]));
});

it('says so when the check could not be made, rather than nothing', async () => {
  server.fail = true;
  show('2026-11-20');
  expect(await screen.findByText('Could not check the charges against the occurred-on date.')).toBeInTheDocument();
});
