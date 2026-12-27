// What a narrative is and who wrote it (post-MVP item 12), on the narratives card with the API replaced: the kind beside
// the title, the writer's name and badge, the kind a new narrative starts as, and what a save says of the kind.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { onTestFinished, vi } from 'vitest';
import { ApiProblem } from '../api/problems';
import type { AgencySettings } from '../api/agency';
import type { Narrative } from '../api/narratives';
import type { CurrentUser } from '../auth/session';

const mock = vi.hoisted(() => ({
  list: vi.fn<() => Promise<unknown>>(),
  kinds: vi.fn<() => Promise<unknown>>(),
  offered: vi.fn<() => Promise<unknown>>(),
  save: vi.fn<(id: string, body: unknown) => Promise<unknown>>(),
  add: vi.fn<(title: string, content: string, kindId: string | null) => Promise<unknown>>(),
}));

vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('../api/lookups', async (original) => ({
  ...(await original<typeof import('../api/lookups')>()),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => mock.kinds() }),
}));
vi.mock('../api/narrativeTemplates', () => ({
  narrativeTemplatesForReportQuery: (codes: readonly string[]) => ({
    queryKey: ['narrative-templates', 'for-report', codes],
    queryFn: () => mock.offered(),
  }),
}));
vi.mock('../api/narratives', async (original) => ({
  ...(await original<typeof import('../api/narratives')>()),
  saveNarrative: mock.save,
  readNarrative: async (id: string) => ((await mock.list()) as Narrative[]).find((n) => n.id === id),
  narrativeLockRoutes: (id: string) => ({
    acquire: async () => undefined,
    renew: async () => undefined,
    release: async () => undefined,
    releaseUrl: `/api/v1/narratives/${id}/lock`,
  }),
}));

const { NarrativesSection } = await import('./NarrativesSection');
const { writtenLine, kindIdByValue, narrativeKindOptions } = await import('./NarrativeKind');
type NarrativeOwner = import('./NarrativesSection').NarrativeOwner;

const kinds = [
  { id: 'k-report', label: 'Report', value: 'Report' },
  { id: 'k-arrest', label: 'Arrest narrative', value: 'ArrestNarrative' },
  { id: 'k-statement', label: 'Witness statement', value: 'Statement' },
];

const narrative = (over: Partial<Narrative> = {}) =>
  ({
    id: 'n1',
    version: 'v1',
    title: 'Initial report',
    content: 'Officer arrived.',
    isSupplement: false,
    isLocked: false,
    lockedByUserId: null,
    createdAtUtc: '2026-12-24T20:05:00Z',
    updatedAtUtc: '2026-12-24T20:05:00Z',
    ...over,
  }) as Narrative;

const reader = (...more: string[]) =>
  ({
    userId: 'me',
    permissions: ['records.read', 'records.write', 'records.delete', 'incident.write', ...more],
  }) as unknown as CurrentUser;

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Ctrl+S', release: 'Escape' },
} as unknown as AgencySettings;

function show(owner: Partial<NarrativeOwner> = {}, user = reader('picklist.read')) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <h2 id="sec-narratives" tabIndex={-1}>
        Narratives
      </h2>
      <NarrativesSection
        owner={{
          list: { queryKey: ['owners', 'o1', 'narratives'], queryFn: () => mock.list() as Promise<Narrative[]> },
          add: mock.add,
          mayWrite: true,
          mayDelete: true,
          isEditing: true,
          onActivity: () => undefined,
          noun: 'report',
          ...owner,
        }}
        user={user}
        settings={settings}
        addTitleId="new-narrative-title"
        headingId="sec-narratives"
      />
    </QueryClientProvider>,
  );
}

/** The add form's kind select: the button that opens its list. */
const kindButton = (form: HTMLElement) => within(form).getByRole('button', { name: /Kind/ });

async function choose(form: HTMLElement, option: string) {
  await userEvent.click(kindButton(form));
  await userEvent.click(await screen.findByRole('option', { name: option }));
}

beforeEach(() => {
  for (const fn of Object.values(mock)) fn.mockReset();
  mock.list.mockResolvedValue([]);
  mock.kinds.mockResolvedValue(kinds);
  mock.offered.mockResolvedValue([]);
  mock.save.mockResolvedValue(undefined);
  mock.add.mockResolvedValue(undefined);
});

