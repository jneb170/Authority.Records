// The region's narrative templates with the API replaced: which agencies hide each, that a change reaching every agency is asked
// about first, what is sent, and a template somebody else changed meanwhile.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { RegionNarrativeTemplate } from './api';

const mock = vi.hoisted(() => ({ list: vi.fn(), create: vi.fn(), update: vi.fn(), active: vi.fn() }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  regionNarrativeTemplatesQuery: { queryKey: ['narrative-templates', 'region'], queryFn: () => mock.list() as unknown },
  createRegionNarrativeTemplate: (...args: unknown[]) => mock.create(...args) as unknown,
  updateRegionNarrativeTemplate: (...args: unknown[]) => mock.update(...args) as unknown,
  setRegionNarrativeTemplateActive: (...args: unknown[]) => mock.active(...args) as unknown,
}));

const { RegionNarrativeTemplatesScreen } = await import('./RegionNarrativeTemplatesScreen');

const template = (over: Partial<RegionNarrativeTemplate> = {}): RegionNarrativeTemplate => ({
  id: 'r1',
  name: 'Family violence',
  offenseCodes: ['13B'],
  text: 'Relationship: [how they know each other]',
  isActive: true,
  lastChangedUtc: '2026-12-01T10:00:00',
  edition: 2,
  hiddenBy: ['Allen PD'],
  ...over,
});

const show = () =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <RegionNarrativeTemplatesScreen />
    </QueryClientProvider>,
  );

const user = userEvent.setup();
const press = async (name: string) => user.click(await screen.findByRole('button', { name }));

beforeEach(() => {
  mock.list
    .mockReset()
    .mockResolvedValue([template(), template({ id: 'r2', name: 'Theft', offenseCodes: [], isActive: false, hiddenBy: [] })]);
  mock.create.mockReset().mockResolvedValue(template());
  mock.update.mockReset().mockResolvedValue(template());
  mock.active.mockReset().mockResolvedValue(template());
});

describe('the region’s narrative templates', () => {
  it('lists each with the agencies that hide it, and passes axe', async () => {
    const { container } = show();
    const items = within(await screen.findByRole('list', { name: 'Region narrative templates' })).getAllByRole('listitem');
    expect(items[0]).toHaveTextContent('On · Offense codes: 13B');
    expect(items[0]).toHaveTextContent('Hidden by: Allen PD');
    expect(items[1]).toHaveTextContent('Off · Offered for every report');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks before a change reaches every agency, naming those it does not reach, and sends its edition', async () => {
    show();
    await press('Change Family violence');
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: /^Text/ }), ' more');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    const ask = await screen.findByRole('alertdialog', { name: 'Change it in every agency?' });
    expect(ask).toHaveTextContent('These agencies hide it and stay as they are: Allen PD.');
    expect(mock.update).not.toHaveBeenCalled();
    await user.click(within(ask).getByRole('button', { name: 'Change in every agency' }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenCalledWith('r1', {
        name: 'Family violence',
        offenseCodes: ['13B'],
        text: 'Relationship: [how they know each other] more',
        kind: null,
        edition: 2,
      }),
    );
    expect(await screen.findByText('"Family violence" is saved.')).toBeInTheDocument();
  });

  it('changes one that is switched off without asking: it reaches nobody', async () => {
    show();
    await press('Change Theft');
    await user.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.update).toHaveBeenCalledWith('r2', expect.objectContaining({ edition: 2 })));
  });

  it('asks before adding one, and sends nothing when the answer is no', async () => {
    show();
    await press('New template');
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Arson');
    await user.type(within(dialog).getByRole('textbox', { name: /^Text/ }), 'Origin:');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    let ask = await screen.findByRole('alertdialog', { name: 'Add it to every agency?' });
    await user.click(within(ask).getByRole('button', { name: 'Cancel' }));
    expect(mock.create).not.toHaveBeenCalled();
    // The form is as it was left.
    expect(within(dialog).getByRole('textbox', { name: /^Text/ })).toHaveValue('Origin:');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    ask = await screen.findByRole('alertdialog', { name: 'Add it to every agency?' });
    await user.click(within(ask).getByRole('button', { name: 'Add to every agency' }));
    await waitFor(() => expect(mock.create).toHaveBeenCalledWith({ name: 'Arson', offenseCodes: [], text: 'Origin:', kind: null }));
  });

  it('switches one off after asking', async () => {
    show();
    await press('Switch off Family violence');
    const ask = await screen.findByRole('alertdialog', { name: 'Switch it off in every agency?' });
    expect(mock.active).not.toHaveBeenCalled();
    await user.click(within(ask).getByRole('button', { name: 'Switch off' }));
    await waitFor(() => expect(mock.active).toHaveBeenCalledWith('r1', false));
  });

  it('reads the list again when switching one off is refused, so that it shows what is there now', async () => {
    mock.active.mockRejectedValue(new ApiProblem(404, { title: 'Not found', status: 404, code: 'not-found' }));
    show();
    const off = await screen.findByRole('button', { name: 'Switch off Family violence' });
    mock.list.mockResolvedValue([template({ id: 'r2', name: 'Theft' })]);
    await user.click(off);
    await press('Switch off');
    expect(await screen.findByText('Not found')).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText('Family violence')).not.toBeInTheDocument());
  });

  it('keeps what was typed when somebody else changed the template first', async () => {
    mock.update.mockRejectedValue(new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency', detail: 'Changed.' }));
    show();
    await press('Change Family violence');
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByRole('textbox', { name: /^Text/ }), ' mine');
    await user.click(within(dialog).getByRole('button', { name: 'Save' }));
    await press('Change in every agency');
    expect(await within(dialog).findByText('Not saved: this template has changed since you opened it')).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /^Text/ })).toHaveValue('Relationship: [how they know each other] mine');
    expect(mock.list).toHaveBeenCalledTimes(2);
  });
});
