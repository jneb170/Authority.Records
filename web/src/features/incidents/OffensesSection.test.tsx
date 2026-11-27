// The "Not in effect" warning comes from the server's answer (GET /charges/in-effect), never from a charge's own dates:
// a row of the first state list counts as in effect before that list's date.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import type { RecordCharge } from './api';
import { noStagedCharges } from './offenses';

const answer = vi.hoisted(() => ({ value: [] as { chargeId: string; inEffect: boolean }[], asked: [] as string[] }));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  chargesInEffectQuery: (on: string, ids: readonly string[]) => ({
    queryKey: ['charges', 'in-effect', on, ids],
    queryFn: () => {
      answer.asked.push(on);
      return Promise.resolve(answer.value);
    },
  }),
}));
vi.mock('../../components/ChargePicker', () => ({ ChargePicker: () => null, chargeSummary: () => '' }));

const { OffensesSection } = await import('./OffensesSection');

// A first-list DPS row: its effectiveFrom is the list's date, not the offense's.
const burglary = {
  chargeId: 'c1',
  offenseName: 'BURGLARY OF HABITATION',
  isActive: true,
  effectiveFrom: '2025-09-01',
  effectiveTo: null,
} as unknown as RecordCharge;

function show(occurredOnDate: string | undefined, canSearch = true) {
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <OffensesSection
        linked={[burglary]}
        staged={noStagedCharges}
        onAdd={() => undefined}
        onRemove={() => undefined}
        onUndoRemove={() => undefined}
        isEditing={false}
        canSearch={canSearch}
        occurredOnDate={occurredOnDate}
        pickerId="picker"
      />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  answer.value = [];
  answer.asked = [];
});

it('does not flag a first-list charge on an older report when the server says it was in effect', async () => {
  answer.value = [{ chargeId: 'c1', inEffect: true }];
  show('2024-03-01');
  await screen.findByText('BURGLARY OF HABITATION');
  await vi.waitFor(() => expect(answer.asked).toEqual(['2024-03-01']));
  expect(screen.queryByText(/Not in effect/)).not.toBeInTheDocument();
});

it('warns where the server says the charge was not in effect on the occurred-on date', async () => {
  answer.value = [{ chargeId: 'c1', inEffect: false }];
  show('2026-11-20');
  expect(await screen.findByText(/Not in effect on the occurred-on date/)).toBeInTheDocument();
});

it('asks nothing and warns nothing without a date or without charge.read', async () => {
  show(undefined);
  show('2026-11-20', false);
  await new Promise((r) => setTimeout(r, 20));
  expect(answer.asked).toEqual([]);
  expect(screen.queryByText(/Not in effect/)).not.toBeInTheDocument();
});
