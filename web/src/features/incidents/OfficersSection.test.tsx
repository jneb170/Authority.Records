// Post-MVP item 1: the incident screen's Officers section. Read mode lists the officers; edit mode stages a new reporting
// officer from those the server says may report, adds assisting officers from the agency or typed in from another agency,
// and takes them off, each change handed up whole.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { OfficerChoice } from './api';
import { arrestOfficerParts, type StagedOfficer } from './officers';

const server = vi.hoisted(() => ({ choices: [] as OfficerChoice[], asked: [] as string[] }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  officerChoicesQuery: (record = 'incident') => ({
    queryKey: [record, 'officer-choices'],
    queryFn: () => {
      server.asked.push(record);
      return Promise.resolve(server.choices);
    },
  }),
}));

const { OfficersSection } = await import('./OfficersSection');

const me = { userId: 'u-me', name: 'Mia Me' };
const reporting: StagedOfficer = { role: 'Reporting', userId: 'u-me', name: 'Mia Me', badgeNumber: '1001' };

function show(officers: StagedOfficer[], editing: boolean, onChange = vi.fn(), arrest = false) {
  const view = render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <OfficersSection
        officers={officers}
        editing={editing}
        me={me}
        onChange={onChange}
        parts={arrest ? arrestOfficerParts : undefined}
      />
    </QueryClientProvider>,
  );
  return { ...view, onChange };
}

beforeEach(() => {
  server.asked = [];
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

describe('the officers section on an arrest', () => {
  const arresting: StagedOfficer = { role: 'Arresting', userId: 'u-me', name: 'Mia Me', badgeNumber: '1001' };

  it('lists the arresting, transporting and assisting officers in read mode', () => {
    const { unmount } = show(
      [arresting, { role: 'Transporting', userId: null, name: 'Tom Trooper', badgeNumber: 'T-5', otherAgency: 'DPS' }],
      false,
      vi.fn(),
      true,
    );
    expect(screen.getByText('Arresting officer')).toBeInTheDocument();
    expect(screen.getByText('Tom Trooper (#T-5), DPS')).toBeInTheDocument();
    unmount();
    show([arresting], false, vi.fn(), true);
    expect(screen.getByText('Transporting officer')).toBeInTheDocument();
    expect(screen.getAllByText('None')).toHaveLength(2);
  });

  it('asks the arrest’s list, offers as arresting officer only those who may, and names a driver from the agency', async () => {
    const u = userEvent.setup();
    const { onChange, container } = show([arresting], true, vi.fn(), true);
    await u.click(await screen.findByRole('button', { name: /Arresting officer/ }));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Mia Me (#1001)',
      'Olga Officer (#2002)',
    ]);
    expect(server.asked).toEqual(['arrest']);
    await u.keyboard('{Escape}');
    // Anyone in the agency may drive, the arresting officer too.
    await u.click(screen.getByRole('button', { name: /Name the transporting officer from the agency/ }));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'Mia Me (#1001)',
      'Olga Officer (#2002)',
      'Ann Analyst',
    ]);
    await u.click(screen.getByRole('option', { name: 'Ann Analyst' }));
    expect(onChange).toHaveBeenLastCalledWith([
      arresting,
      { role: 'Transporting', userId: 'u-ann', name: 'Ann Analyst', badgeNumber: null },
    ]);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('names an officer of another agency as the driver or as assisting, and takes the driver off', async () => {
    const u = userEvent.setup();
    const driver: StagedOfficer = { role: 'Transporting', userId: 'u-olga', name: 'Olga Officer' };
    const { onChange } = show([arresting, driver], true, vi.fn(), true);
    expect(screen.queryByRole('button', { name: 'Add officer of another agency' })).toBeNull();

    await u.type(screen.getByRole('textbox', { name: 'Name' }), 'Tom Trooper');
    await u.type(screen.getByRole('textbox', { name: 'Agency' }), 'Texas DPS');
    await u.click(screen.getByRole('button', { name: 'Name as transporting officer' }));
    expect(onChange).toHaveBeenLastCalledWith([
      arresting,
      { role: 'Transporting', userId: null, name: 'Tom Trooper', otherAgency: 'Texas DPS', badgeNumber: null },
    ]);

    await u.type(screen.getByRole('textbox', { name: 'Name' }), 'Sam Deputy');
    await u.type(screen.getByRole('textbox', { name: 'Agency' }), 'County SO');
    await u.click(screen.getByRole('button', { name: 'Add as assisting officer' }));
    expect(onChange).toHaveBeenLastCalledWith([
      arresting,
      driver,
      { role: 'Assisting', userId: null, name: 'Sam Deputy', otherAgency: 'County SO', badgeNumber: null },
    ]);

    await u.click(screen.getByRole('button', { name: 'Take Olga Officer off as transporting officer' }));
    expect(onChange).toHaveBeenLastCalledWith([arresting]);
  });

  it('keeps an officer typed before the list was full in view, to be cleared, with nothing that adds one more', async () => {
    const nineteen = Array.from({ length: 19 }, (_, i): StagedOfficer => ({
      role: 'Assisting',
      userId: `u-${i}`,
      name: `Officer ${i}`,
    }));
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const editor = (officers: StagedOfficer[]) => (
      <QueryClientProvider client={client}>
        <OfficersSection officers={officers} editing me={me} onChange={vi.fn()} />
      </QueryClientProvider>
    );
    const { rerender } = render(editor([reporting, ...nineteen]));
    await userEvent.type(screen.getByRole('textbox', { name: 'Name' }), 'Tom Trooper');
    rerender(editor([reporting, ...nineteen, { role: 'Assisting', userId: 'u-ann', name: 'Ann Analyst' }]));
    expect(screen.getByText('A report lists at most 20 assisting officers.')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Name' })).toHaveValue('Tom Trooper');
    expect(screen.queryByRole('button', { name: 'Add officer of another agency' })).not.toBeInTheDocument();
    await userEvent.clear(screen.getByRole('textbox', { name: 'Name' }));
    // Cleared to be typed again, perhaps: the field goes once it is left.
    expect(screen.getByRole('textbox', { name: 'Name' })).toHaveFocus();
    await userEvent.click(screen.getByRole('button', { name: 'Take Officer 0 off' }));
    expect(screen.queryByRole('textbox', { name: 'Name' })).not.toBeInTheDocument();
  });

  it('says so, and keeps what was typed, when the officer of another agency is already named', async () => {
    const u = userEvent.setup();
    const trooper: StagedOfficer = {
      role: 'Transporting',
      userId: null,
      name: 'Tom Trooper',
      otherAgency: 'Texas DPS',
      badgeNumber: null,
    };
    const { onChange } = show([arresting, trooper], true, vi.fn(), true);

    await u.type(screen.getByRole('textbox', { name: 'Name' }), 'tom  trooper');
    await u.type(screen.getByRole('textbox', { name: 'Agency' }), 'TEXAS DPS');
    await u.click(screen.getByRole('button', { name: 'Add as assisting officer' }));
    expect(onChange).not.toHaveBeenCalled();
    expect(screen.getByText(/tom +trooper of TEXAS DPS is already named on this arrest\./)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Name' })).toHaveValue('tom  trooper');

    // Changing what was typed clears the message.
    await u.type(screen.getByRole('textbox', { name: 'Badge or ID number' }), '7');
    expect(screen.queryByText(/is already named on this arrest/)).toBeNull();
  });
});