describe('what a narrative is and who wrote it, as read', () => {
  it('shows the kind after "Supplement", and the writer with their badge number', async () => {
    mock.list.mockResolvedValue([
      narrative({
        isSupplement: true,
        kindId: 'k-statement',
        kind: 'Witness statement',
        writtenBy: { name: 'R. Morales', badgeNumber: '4127', automatic: false },
      }),
    ]);
    show();
    const heading = await screen.findByRole('heading', { name: /Initial report/ });
    expect(heading).toHaveTextContent('Initial reportSupplementWitness statement');
    expect(screen.getByText('Written by R. Morales (4127), Dec 24, 2026, 14:05 CST')).toBeInTheDocument();
  });

  it('shows no kind on a narrative that has none, and reads as before without the writers', async () => {
    mock.list.mockResolvedValue([narrative()]);
    show();
    const heading = await screen.findByRole('heading', { name: /Initial report/ });
    expect(heading).toHaveTextContent(/^Initial report$/);
    expect(screen.getByText('Written Dec 24, 2026, 14:05 CST')).toBeInTheDocument();
  });

  it('words the line for a writer with no name, one with no badge, another person’s change and no person at all', () => {
    const at = '24 Dec 2026 14:05';
    const later = '26 Dec 2026 09:10';
    expect(writtenLine({ writtenBy: { name: null, badgeNumber: null, automatic: false } }, at, undefined)).toBe(
      `Written by Unknown, ${at}`,
    );
    expect(writtenLine({ writtenBy: { name: 'Dana Reyes', badgeNumber: null, automatic: false } }, at, later)).toBe(
      `Written by Dana Reyes, ${at} · changed ${later}`,
    );
    expect(
      writtenLine(
        {
          writtenBy: { name: 'Dana Reyes', badgeNumber: '88', automatic: false },
          changedBy: { name: 'R. Morales', badgeNumber: '4127', automatic: false },
        },
        at,
        later,
      ),
    ).toBe(`Written by Dana Reyes (88), ${at} · changed by R. Morales (4127), ${later}`);
    expect(writtenLine({ writtenBy: { name: null, badgeNumber: null, automatic: true } }, at, undefined)).toBe(
      `Written automatically, ${at}`,
    );
  });

  it('finds a kind by its value whatever the case, and keeps a kind that was switched off as a marked choice', () => {
    expect(kindIdByValue(kinds, 'statement')).toBe('k-statement');
    expect(kindIdByValue(kinds, 'FollowUp')).toBe('');
    expect(kindIdByValue(undefined, 'Report')).toBe('');
    expect(narrativeKindOptions(kinds, { id: 'k-old', label: 'Affidavit' }).map((o) => o.label)).toEqual([
      'No kind',
      'Report',
      'Arrest narrative',
      'Witness statement',
      'Affidavit (no longer offered)',
    ]);
    expect(narrativeKindOptions(kinds, { id: 'k-report', label: 'Report' })).toHaveLength(4);
    // A list that was not read says nothing of what it offers.
    expect(narrativeKindOptions(undefined, { id: 'k-report', label: 'Report' }).map((o) => o.label)).toEqual([
      'No kind',
      'Report',
    ]);
  });
});

