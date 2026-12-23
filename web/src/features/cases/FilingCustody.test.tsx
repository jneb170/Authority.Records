// "Custody now" on a new filing, started from the arrest's custody record (arrest to court PR 4), with the API replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { custodyRecord, at } from '../arrests/custodyFixtures';
import type { ArrestCustodyRecord } from '../arrests/api';
import type { CaseFilings } from './api';
import { caseDetail, filings } from './fixtures';

const records: Record<string, ArrestCustodyRecord> = {
  held: custodyRecord({ version: 'v1', answer: 'Jail', atFiling: 'InCustody' }),
  out: custodyRecord({ version: 'v1', answer: 'Jail', releasedAt: at('2026-11-21T09:00') }),
  blank: custodyRecord(),
};

vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('../arrests/api', async (original) => ({
  ...(await original<typeof import('../arrests/api')>()),
  arrestCustodyQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'custody'],
    queryFn: () => Promise.resolve(records[id]),
  }),
}));

const { FilingForm, custodyFromArrest } = await import('./FilingForms');

const arrests = Object.keys(records).map((id, i) => ({
  arrestId: id,
  recordNumber: 30001 + i,
  arrestNum: id,
  nameId: 'n1',
  name: 'Roe, Rick',
  charges: [],
})) as unknown as CaseFilings['arrests'];

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <FilingForm
        kind="start"
        caseId="c1"
        detail={caseDetail()}
        data={filings({ canStartFiling: true, arrests })}
        ctx={{ zone: 'America/Chicago', modes: { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } }}
        onCancel={() => undefined}
        onDone={() => undefined}
      />
    </QueryClientProvider>,
  );
}
const custody = () => screen.getByRole('button', { name: /Custody now/ });
const arrest = async (name: RegExp) => {
  await userEvent.click(screen.getByRole('button', { name: /^(?!.*Custody).*Arrest \(optional\)/ }));
  await userEvent.click(await screen.findByRole('option', { name }));
};

describe('custody now, on a new filing', () => {
  it('follows the arrest chosen until it is answered by hand', async () => {
    mount();
    const own = custody().textContent;
    await arrest(/^held/);
    await waitFor(() => expect(custody()).toHaveTextContent('In custody'));
    await arrest(/^out/);
    expect(
      await screen.findByText("The arrest's custody record says: Taken to jail, then released."),
    ).toBeInTheDocument();
    await waitFor(() => expect(custody()).not.toHaveTextContent('In custody'));
    await arrest(/^blank/);
    await waitFor(() => expect(custody().textContent).toBe(own));

    await userEvent.click(custody());
    await userEvent.click(await screen.findByRole('option', { name: 'Released on bond' }));
    await arrest(/^held/);
    await screen.findByRole('button', { name: /held – Roe, Rick/ });
    expect(custody()).toHaveTextContent('Released on bond');
  });

  it('is only what the record can say: held, or that the person is not', () => {
    expect(custodyFromArrest(custodyRecord({ answer: 'Hospital', atFiling: 'InCustody' }))).toEqual({
      custody: 'InCustody',
      says: undefined,
    });
    expect(custodyFromArrest(custodyRecord({ answer: 'CitedAndReleased' }))).toEqual({
      custody: '',
      says: "The arrest's custody record says: Cited and released.",
    });
    expect(custodyFromArrest(custodyRecord())).toBeUndefined();
  });

  it.each([
    ['Jail', 'Taken to jail, then released.'],
    ['Hospital', 'Held at a hospital, then released.'],
    ['CitedAndReleased', 'Cited and released.'],
    ['ReleasedWithoutCharges', 'Released without charges.'],
    ['OtherAgency', 'Turned over to another agency.'],
  ])('says of %s with a release time only that a person held was released', (answer, said) => {
    expect(custodyFromArrest(custodyRecord({ answer, releasedAt: at('2026-11-21T09:00') }))?.says).toBe(
      `The arrest's custody record says: ${said}`,
    );
  });
});
