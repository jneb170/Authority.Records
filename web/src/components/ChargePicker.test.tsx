// The charge picker's options as the catalogue search returns them (Brief Q, write-flow audit item 6): the server lists
// the charges that cite a statute first, and the picker says "no statute" on a generic one, whose statute, if any, is
// the DPS marker of a generic Class C code.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Charge } from '../api/lookups';

const mock = vi.hoisted(() => ({ search: vi.fn<(q: string) => Promise<unknown>>() }));

vi.mock('../api/lookups', async (original) => ({
  ...(await original<typeof import('../api/lookups')>()),
  chargeSearchQuery: (q: string) => ({ queryKey: ['charges', 'search', q], queryFn: () => mock.search(q) }),
}));

const { ChargePicker } = await import('./ChargePicker');

const charge = (over: Partial<Charge>) =>
  ({
    id: 'c',
    jurisdictionId: 'j',
    agencyId: 'a',
    offenseName: 'Charge',
    ucrCategory: '',
    nibrsGroup: '',
    crimeAgainst: '',
    ucrCode: '',
    chargeLevel: 'Felony',
    stateClass: null,
    isCitationEligible: false,
    isActive: true,
    citesStatute: true,
    ...over,
  }) as Charge;

// In the server's order: the DPS row with its statute, then the generic rows.
const answer: Charge[] = [
  charge({
    id: 'dps',
    offenseName: 'BURGLARY OF HABITATION',
    levelLabel: 'Felony, 2nd degree',
    statuteCode: 'PC',
    statuteCitation: '30.02(c)(2)',
    statuteLabel: 'PC 30.02(c)(2)',
    dpsOffenseCode: '22990001',
    nibrsLabel: '220',
  }),
  charge({
    id: 'generic',
    offenseName: 'Burglary',
    levelLabel: 'Felony, degree per statute',
    nibrsLabel: '220',
    citesStatute: false,
  }),
  charge({
    id: 'class-c',
    offenseName: 'THEFT CLASS C',
    levelLabel: 'Class C misdemeanor',
    statuteCode: 'X',
    statuteCitation: 'CLASS C',
    statuteLabel: 'no statute',
    dpsOffenseCode: '23999999',
    nibrsLabel: 'agency decision (LAD)',
    citesStatute: false,
  }),
];

async function search(term: string) {
  mock.search.mockResolvedValue(answer);
  const chosen = vi.fn();
  const { container } = render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ChargePicker id="charge" effectiveOn="2026-11-20" onChoose={chosen} />
    </QueryClientProvider>,
  );
  await userEvent.type(screen.getByRole('combobox', { name: 'Add an offense' }), term);
  // The list says "Searching…" until the answer comes: wait for the answer's first option.
  await screen.findByRole('option', { name: /^BURGLARY OF HABITATION/ });
  const options = screen.getAllByRole('option');
  return { options, chosen, container };
}

describe('ChargePicker', () => {
  it('lists the options in the order the server gives, the statute in full first', async () => {
    const { options } = await search('burglary');
    expect(mock.search).toHaveBeenCalledWith('burglary');
    expect(options.map((o) => within(o).getByText(/BURGLARY|Burglary|THEFT/).textContent)).toEqual([
      'BURGLARY OF HABITATION',
      'Burglary',
      'THEFT CLASS C',
    ]);
    expect(options[0]).toHaveTextContent('Felony, 2nd degree · PC 30.02(c)(2) · DPS 22990001 · NIBRS 220');
  });

  it('says "no statute" on a generic charge, in its line and its accessible name', async () => {
    const { options } = await search('burglary');
    expect(options[1]).toHaveTextContent('Felony, degree per statute · no statute · NIBRS 220');
    expect(options[1]).toHaveAccessibleName(/^Burglary.*no statute/);
    expect(options[0]).not.toHaveTextContent('no statute');
  });

  it("shows a DPS generic Class C code as citing no statute, not DPS's X CLASS C marker", async () => {
    const { options } = await search('theft');
    expect(options[2]).toHaveTextContent(
      'Class C misdemeanor · no statute · DPS 23999999 · NIBRS agency decision (LAD)',
    );
    expect(options[2]).not.toHaveTextContent('X CLASS C');
  });

  it('chooses a generic charge like any other, and passes axe with the list open', async () => {
    const { chosen, container } = await search('burglary');
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(screen.getByRole('option', { name: /^Burglary.*no statute/ }));
    expect(chosen).toHaveBeenCalledWith(expect.objectContaining({ id: 'generic' }));
  });
});