describe('the kind of a new narrative', () => {
  it('starts as the owner’s kind where the agency offers it, and sends it', async () => {
    show({ startKind: 'Report' });
    const form = await screen.findByRole('form', { name: 'Add a narrative' });
    await waitFor(() => expect(kindButton(form)).toHaveTextContent('Report'));
    await userEvent.type(within(form).getByRole('textbox', { name: /^Title/ }), 'Initial report');
    await userEvent.click(within(form).getByRole('button', { name: 'Add narrative' }));
    await waitFor(() => expect(mock.add).toHaveBeenCalledWith('Initial report', '', 'k-report'));
  });

  it('starts as none where the agency does not offer the owner’s kind, or the owner names none', async () => {
    show({ startKind: 'FollowUp' });
    const form = await screen.findByRole('form', { name: 'Add a narrative' });
    await waitFor(() => expect(kindButton(form)).toHaveTextContent('No kind'));
    await userEvent.type(within(form).getByRole('textbox', { name: /^Title/ }), 'Canvass');
    await userEvent.click(within(form).getByRole('button', { name: 'Add narrative' }));
    await waitFor(() => expect(mock.add).toHaveBeenCalledWith('Canvass', '', null));
  });

  it('sends the writer’s choice, "No kind" too, and starts the next one afresh', async () => {
    show({ startKind: 'Report' });
    const form = await screen.findByRole('form', { name: 'Add a narrative' });
    await waitFor(() => expect(kindButton(form)).toHaveTextContent('Report'));
    await choose(form, 'No kind');
    await userEvent.type(within(form).getByRole('textbox', { name: /^Title/ }), 'Notes');
    await userEvent.click(within(form).getByRole('button', { name: 'Add narrative' }));
    await waitFor(() => expect(mock.add).toHaveBeenCalledWith('Notes', '', null));
    await waitFor(() => expect(kindButton(form)).toHaveTextContent('Report'));
  });

  it('asks for no kind, and sends none, where the reader may not read picklists', async () => {
    show({ startKind: 'Report' }, reader());
    const form = await screen.findByRole('form', { name: 'Add a narrative' });
    expect(within(form).queryByRole('button', { name: /Kind/ })).toBeNull();
    await userEvent.type(within(form).getByRole('textbox', { name: /^Title/ }), 'Initial report');
    await userEvent.click(within(form).getByRole('button', { name: 'Add narrative' }));
    await waitFor(() => expect(mock.add).toHaveBeenCalledWith('Initial report', '', null));
    expect(mock.kinds).not.toHaveBeenCalled();
  });

  it('takes the kind a template names, by its value, but never over the writer’s choice', async () => {
    mock.offered.mockResolvedValue([
      { id: 't1', name: 'Witness', offenseCodes: [], text: 'Said:', from: 'Agency', roleName: null, kind: 'statement' },
      {
        id: 't2',
        name: 'Elsewhere',
        offenseCodes: [],
        text: 'More:',
        from: 'Region',
        roleName: null,
        kind: 'Affidavit',
      },
    ]);
    show({ startKind: 'Report', offenseCodes: [] });
    const form = await screen.findByRole('form', { name: 'Add a narrative' });
    await waitFor(() => expect(kindButton(form)).toHaveTextContent('Report'));
    const insert = async (name: string) => {
      await userEvent.click(await within(form).findByRole('button', { name: /Start from a template/ }));
      await userEvent.click(await screen.findByRole('option', { name }));
      await userEvent.click(within(form).getByRole('button', { name: 'Insert template' }));
    };

    // A kind this agency does not offer changes nothing.
    await insert('Elsewhere (from the region)');
    expect(kindButton(form)).toHaveTextContent('Report');

    await insert('Witness');
    await waitFor(() => expect(kindButton(form)).toHaveTextContent('Witness statement'));

    await choose(form, 'Arrest narrative');
    await insert('Witness');
    expect(kindButton(form)).toHaveTextContent('Arrest narrative');
  });

  it('keeps the kind of a template inserted before the agency’s list was read', async () => {
    let answer: (items: typeof kinds) => void = () => undefined;
    mock.kinds.mockReturnValue(new Promise((resolve) => (answer = resolve)));
    mock.offered.mockResolvedValue([
      { id: 't1', name: 'Witness', offenseCodes: [], text: 'Said:', from: 'Agency', roleName: null, kind: 'Statement' },
    ]);
    show({ startKind: 'Report', offenseCodes: [] });
    const form = await screen.findByRole('form', { name: 'Add a narrative' });
    await userEvent.click(await within(form).findByRole('button', { name: /Start from a template/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Witness' }));
    await userEvent.click(within(form).getByRole('button', { name: 'Insert template' }));

    answer(kinds);
    await waitFor(() => expect(kindButton(form)).toHaveTextContent('Witness statement'));
    await userEvent.type(within(form).getByRole('textbox', { name: /^Title/ }), 'What she saw');
    await userEvent.click(within(form).getByRole('button', { name: 'Add narrative' }));
    await waitFor(() => expect(mock.add).toHaveBeenCalledWith('What she saw', 'Said:', 'k-statement'));
  });

  it('shows the server’s refusal of the kind on its field, with the text kept', async () => {
    mock.add.mockRejectedValue(
      new ApiProblem(400, {
        title: 'Validation failed',
        status: 400,
        code: 'validation',
        errors: { KindId: ['Choose a kind from your agency’s list.'] },
      }),
    );
    show({ startKind: 'Report' });
    const form = await screen.findByRole('form', { name: 'Add a narrative' });
    await userEvent.type(within(form).getByRole('textbox', { name: /^Title/ }), 'Initial report');
    await userEvent.click(within(form).getByRole('button', { name: 'Add narrative' }));
    expect(await within(form).findByText('Choose a kind from your agency’s list.')).toBeInTheDocument();
    expect(within(form).getByRole('textbox', { name: /^Title/ })).toHaveValue('Initial report');
  });
});

describe('the kind of a narrative being edited', () => {
  const openEditor = async () => {
    await userEvent.click(await screen.findByRole('button', { name: /^Edit/ }));
    const editor = await screen.findByRole('form', { name: /Edit the narrative/ });
    await waitFor(() =>
      expect(within(editor).getByRole('textbox', { name: /^Narrative/ })).not.toHaveAttribute('readonly'),
    );
    return editor;
  };

  it('leaves the kind alone when only the text is saved', async () => {
    mock.list.mockResolvedValue([narrative({ kindId: 'k-report', kind: 'Report' })]);
    show();
    const editor = await openEditor();
    await userEvent.type(within(editor).getByRole('textbox', { name: /^Narrative/ }), ' More.');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenCalledWith('n1', {
        title: 'Initial report',
        content: 'Officer arrived. More.',
        expectedVersion: 'v1',
        kindId: 'k-report',
        changeKind: false,
      }),
    );
  });

  it('sends a change of kind alone, and a cleared one as none', async () => {
    mock.list.mockResolvedValue([narrative({ kindId: 'k-report', kind: 'Report' })]);
    show();
    const editor = await openEditor();
    await choose(editor, 'Witness statement');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save and keep editing' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith(
        'n1',
        expect.objectContaining({ kindId: 'k-statement', changeKind: true }),
      ),
    );
    await choose(editor, 'No kind');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save and keep editing' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith('n1', expect.objectContaining({ kindId: null, changeKind: true })),
    );
  });

  it('keeps a kind that was switched off as the narrative’s own choice, marked', async () => {
    mock.list.mockResolvedValue([narrative({ kindId: 'k-old', kind: 'Affidavit' })]);
    show();
    const editor = await openEditor();
    expect(kindButton(editor)).toHaveTextContent('Affidavit (no longer offered)');
    await userEvent.click(kindButton(editor));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'No kind',
      'Report',
      'Arrest narrative',
      'Witness statement',
      'Affidavit (no longer offered)',
    ]);
  });

  it.each([
    ['the writer may not read picklists', reader()],
    ['the list could not be read', reader('picklist.read')],
  ])('shows the kind as it is, to read, where %s', async (_why, user) => {
    mock.kinds.mockRejectedValue(new Error('no list'));
    mock.list.mockResolvedValue([narrative({ kindId: 'k-report', kind: 'Report' })]);
    show({}, user);
    const editor = await openEditor();
    expect(within(editor).getByRole('textbox', { name: 'Kind' })).toHaveValue('Report');
    expect(within(editor).getByRole('textbox', { name: 'Kind' })).toHaveAttribute('readonly');
    expect(within(editor).queryByRole('button', { name: /Kind/ })).toBeNull();
    await userEvent.type(within(editor).getByRole('textbox', { name: /^Narrative/ }), ' More.');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(mock.save).toHaveBeenCalledWith('n1', expect.objectContaining({ changeKind: false })));
  });

  it('no longer offers a switched-off kind once another one was saved over it', async () => {
    mock.list.mockResolvedValue([narrative({ kindId: 'k-old', kind: 'Affidavit' })]);
    show();
    const editor = await openEditor();
    await choose(editor, 'Report');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save and keep editing' }));
    await within(editor).findByText('Saved. You are still editing.');
    await userEvent.click(kindButton(editor));
    expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
      'No kind',
      'Report',
      'Arrest narrative',
      'Witness statement',
    ]);
  });

  it('asks before Cancel discards a change of kind', async () => {
    mock.list.mockResolvedValue([narrative({ kindId: 'k-report', kind: 'Report' })]);
    show();
    const editor = await openEditor();
    await choose(editor, 'Arrest narrative');
    await userEvent.click(within(editor).getByRole('button', { name: 'Cancel' }));
    expect(
      await screen.findByRole('alertdialog', { name: 'Discard your changes to this narrative?' }),
    ).toBeInTheDocument();
  });
});

