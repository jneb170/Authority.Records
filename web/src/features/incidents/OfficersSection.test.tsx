// Post-MVP item 1: the incident screen's Officers section. Read mode lists the officers; edit mode stages a new reporting
// officer from those the server says may report, adds assisting officers from the agency or typed in from another agency,
// and takes them off, each change handed up whole.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { OfficerChoice } from './api';
import type { StagedOfficer } from './officers';

const server = vi.hoisted(() => ({ choices: [] as OfficerChoice[] }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  officerChoicesQuery: () => ({
    queryKey: ['incidents', 'officer-choices'],
    queryFn: () => Promise.resolve(server.choices),
  }),
}));

const { OfficersSection } = await import('./OfficersSection');

const me = { userId: 'u-me', name: 'Mia Me' };
const reporting: StagedOfficer = { role: 'Reporting', userId: 'u-me', name: 'Mia Me', badgeNumber: '1001' };

function show(officers: StagedOfficer[], editing: boolean, onChange = vi.fn()) {
  const view = render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <OfficersSection officers={officers} editing={editing} me={me} onChange={onChange} />
    </QueryClientProvider>,
  );
  return { ...view, onChange };
}

beforeEach(() => {
  server.choices = [
    { userId: 'u-me', name: 'Mia Me', badgeNumber: '1001', canReport: true },
    { userId: 'u-olga', name: 'Olga Officer', badgeNumber: '2002', canReport: true },
    { userId: 'u-ann', name: 'Ann Analyst', badgeNumber: null, canReport: false },
  ];
});

describe('the officers section', () => {
  it('lists the officers in read mode, and says when none are named', () => {
    const { unmount } = show(
      [
        reporting,
        { role: 'Assisting', userId: null, name: 'Tom Trooper', badgeNumber: 'T-5', otherAgency: 'Texas DPS' },
      ],
      false,
    );
    expect(screen.getByText('Mia Me (#1001)')).toBeInTheDocument();
    expect(screen.getByText('Tom Trooper (#T-5), Texas DPS')).toBeInTheDocument();
    unmount();
    show([], false);
    expect(screen.getByText('Not named')).toBeInTheDocument();
    expect(screen.getByText('None')).toBeInTheDocument();
  });

  it('offers as reporting officer only those who may report', async () => {
    const u = userEvent.setup();
    const { onChange, container } = show([reporting], true);
    await u.click(await screen.findByRole('button', { name: /Reporting officer/ }));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Mia Me (#1001)',
      'Olga Officer (#2002)',
    ]);
    await u.click(screen.getByRole('option', { name: 'Olga Officer (#2002)' }));
    expect(onChange).toHaveBeenLastCalledWith([
      { role: 'Reporting', userId: 'u-olga', name: 'Olga Officer', badgeNumber: '2002', otherAgency: null },
    ]);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('adds an assisting officer from the agency, anyone but those already named', async () => {
    const u = userEvent.setup();
    const { onChange } = show([reporting], true);
    await u.click(await screen.findByRole('button', { name: /Add an assisting officer from the agency/ }));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Olga Officer (#2002)',
      'Ann Analyst',
    ]);
    await u.click(screen.getByRole('option', { name: 'Ann Analyst' }));
    expect(onChange).toHaveBeenLastCalledWith([
      reporting,
      { role: 'Assisting', userId: 'u-ann', name: 'Ann Analyst', badgeNumber: null },
    ]);
  });

  it('adds an officer of another agency once their name and agency are given, and takes one off', async () => {
    const u = userEvent.setup();
    const { onChange } = show([reporting, { role: 'Assisting', userId: 'u-olga', name: 'Olga Officer' }], true);
    const add = screen.getByRole('button', { name: 'Add officer of another agency' });

    await u.type(screen.getByRole('textbox', { name: 'Name' }), 'Tom Trooper');
    await u.click(add);
    expect(onChange).not.toHaveBeenCalled();
    expect(screen.getAllByText('Give the officer’s name and their agency.').length).toBeGreaterThan(0);

    await u.type(screen.getByRole('textbox', { name: 'Agency' }), 'Texas DPS');
    await u.type(screen.getByRole('textbox', { name: 'Badge or ID number' }), 'T-5');
    await u.click(add);
    expect(onChange).toHaveBeenLastCalledWith([
      reporting,
      { role: 'Assisting', userId: 'u-olga', name: 'Olga Officer' },
      { role: 'Assisting', userId: null, name: 'Tom Trooper', otherAgency: 'Texas DPS', badgeNumber: 'T-5' },
    ]);
    expect(screen.getByRole('textbox', { name: 'Name' })).toHaveValue('');

    await u.click(screen.getByRole('button', { name: 'Take Olga Officer off' }));
    expect(onChange).toHaveBeenLastCalledWith([reporting]);
  });
});
