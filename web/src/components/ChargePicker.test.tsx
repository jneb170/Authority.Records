// The charge picker's options as the catalogue search returns them (Brief Q, write-flow audit item 6), in the server's
// order: the picker says "no statute" on a generic charge, whose statute, if any, is the DPS marker of a generic Class C
// code.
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
  const onTyping = vi.fn();
  const { container } = render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ChargePicker id="charge" effectiveOn="2026-11-20" onChoose={chosen} onTyping={onTyping} />
    </QueryClientProvider>,
  );
  await userEvent.type(screen.getByRole('combobox', { name: 'Add an offense' }), term);
  // The list says "Searching…" until the answer comes: wait for the answer's first option.
  await screen.findByRole('option', { name: /^BURGLARY OF HABITATION/ });
  const options = screen.getAllByRole('option');
  return { options, chosen, onTyping, container };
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

  it('tells the form it stands in while its box holds text nothing was chosen from, and not once something was', async () => {
    const { onTyping } = await search('burglary');
    expect(onTyping.mock.calls).toEqual([[true]]);
    await userEvent.click(screen.getByRole('option', { name: /^BURGLARY OF HABITATION/ }));
    expect(onTyping.mock.calls).toEqual([[true], [false]]);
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

// Post-MVP item 11: the server finds by shorthand and by value; the picker shows what the answer says.
const theft = (id: string, literal: string, readable: string, over: Partial<Charge> = {}) =>
  charge({
    id,
    offenseName: literal,
    readableName: readable,
    levelLabel: 'Class B misdemeanor',
    statuteCode: 'PC',
    statuteCitation: '31.03(e)(2)(A)',
    statuteLabel: 'PC 31.03(e)(2)(A)',
    dpsOffenseCode: '23990192',
    gradedByValue: true,
    ...over,
  });

async function type(term: string, rows: Charge[]) {
  mock.search.mockResolvedValue(rows);
  const chosen = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <ChargePicker id="charge" effectiveOn="2026-11-20" onChoose={chosen} />
    </QueryClientProvider>,
  );
  const box = screen.getByRole('combobox', { name: 'Add an offense' });
  await userEvent.type(box, term);
  // The list says "Searching…" until the answer comes: wait for the answer's first option.
  await screen.findAllByRole('option', { name: /theft|burglary/i });
  return { box, options: screen.getAllByRole('option'), chosen };
}

describe('ChargePicker, finding faster', () => {
  it('shows a readable name above the state’s literal, which is what the record will say', async () => {
    const { options, chosen } = await type('theft', [
      theft('a', 'THEFT PROP >=$100<$750', 'Theft, $100 to under $750'),
    ]);
    expect(options[0]).toHaveAccessibleName(
      /^Theft, \$100 to under \$750.*THEFT PROP >=\$100<\$750 · Class B misdemeanor/,
    );
    expect(options[0]).toHaveTextContent(
      'THEFT PROP >=$100<$750 · Class B misdemeanor · PC 31.03(e)(2)(A) · DPS 23990192',
    );
    await userEvent.click(screen.getByRole('option', { name: /^Theft, \$100 to under/ }));
    expect(chosen).toHaveBeenCalledWith(expect.objectContaining({ id: 'a', offenseName: 'THEFT PROP >=$100<$750' }));
  });

  it('marks the charge a typed value suggests, as graded by value alone', async () => {
    const { box, options } = await type('theft 450', [
      theft('a', 'THEFT PROP >=$100<$750', 'Theft, $100 to under $750', { suggestedForValue: 450 }),
      theft('b', 'THEFT PROP <$100', 'Theft, under $100'),
    ]);
    expect(options[0]).toHaveTextContent('For a value of $450, by value alone');
    expect(options[0]).toHaveAccessibleName(/For a value of \$450, by value alone/);
    expect(options[1]).not.toHaveTextContent('For a value of');
    // A value is typed: nothing asks for one.
    expect(box).not.toHaveAccessibleDescription(/Add the value/);
  });

  it('says what a value does when charges graded by value are listed without one', async () => {
    const { box } = await type('theft', [
      theft('a', 'THEFT PROP >=$100<$750', 'Theft, $100 to under $750'),
      theft('b', 'THEFT PROP <$100', 'Theft, under $100', { levelLabel: 'Class C misdemeanor' }),
    ]);
    expect(box).toHaveAccessibleDescription(/Add the value to see its grade, for example: theft 450\./);
  });

  it('says so where no charge offered is for the value typed, and keeps the others listed', async () => {
    const { box, options } = await type('theft 450', [
      theft('b', 'THEFT PROP <$100', 'Theft, under $100', { notForValue: 450 }),
    ]);
    expect(options[0]).toHaveTextContent('Not for a value of $450');
    expect(options[0]).toHaveAccessibleName(/Not for a value of \$450/);
    expect(box).not.toHaveAccessibleDescription(/Add the value/);
  });

  it('asks for no value where one grade alone is offered, as on a citation', async () => {
    // Two charges of it: the agency's own row and the state list's general one.
    const { box } = await type('theft', [
      theft('b', 'THEFT PROP <$100', 'Theft, under $100', { levelLabel: 'Class C misdemeanor' }),
      theft('c', 'THEFT CLASS C', '', { levelLabel: 'Class C misdemeanor' }),
    ]);
    expect(box).not.toHaveAccessibleDescription(/Add the value/);
  });

  it('asks for no value where no charge listed is graded by one', async () => {
    const { box } = await type('burglary', answer);
    expect(box).toHaveAccessibleDescription(/Charges in effect on/);
    expect(box).not.toHaveAccessibleDescription(/Add the value/);
  });

  it('writes a value with its cents only where there are some', async () => {
    const { formatChargeValue } = await import('./ChargePicker');
    expect([450, 1200, 1200.5, 99.99].map(formatChargeValue)).toEqual(['$450', '$1,200', '$1,200.50', '$99.99']);
  });
});