describe('a kind somebody else gave the narrative while it was edited', () => {
  const stale = () => new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency', detail: 'Changed.' });
  const mine = narrative({ kindId: 'k-report', kind: 'Report' });

  /** An editor that has typed, whose next save is refused because `theirs` was saved meanwhile. */
  const refusedOver = async (theirs: Partial<Narrative>, before: (editor: HTMLElement) => Promise<void>) => {
    mock.list.mockResolvedValue([mine]);
    show();
    await userEvent.click(await screen.findByRole('button', { name: /^Edit/ }));
    const editor = await screen.findByRole('form', { name: /Edit the narrative/ });
    const text = within(editor).getByRole('textbox', { name: /^Narrative/ });
    await waitFor(() => expect(text).not.toHaveAttribute('readonly'));
    await before(editor);
    mock.save.mockRejectedValueOnce(stale());
    mock.list.mockResolvedValue([narrative({ version: 'v2', ...theirs })]);
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    return { editor, text };
  };
  const type = async (editor: HTMLElement) =>
    userEvent.type(within(editor).getByRole('textbox', { name: /^Narrative/ }), ' Mine.');

  it('shows their kind with their text on "Show the newest version", and does not save the old one over it', async () => {
    const { editor, text } = await refusedOver(
      { content: 'Theirs.', kindId: 'k-statement', kind: 'Witness statement' },
      async (e) => {
        await type(e);
        await choose(e, 'Arrest narrative');
      },
    );
    await userEvent.click(await within(editor).findByRole('button', { name: 'Show the newest version' }));
    expect(text).toHaveValue('Theirs.');
    expect(kindButton(editor)).toHaveTextContent('Witness statement');
    await type(editor);
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith('n1', {
        title: 'Initial report',
        content: 'Theirs. Mine.',
        expectedVersion: 'v2',
        kindId: 'k-statement',
        changeKind: false,
      }),
    );
  });

  it('takes their kind over, and keeps the text, where the writer had chosen none', async () => {
    const { editor, text } = await refusedOver({ kindId: 'k-statement', kind: 'Witness statement' }, type);
    expect(await within(editor).findByText(/Someone gave this narrative another kind/)).toBeInTheDocument();
    expect(screen.queryByText('Someone saved this narrative meanwhile')).not.toBeInTheDocument();
    expect(text).toHaveValue('Officer arrived. Mine.');
    expect(kindButton(editor)).toHaveTextContent('Witness statement');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith(
        'n1',
        expect.objectContaining({ content: 'Officer arrived. Mine.', expectedVersion: 'v2', changeKind: false }),
      ),
    );
  });

  it('points theirs out before a kind chosen here replaces it', async () => {
    const { editor } = await refusedOver({ kindId: 'k-statement', kind: 'Witness statement' }, (e) =>
      choose(e, 'Arrest narrative'),
    );
    expect(await within(editor).findByText('Someone saved this narrative meanwhile')).toBeInTheDocument();
    expect(kindButton(editor)).toHaveTextContent('Arrest narrative');
    // Saved again without looking: still over the version the form began from, so the server refuses it again.
    mock.save.mockRejectedValueOnce(stale());
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith('n1', expect.objectContaining({ expectedVersion: 'v1' })),
    );
    await userEvent.click(within(editor).getByRole('button', { name: 'Show the newest version' }));
    expect(kindButton(editor)).toHaveTextContent('Witness statement');
  });

  it('does not take its own last kind, read back from a copy not yet caught up, for someone else’s', async () => {
    const { editor, text } = await refusedOver(
      { version: 'copy-behind', kindId: 'k-report', kind: 'Report' },
      async (e) => {
        mock.save.mockResolvedValueOnce(narrative({ version: 'answer-v' }));
        await choose(e, 'Witness statement');
        await userEvent.click(within(e).getByRole('button', { name: 'Save and keep editing' }));
        await within(e).findByText('Saved. You are still editing.');
        await choose(e, 'Arrest narrative');
      },
    );
    expect(await within(editor).findByText('Your text is not saved yet')).toBeInTheDocument();
    expect(screen.queryByText('Someone saved this narrative meanwhile')).not.toBeInTheDocument();
    expect(kindButton(editor)).toHaveTextContent('Arrest narrative');
    expect(text).toHaveValue('Officer arrived.');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith(
        'n1',
        expect.objectContaining({ expectedVersion: 'answer-v', kindId: 'k-arrest', changeKind: true }),
      ),
    );
  });

  it('keeps the kind it just saved when a copy not yet caught up still shows the last one, unless that copy stands', async () => {
    const { editor, text } = await refusedOver(
      { version: 'read-back', kindId: 'k-report', kind: 'Report' },
      async (e) => {
        mock.save.mockResolvedValueOnce(narrative({ version: 'answer-v' }));
        await choose(e, 'Witness statement');
        await userEvent.click(within(e).getByRole('button', { name: 'Save and keep editing' }));
        await within(e).findByText('Saved. You are still editing.');
        await type(e);
      },
    );
    expect(await within(editor).findByText('Your text is not saved yet')).toBeInTheDocument();
    expect(within(editor).queryByText(/Someone gave this narrative another kind/)).not.toBeInTheDocument();
    expect(kindButton(editor)).toHaveTextContent('Witness statement');

    // Refused again, and the same version read again: somebody did give it its old kind back.
    mock.save.mockRejectedValueOnce(stale());
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    expect(await within(editor).findByText(/Someone gave this narrative another kind/)).toBeInTheDocument();
    expect(mock.save).toHaveBeenLastCalledWith(
      'n1',
      expect.objectContaining({ expectedVersion: 'answer-v', kindId: 'k-statement', changeKind: false }),
    );
    expect(kindButton(editor)).toHaveTextContent('Report');
    expect(text).toHaveValue('Officer arrived. Mine.');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith(
        'n1',
        expect.objectContaining({ content: 'Officer arrived. Mine.', expectedVersion: 'read-back', changeKind: false }),
      ),
    );
  });
});

