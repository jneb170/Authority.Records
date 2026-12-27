// The kind a narrative template names (post-MVP item 12): chosen from the list of the agency the user works in, sent as
// the item's value, and kept as it is where the list cannot be read.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { sessionQuery, type CurrentUser } from '../auth/session';

const mock = vi.hoisted(() => ({ kinds: vi.fn<() => Promise<unknown>>() }));

vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('../api/lookups', async (original) => ({
  ...(await original<typeof import('../api/lookups')>()),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => mock.kinds() }),
}));

const { NarrativeTemplateDialog, templateKindOptions } = await import('./NarrativeTemplateDialog');
const { NarrativeTemplateItem } = await import('./NarrativeTemplateItem');

const kinds = [
  { id: 'k1', label: 'Report', value: 'Report' },
  { id: 'k2', label: 'Witness statement', value: 'Statement' },
];

function show(template: { kind?: string | null } | undefined, permissions: string[]) {
  const save = vi.fn(async () => undefined);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(sessionQuery.queryKey, { userId: 'me', permissions } as unknown as CurrentUser);
  render(
    <QueryClientProvider client={client}>
      <NarrativeTemplateDialog
        title="Template"
        template={template && { name: 'Witness', offenseCodes: [], text: 'Said:', edition: 2, ...template }}
        save={save}
        onCancel={() => undefined}
        onChangedMeanwhile={async () => undefined}
        onSaved={() => undefined}
      >
        <p>Headings only.</p>
      </NarrativeTemplateDialog>
    </QueryClientProvider>,
  );
  return save;
}

beforeEach(() => mock.kinds.mockReset().mockResolvedValue(kinds));

describe('the kind a narrative template names', () => {
  it('offers the agency’s kinds by value, with the one the template names when it is not among them', () => {
    expect(templateKindOptions(kinds, '')).toEqual([
      { id: '', label: 'No kind' },
      { id: 'Report', label: 'Report' },
      { id: 'Statement', label: 'Witness statement' },
    ]);
    expect(templateKindOptions(kinds, 'statement')).toHaveLength(3);
    expect(templateKindOptions(kinds, 'Affidavit').at(-1)).toEqual({
      id: 'Affidavit',
      label: "Affidavit (not in your agency's list)",
    });
    expect(templateKindOptions(undefined, '')).toHaveLength(1);
    // A list that was not read says nothing of what is in it.
    expect(templateKindOptions(undefined, 'Statement').at(-1)).toEqual({ id: 'Statement', label: 'Statement' });
  });

  it('sends the chosen kind as the item’s value', async () => {
    const save = show(undefined, ['picklist.read']);
    const dialog = await screen.findByRole('dialog', { name: 'Template' });
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Name/ }), 'Witness');
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Text/ }), 'Said:');
    await userEvent.click(await within(dialog).findByRole('button', { name: /Kind/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Witness statement' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(save).toHaveBeenCalledWith(
        { name: 'Witness', offenseCodes: [], text: 'Said:', kind: 'Statement' },
        undefined,
      ),
    );
  });

  it('keeps the kind a template has where the list cannot be read', async () => {
    const save = show({ kind: 'Statement' }, []);
    const dialog = await screen.findByRole('dialog', { name: 'Template' });
    expect(within(dialog).queryByRole('button', { name: /Kind/ })).toBeNull();
    expect(within(dialog).getByRole('textbox', { name: 'Kind' })).toHaveValue('Statement');
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Text/ }), ' more');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(save).toHaveBeenCalledWith(
        { name: 'Witness', offenseCodes: [], text: 'Said: more', kind: 'Statement' },
        2,
      ),
    );
    expect(mock.kinds).not.toHaveBeenCalled();
  });
});

describe('the kind in a list of templates', () => {
  const item = (kind: string, permissions: string[]) => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
    client.setQueryData(sessionQuery.queryKey, { userId: 'me', permissions } as unknown as CurrentUser);
    render(
      <QueryClientProvider client={client}>
        <NarrativeTemplateItem
          template={{ name: 'Witness', offenseCodes: [], text: 'Said:', kind }}
          state="On"
          headingLevel={3}
        />
      </QueryClientProvider>,
    );
  };

  it('reads as the agency’s list calls it', async () => {
    item('statement', ['picklist.read']);
    expect(await screen.findByText(/Kind: Witness statement/)).toBeInTheDocument();
  });

  it('is the code where the agency has no such item, or its list cannot be read', async () => {
    item('Affidavit', ['picklist.read']);
    await waitFor(() => expect(mock.kinds).toHaveBeenCalled());
    expect(screen.getByText(/Kind: Affidavit/)).toBeInTheDocument();
    mock.kinds.mockClear();
    item('Statement', []);
    expect(screen.getByText(/Kind: Statement/)).toBeInTheDocument();
    expect(mock.kinds).not.toHaveBeenCalled();
  });
});