describe('the keyboard in the kind of a narrative', () => {
  it('saves the narrative on the Save hotkey, and keeps Save and Release from reaching the report', async () => {
    const reachedWindow = vi.fn((e: KeyboardEvent) => e.key);
    window.addEventListener('keydown', reachedWindow);
    onTestFinished(() => window.removeEventListener('keydown', reachedWindow));
    mock.list.mockResolvedValue([narrative({ kindId: 'k-report', kind: 'Report' })]);
    show();
    await userEvent.click(await screen.findByRole('button', { name: /^Edit/ }));
    const editor = await screen.findByRole('form', { name: /Edit the narrative/ });
    await waitFor(() => expect(kindButton(editor)).toBeInTheDocument());
    await choose(editor, 'Witness statement');
    await waitFor(() => expect(kindButton(editor)).toHaveFocus());

    reachedWindow.mockClear();
    await userEvent.keyboard('{Control>}s{/Control}');
    await waitFor(() =>
      expect(mock.save).toHaveBeenCalledWith(
        'n1',
        expect.objectContaining({ kindId: 'k-statement', changeKind: true }),
      ),
    );
    await userEvent.keyboard('{Escape}{F2}');
    // Modify goes on to the report, as from the title and the text.
    expect(reachedWindow.mock.results.map((r) => r.value as string)).toEqual(['Control', 'F2']);
    expect(editor).toBeInTheDocument();
  });

  it('adds the narrative on the Save hotkey', async () => {
    show({ startKind: 'Report' });
    const form = await screen.findByRole('form', { name: 'Add a narrative' });
    await userEvent.type(within(form).getByRole('textbox', { name: /^Title/ }), 'Statement of a witness');
    await choose(form, 'Witness statement');
    await waitFor(() => expect(kindButton(form)).toHaveFocus());
    await userEvent.keyboard('{Control>}s{/Control}');
    await waitFor(() => expect(mock.add).toHaveBeenCalledWith('Statement of a witness', '', 'k-statement'));
  });
});
