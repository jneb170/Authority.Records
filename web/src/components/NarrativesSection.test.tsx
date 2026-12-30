// The narratives card mounted with the API replaced: the paths where typed text could be lost or the report's keys
// could act on the report from inside a narrative (Documents/specs/web-incidents.md, "Narratives").
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../api/problems';
import type { AgencySettings } from '../api/agency';
import type { Narrative } from '../api/narratives';
import type { CurrentUser } from '../auth/session';

const mock = vi.hoisted(() => ({
  list: vi.fn<() => Promise<unknown>>(),
  // The narrative's own read (GET /narratives/{id}); by default what the list holds for it, unless a test says otherwise.
  read: vi.fn<(id: string) => Promise<unknown>>(),
  save: vi.fn(async () => undefined),
  add: vi.fn(async () => undefined),
  acquire: vi.fn(async () => undefined),
  renew: vi.fn(async () => undefined),
  release: vi.fn(async () => undefined),
  takeOver: vi.fn<(reason: string) => Promise<void>>(),
}));

vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('../api/narratives', async (original) => ({
  ...(await original<typeof import('../api/narratives')>()),
  saveNarrative: mock.save,
  readNarrative: mock.read,
  narrativeLockRoutes: (id: string) => ({
    acquire: mock.acquire,
    renew: mock.renew,
    release: mock.release,
    takeOver: mock.takeOver,
    releaseUrl: `/api/v1/narratives/${id}/lock`,
  }),
}));

const { NarrativesSection } = await import('./NarrativesSection');
type NarrativeOwner = import('./NarrativesSection').NarrativeOwner;
type NarrativeStart = import('./NarrativesSection').NarrativeStart;

/** Opens the editor of the one narrative and waits until it holds the lock; its fields, scoped to it. */
async function openEditor() {
  await userEvent.click(await screen.findByRole('button', { name: /Edit/ }));
  const editor = await screen.findByRole('form', { name: /Edit the narrative/ });
  const text = within(editor).getByRole('textbox', { name: /^Narrative/ });
  await waitFor(() => expect(text).not.toHaveAttribute('readonly'));
  return { editor, text, title: within(editor).getByRole('textbox', { name: /^Title/ }) };
}

const narrative = (over: Partial<Narrative> = {}) =>
  ({
    id: 'n1',
    version: 'v1',
    title: 'Initial report',
    content: 'Officer arrived.',
    isSupplement: false,
    isLocked: false,
    lockedByUserId: null,
    createdAtUtc: '2026-11-26T10:00:00Z',
    updatedAtUtc: '2026-11-26T10:00:00Z',
    ...over,
  }) as Narrative;

const user = {
  userId: 'me',
  permissions: ['records.read', 'records.write', 'records.delete', 'incident.write'],
} as unknown as CurrentUser;

const settings = (lockSeconds = 600) =>
  ({
    timeZoneId: 'America/Chicago',
    timeDisplayFormat: '24h',
    narrativeLockTimeoutSeconds: lockSeconds,
    hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Ctrl+S', release: 'Escape' },
  }) as unknown as AgencySettings;

function show(
  lockSeconds?: number,
  ownerOptions: Partial<NarrativeOwner> = {},
  sectionOptions: { foldAddLabel?: string; startAdding?: boolean; start?: NarrativeStart | undefined } = {},
) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const ui = (options: typeof sectionOptions) => (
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
          ...ownerOptions,
        }}
        user={user}
        settings={settings(lockSeconds)}
        addTitleId="new-narrative-title"
        headingId="sec-narratives"
        {...options}
      />
    </QueryClientProvider>
  );
  const { rerender } = render(ui(sectionOptions));
  return Object.assign(client, { withOptions: (options: typeof sectionOptions) => rerender(ui(options)) });
}

beforeEach(() => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async () => new Response(null, { status: 204 })),
  );
  for (const fn of Object.values(mock)) fn.mockReset();
  mock.save.mockResolvedValue(undefined);
  mock.acquire.mockResolvedValue(undefined);
  mock.renew.mockResolvedValue(undefined);
  mock.release.mockResolvedValue(undefined);
  mock.takeOver.mockResolvedValue(undefined);
  mock.list.mockResolvedValue([narrative()]);
  mock.read.mockImplementation(async (id: string) => {
    const found = ((await mock.list()) as Narrative[]).find((n) => n.id === id);
    if (!found) throw new ApiProblem(404, { title: 'Not found', status: 404, code: 'not-found' });
    return found;
  });
});
afterEach(() => vi.unstubAllGlobals());

describe('NarrativesSection and victim pseudonyms (roadmap 1.27)', () => {
  it('offers no Edit for text the server showed with a victim’s details replaced, and says why', async () => {
    mock.list.mockResolvedValue([narrative({ content: 'Officers spoke to [A.B.].', textWithheld: true })]);
    show();
    expect(await screen.findByText('Officers spoke to [A.B.].')).toBeInTheDocument();
    expect(screen.getByText(/Only a user who may see the victim’s name can change it/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Edit/ })).not.toBeInTheDocument();
  });

  it('offers the correction when only the title names the victim and the text is empty', async () => {
    mock.list.mockResolvedValue([
      narrative({
        title: 'Statement of Pseudovictim',
        content: '',
        titleWithPseudonym: 'Statement of [A.B.]',
        contentWithPseudonym: '',
      }),
    ]);
    show();
    expect(await screen.findByText(/Edit it to replace their details with the pseudonym/)).toBeInTheDocument();
    const { editor, title } = await openEditor();
    await userEvent.click(
      within(editor).getByRole('button', { name: /Replace the victim’s details with the pseudonym/ }),
    );
    expect(title).toHaveValue('Statement of [A.B.]');
  });

  it('offers a user who sees the true name the server’s correction, saved as any edit is', async () => {
    mock.list.mockResolvedValue([
      narrative({
        title: 'Statement of Pseudovictim',
        content: 'Alma Pseudovictim called.',
        titleWithPseudonym: 'Statement of [A.B.]',
        contentWithPseudonym: '[A.B.] called.',
      }),
    ]);
    show();
    expect(await screen.findByText(/Edit it to replace their details with the pseudonym/)).toBeInTheDocument();
    const { editor, text, title } = await openEditor();

    await userEvent.click(
      within(editor).getByRole('button', { name: /Replace the victim’s details with the pseudonym/ }),
    );
    expect(title).toHaveValue('Statement of [A.B.]');
    expect(text).toHaveValue('[A.B.] called.');
    // Offered from the text it was made from only: once applied, the text differs, so it is not offered again.
    expect(within(editor).getByRole('button', { name: /Replace the victim’s details/ })).toBeDisabled();

    await userEvent.click(within(editor).getByRole('button', { name: /^Save$/ }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenCalledWith(
        'n1',
        expect.objectContaining({ title: 'Statement of [A.B.]', content: '[A.B.] called.' }),
      ),
    );
  });
});

describe('NarrativesSection keeps what was typed', () => {
  it('keeps the add form and its text when a refresh of the list fails', async () => {
    const client = show();
    const add = await screen.findByRole('form', { name: 'Add a narrative' });
    const title = screen.getByRole('textbox', { name: /^Title/ });
    await userEvent.type(title, 'Typed before the refresh');

    mock.list.mockRejectedValue(new ApiProblem(429, { title: 'Too many requests', status: 429 }));
    await client.invalidateQueries();

    expect(await screen.findByText(/showing the last list read/)).toBeInTheDocument();
    expect(add).toBeInTheDocument();
    expect(title).toHaveValue('Typed before the refresh');
    expect(screen.getByRole('article', { name: 'Initial report' })).toBeInTheDocument();
  });

  it('keeps the editor and its text when a refresh no longer lists the narrative', async () => {
    const client = show();
    const { editor, text } = await openEditor();
    await userEvent.type(text, ' More.');

    mock.list.mockResolvedValue([]);
    await client.invalidateQueries();

    expect(await screen.findByText('This narrative is no longer on the report')).toBeInTheDocument();
    expect(editor).toBeInTheDocument();
    expect(text).toHaveValue('Officer arrived. More.');
  });

  it('points out a version saved by someone else while the lock had lapsed, before a save replaces it', async () => {
    // The shortest lock (five seconds) renews on input after a third of it; the server then refuses: the lock lapsed.
    show(5);
    const { text } = await openEditor();
    await userEvent.type(text, ' Mine.');

    mock.renew.mockRejectedValue(new ApiProblem(409, { title: 'Not locked', status: 409 }));
    await new Promise((r) => setTimeout(r, 1_800));
    await userEvent.type(text, '!');
    const retry = await screen.findByRole('button', { name: 'Try to edit again' });

    mock.list.mockResolvedValue([narrative({ version: 'v2', content: 'Officer arrived. Their change.' })]);
    await userEvent.click(retry);

    expect(await screen.findByText('Someone saved this narrative meanwhile')).toBeInTheDocument();
    expect(text).toHaveValue('Officer arrived. Mine.!');
    await userEvent.click(screen.getByRole('button', { name: 'Show the newest version' }));
    expect(text).toHaveValue('Officer arrived. Their change.');
  });
});

describe('NarrativesSection and record versions', () => {
  it('takes the version it saves with from the narrative’s own read, not from the list', async () => {
    // The list's copy had not caught up with the last save, so its version matches nothing on the server.
    mock.list.mockResolvedValue([narrative({ version: 'list-copy-behind' })]);
    mock.read.mockResolvedValue(narrative({ version: 'v9' }));
    show();
    const { text } = await openEditor();
    expect(mock.read).toHaveBeenCalledWith('n1');
    await userEvent.type(text, ' Mine.');
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenCalledWith('n1', expect.objectContaining({ expectedVersion: 'v9' })),
    );
  });

  it('does not take another version of the same text for someone else’s save', async () => {
    // Typed, then the lock lapsed (the shortest lock renews on input after a third of it; the server then refuses).
    show(5);
    const { text } = await openEditor();
    await userEvent.type(text, ' Mine.');
    mock.renew.mockRejectedValue(new ApiProblem(409, { title: 'Not locked', status: 409 }));
    await new Promise((r) => setTimeout(r, 1_800));
    await userEvent.type(text, '!');
    const retry = await screen.findByRole('button', { name: 'Try to edit again' });

    // Nobody saved: the narrative's text is the one the typing began from, read under another version (a copy that
    // had not caught up with its last save gets a new one on every read).
    mock.read.mockResolvedValue(narrative({ version: 'v1-read-again' }));
    await userEvent.click(retry);
    await waitFor(() => expect(text).not.toHaveAttribute('readonly'));
    expect(screen.queryByText('Someone saved this narrative meanwhile')).not.toBeInTheDocument();
    expect(text).toHaveValue('Officer arrived. Mine.!');
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenCalledWith('n1', expect.objectContaining({ expectedVersion: 'v1-read-again' })),
    );
  });

  it('says a save refused as stale was saved meanwhile, keeps the text, and offers the newest version', async () => {
    show();
    const { text } = await openEditor();
    await userEvent.type(text, ' Mine.');
    mock.save.mockRejectedValueOnce(
      new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency', detail: 'Changed.' }),
    );
    mock.read.mockResolvedValue(narrative({ version: 'v3', content: 'Officer arrived. Theirs.' }));
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));

    const message = await screen.findByText('Someone saved this narrative meanwhile');
    // Save was pressed and nothing on screen changed: the focus goes to what says why.
    await waitFor(() => expect(message.closest('[tabindex="-1"]')).toHaveFocus());
    expect(text).toHaveValue('Officer arrived. Mine.');
    await userEvent.click(screen.getByRole('button', { name: 'Show the newest version' }));
    expect(text).toHaveValue('Officer arrived. Theirs.');
    await userEvent.type(text, ' Again.');
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith('n1', {
        title: 'Initial report',
        content: 'Officer arrived. Theirs. Again.',
        expectedVersion: 'v3',
        kindId: null,
        changeKind: false,
      }),
    );
  });

  it('keeps the typed text when a save refused as stale finds the narrative’s text unchanged', async () => {
    // The version moved on but the text did not (a read of a copy not yet caught up, or a save of the same text).
    show();
    const { text } = await openEditor();
    await userEvent.type(text, ' Mine.');
    mock.save.mockRejectedValueOnce(
      new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency', detail: 'Changed.' }),
    );
    mock.read.mockResolvedValue(narrative({ version: 'v1-again' }));
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));

    expect(await screen.findByText('Your text is not saved yet')).toBeInTheDocument();
    expect(screen.queryByText('Someone saved this narrative meanwhile')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Show the newest version' })).not.toBeInTheDocument();
    expect(text).toHaveValue('Officer arrived. Mine.');
    // Saved again, with the version just read.
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith('n1', {
        title: 'Initial report',
        content: 'Officer arrived. Mine.',
        expectedVersion: 'v1-again',
        kindId: null,
        changeKind: false,
      }),
    );
  });

  it('does not take its own last save, read back from a copy not yet caught up, for someone else’s', async () => {
    show();
    const { text } = await openEditor();
    await userEvent.type(text, ' First.');
    // Saved; the answer is read from the narrative's copy, whose version may match nothing yet.
    mock.save.mockResolvedValueOnce(narrative({ version: 'answer-v', content: 'Officer arrived. First.' }) as never);
    await userEvent.click(screen.getByRole('button', { name: 'Save and keep editing' }));
    expect(await screen.findByText('Saved. You are still editing.')).toBeInTheDocument();
    await userEvent.type(text, ' Second.');
    mock.save.mockRejectedValueOnce(
      new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency', detail: 'Changed.' }),
    );
    // The read after the refusal still shows the text from before this editor's own save.
    mock.read.mockResolvedValue(narrative({ version: 'copy-behind', content: 'Officer arrived.' }));
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));

    const message = await screen.findByText('Your text is not saved yet');
    await waitFor(() => expect(message.closest('[tabindex="-1"]')).toHaveFocus());
    expect(screen.queryByText('Someone saved this narrative meanwhile')).not.toBeInTheDocument();
    expect(text).toHaveValue('Officer arrived. First. Second.');
    // Saved again with the version its own save answered with, not the copy's.
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith('n1', {
        title: 'Initial report',
        content: 'Officer arrived. First. Second.',
        expectedVersion: 'answer-v',
        kindId: null,
        changeKind: false,
      }),
    );
    expect(screen.queryByText('Your text is not saved yet')).not.toBeInTheDocument();
  });

  it('says a narrative deleted meanwhile is gone when a save is refused, not that it was saved', async () => {
    show();
    const { text } = await openEditor();
    await userEvent.type(text, ' Mine.');
    mock.save.mockRejectedValueOnce(
      new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency', detail: 'Changed.' }),
    );
    mock.list.mockResolvedValue([]);
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));

    expect(await screen.findByText('This narrative is no longer on the report')).toBeInTheDocument();
    expect(screen.queryByText('Someone saved this record meanwhile')).not.toBeInTheDocument();
    expect(screen.queryByText('Someone saved this narrative meanwhile')).not.toBeInTheDocument();
    expect(text).toHaveValue('Officer arrived. Mine.');
  });

  it('compares a later read with the title as the server stored it, trimmed', async () => {
    show(5);
    const { title, text } = await openEditor();
    await userEvent.type(title, ' ');
    mock.save.mockResolvedValueOnce(narrative({ version: 'v2', title: 'Initial report' }) as never);
    await userEvent.click(screen.getByRole('button', { name: 'Save and keep editing' }));
    expect(await screen.findByText('Saved. You are still editing.')).toBeInTheDocument();
    await userEvent.type(text, ' More.');

    // The lock lapses; editing again reads the narrative, whose title the server trimmed.
    mock.renew.mockRejectedValue(new ApiProblem(409, { title: 'Not locked', status: 409 }));
    await new Promise((r) => setTimeout(r, 1_800));
    await userEvent.type(text, '!');
    const retry = await screen.findByRole('button', { name: 'Try to edit again' });
    mock.read.mockResolvedValue(narrative({ version: 'v2', title: 'Initial report' }));
    await userEvent.click(retry);
    await waitFor(() => expect(text).not.toHaveAttribute('readonly'));
    expect(screen.queryByText('Someone saved this narrative meanwhile')).not.toBeInTheDocument();
    expect(text).toHaveValue('Officer arrived. More.!');
  });

  it('keeps a newer version on offer when a second refused save reads an older copy', async () => {
    show();
    const { text } = await openEditor();
    await userEvent.type(text, ' Mine.');
    const stale = () =>
      new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency', detail: 'Changed.' });
    mock.save.mockRejectedValueOnce(stale()).mockRejectedValueOnce(stale());
    mock.read.mockResolvedValueOnce(narrative({ version: 'v3', content: 'Officer arrived. Theirs.' }));
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    expect(await screen.findByText('Someone saved this narrative meanwhile')).toBeInTheDocument();

    // Saved again without taking it; the read now comes from a copy not caught up, with the text the typing began from.
    mock.read.mockResolvedValueOnce(narrative({ version: 'copy-behind' }));
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    await waitFor(() => expect(mock.read).toHaveBeenCalledTimes(3));
    expect(screen.getByText('Someone saved this narrative meanwhile')).toBeInTheDocument();
    expect(screen.queryByText('Your text is not saved yet')).not.toBeInTheDocument();
    // The offer is still theirs, with its version.
    await userEvent.click(screen.getByRole('button', { name: 'Show the newest version' }));
    expect(text).toHaveValue('Officer arrived. Theirs.');
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenLastCalledWith('n1', expect.objectContaining({ expectedVersion: 'v3' })),
    );
  });

  it('takes "Saved. You are still editing." away when a later save is refused', async () => {
    show();
    const { text } = await openEditor();
    await userEvent.type(text, ' First.');
    await userEvent.click(screen.getByRole('button', { name: 'Save and keep editing' }));
    expect(await screen.findByText('Saved. You are still editing.')).toBeInTheDocument();
    mock.save.mockRejectedValueOnce(
      new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency', detail: 'Changed.' }),
    );
    mock.read.mockResolvedValue(narrative({ version: 'v5', content: 'Officer arrived. Theirs.' }));
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    expect(await screen.findByText('Someone saved this narrative meanwhile')).toBeInTheDocument();
    expect(screen.queryByText('Saved. You are still editing.')).not.toBeInTheDocument();
  });

  it('says a narrative deleted meanwhile is gone even while the list still lists it', async () => {
    show();
    const { text } = await openEditor();
    await userEvent.type(text, ' Mine.');
    mock.save.mockRejectedValueOnce(
      new ApiProblem(409, { title: 'Conflict', status: 409, code: 'concurrency', detail: 'Changed.' }),
    );
    mock.read.mockRejectedValue(new ApiProblem(404, { title: 'Not found', status: 404, code: 'not-found' }));
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    const message = await screen.findByText('This narrative is no longer on the report');
    await waitFor(() => expect(message.closest('[tabindex="-1"]')).toHaveFocus());
    expect(text).toHaveValue('Officer arrived. Mine.');
  });

  it('shows the refusal as it came when the narrative cannot be read after it', async () => {
    show();
    const { text } = await openEditor();
    await userEvent.type(text, ' Mine.');
    mock.save.mockRejectedValueOnce(
      new ApiProblem(409, {
        title: 'Conflict',
        status: 409,
        code: 'concurrency',
        detail: 'Changed after you opened it.',
      }),
    );
    mock.read.mockRejectedValue(new ApiProblem(500, { title: 'Server error', status: 500 }));
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    expect(await screen.findByText('Someone saved this record meanwhile')).toBeInTheDocument();
    expect(text).toHaveValue('Officer arrived. Mine.');
  });
});

describe('NarrativesSection refusals', () => {
  it('keeps the text in the editor when the server refuses the save, with the refusal beside it', async () => {
    show();
    const { text } = await openEditor();
    await userEvent.type(text, ' Refused.');
    mock.save.mockRejectedValue(new ApiProblem(403, { title: 'Forbidden', detail: 'Not allowed.', status: 403 }));
    await userEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    expect(await screen.findByText(/Not allowed/)).toBeInTheDocument();
    expect(text).toHaveValue('Officer arrived. Refused.');
    expect(screen.getByRole('form', { name: /Edit the narrative/ })).toBeInTheDocument();
  });
});

describe('NarrativesSection lock take-over', () => {
  const held = (canTakeOver: boolean) =>
    new ApiProblem(409, {
      title: 'Locked',
      status: 409,
      code: 'record.locked',
      detail: 'Officer Two is editing this narrative.',
      lockedBy: { userId: 'u2', displayName: 'Officer Two' },
      canTakeOver,
    });

  it('offers no take-over when the refusal does not allow one', async () => {
    mock.acquire.mockRejectedValue(held(false));
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Edit/ }));
    expect(await screen.findByText('Officer Two is editing this narrative.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Take over the lock' })).not.toBeInTheDocument();
  });

  it('takes over with a reason, then edits from the newest version', async () => {
    // Refused on Edit, still theirs when the take-over asks, then this user's.
    mock.acquire.mockRejectedValueOnce(held(true)).mockRejectedValueOnce(held(true)).mockResolvedValue(undefined);
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Edit/ }));
    await userEvent.click(await screen.findByRole('button', { name: 'Take over the lock' }));

    const dialog = await screen.findByRole('dialog', { name: /Take over Officer Two’s lock/ });
    mock.list.mockResolvedValue([narrative({ version: 'v2', content: 'Saved by Officer Two.' })]);
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Reason/ }), 'Shift change');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Take over and edit' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    // With the holder the dialog named, so the server refuses if someone else holds the lock by then.
    expect(mock.takeOver).toHaveBeenCalledWith('Shift change', 'u2');
    const editor = screen.getByRole('form', { name: /Edit the narrative/ });
    const text = within(editor).getByRole('textbox', { name: /^Narrative/ });
    await waitFor(() => expect(text).not.toHaveAttribute('readonly'));
    expect(text).toHaveValue('Saved by Officer Two.');
    await waitFor(() => expect(within(editor).getByRole('textbox', { name: /^Title/ })).toHaveFocus());

    // A save starts from the version read after the take-over, so it is not refused as stale.
    await userEvent.type(text, ' And mine.');
    await userEvent.click(within(editor).getByRole('button', { name: /^Save$/ }));
    await waitFor(() =>
      expect(mock.save).toHaveBeenCalledWith('n1', {
        title: 'Initial report',
        content: 'Saved by Officer Two. And mine.',
        expectedVersion: 'v2',
        kindId: null,
        changeKind: false,
      }),
    );
  });

  async function openTakeOver() {
    mock.acquire.mockRejectedValueOnce(held(true)).mockRejectedValueOnce(held(true)).mockResolvedValue(undefined);
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Edit/ }));
    await userEvent.click(await screen.findByRole('button', { name: 'Take over the lock' }));
    const dialog = await screen.findByRole('dialog', { name: /Take over Officer Two’s lock/ });
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Reason/ }), 'Shift change');
    return dialog;
  }

  it('puts the focus on the message that says why when the take-over is refused', async () => {
    const dialog = await openTakeOver();
    mock.takeOver.mockRejectedValue(
      new ApiProblem(403, { title: 'Forbidden', status: 403, detail: 'Your role cannot take over locks.' }),
    );
    await userEvent.click(within(dialog).getByRole('button', { name: 'Take over and edit' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    const message = await screen.findByText('Your role cannot take over locks.');
    // The message's own focusable wrapper, not the page (which also contains it).
    await waitFor(() => expect(message.closest('[tabindex="-1"]')).toHaveFocus());
  });

  it('says the lock was let go again when the newest version cannot be read after the take-over', async () => {
    const dialog = await openTakeOver();
    mock.list.mockRejectedValue(new ApiProblem(500, { title: 'Server error', status: 500 }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Take over and edit' }));
    expect(await within(dialog).findByText('Could not edit after the take-over')).toBeInTheDocument();
    expect(mock.release).toHaveBeenCalled();
  });
});

describe('NarrativesSection and the keyboard', () => {
  it('focuses the title on Edit, and gives the focus back to Edit on Cancel', async () => {
    show();
    const { title } = await openEditor();
    expect(title).toHaveFocus();
    await userEvent.click(screen.getByRole('button', { name: /Cancel/ }));
    await waitFor(() => expect(screen.getByRole('button', { name: /Edit/ })).toHaveFocus());
  });

  it('saves the narrative on the Save hotkey, and keeps Save and Release from reaching the report', async () => {
    const reachedWindow = vi.fn();
    window.addEventListener('keydown', reachedWindow);
    show();
    const { text } = await openEditor();
    await userEvent.type(text, ' Saved by key.');

    reachedWindow.mockClear();
    await userEvent.keyboard('{Control>}s{/Control}');
    await waitFor(() =>
      expect(mock.save).toHaveBeenCalledWith('n1', {
        title: 'Initial report',
        content: 'Officer arrived. Saved by key.',
        // The version the edit began from (#278), so a stale save is refused.
        expectedVersion: 'v1',
        kindId: null,
        changeKind: false,
      }),
    );
    await userEvent.keyboard('{Escape}');
    expect(reachedWindow).not.toHaveBeenCalledWith(expect.objectContaining({ key: 's', ctrlKey: true }));
    expect(reachedWindow).not.toHaveBeenCalledWith(expect.objectContaining({ key: 'Escape' }));
    expect(screen.getByRole('form', { name: /Edit the narrative/ })).toBeInTheDocument();
    window.removeEventListener('keydown', reachedWindow);
  });
});

describe('NarrativesSection and its owner', () => {
  function showFor(owner: Partial<Parameters<typeof NarrativesSection>[0]['owner']>) {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <NarrativesSection
          owner={{
            list: { queryKey: ['owners', 'o2', 'narratives'], queryFn: () => mock.list() as Promise<Narrative[]> },
            add: mock.add,
            mayWrite: true,
            mayDelete: true,
            isEditing: false,
            onActivity: () => undefined,
            noun: 'arrest',
            ...owner,
          }}
          user={user}
          settings={settings()}
          addTitleId="new-narrative-title"
          headingId="sec-narratives"
        />
      </QueryClientProvider>,
    );
  }

  const hint = /Press Modify to add one\./;

  it('says to press Modify only where the owner offers it and may add', async () => {
    mock.list.mockResolvedValue([]);
    showFor({ offersModify: true });
    expect(await screen.findByText(hint)).toBeInTheDocument();
  });

  it('says nothing of Modify where the owner does not offer it', async () => {
    mock.list.mockResolvedValue([]);
    showFor({ offersModify: false });
    expect(await screen.findByText('No narratives on this arrest yet.')).toBeInTheDocument();
  });

  it('says nothing of Modify where Modify would open no Add, whatever the owner offers', async () => {
    mock.list.mockResolvedValue([]);
    showFor({ offersModify: true, mayWrite: false });
    expect(await screen.findByText('No narratives on this arrest yet.')).toBeInTheDocument();
  });

  it('follows mayWrite alone when the owner does not say', async () => {
    mock.list.mockResolvedValue([]);
    showFor({});
    expect(await screen.findByText(hint)).toBeInTheDocument();
  });

  it('reads the list only where the owner allows it', async () => {
    mock.list.mockResolvedValue([]);
    showFor({ enabled: () => false });
    await new Promise((r) => setTimeout(r, 50));
    expect(mock.list).not.toHaveBeenCalled();
    // The control: the same owner allowing the read is read at once, so the gate above was the reason.
    cleanup();
    showFor({ enabled: () => true });
    await waitFor(() => expect(mock.list).toHaveBeenCalled());
  });
});

describe('an owner that limits who edits and names its additions (the case page)', () => {
  it('offers Edit only on the narratives the owner allows, and no Delete when it allows none', async () => {
    mock.list.mockResolvedValue([narrative(), narrative({ id: 'n2', title: 'My supplement', isSupplement: true })]);
    show(undefined, { canEditItem: (n) => n.id === 'n2', mayDelete: false });
    const list = await screen.findByRole('list', { name: 'Narratives' });
    await within(list).findAllByText('My supplement');
    const [report, supplement] = within(list).getAllByRole('listitem') as [HTMLElement, HTMLElement];
    expect(within(report).queryByRole('button', { name: /Edit/ })).toBeNull();
    expect(within(supplement).getByRole('button', { name: /Edit/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Delete/ })).toBeNull();
  });

  it('names its add form and starts the title, which alone is not unsaved text', async () => {
    show(undefined, { addLabel: 'Write supplement', defaultTitle: 'Follow-up supplement' });
    const form = await screen.findByRole('form', { name: 'Write supplement' });
    expect(within(form).getByRole('textbox', { name: /^Title/ })).toHaveValue('Follow-up supplement');
    expect(within(form).getByRole('button', { name: 'Write supplement' })).toBeInTheDocument();
  });
});

describe('a supplement under review (1.1 PR 6)', () => {
  it('offers no Edit or Delete on a supplement waiting for review or approved, and both on one returned', async () => {
    mock.list.mockResolvedValue([
      narrative({ id: 'n1', title: 'Waiting', isSupplement: true, supplementReviewStatus: 'Pending' }),
      narrative({ id: 'n2', title: 'Approved', isSupplement: true, supplementReviewStatus: 'Approved' }),
      narrative({ id: 'n3', title: 'Returned', isSupplement: true, supplementReviewStatus: 'Returned' }),
    ]);
    show();
    const list = await screen.findByRole('list', { name: 'Narratives' });
    await within(list).findAllByText('Returned');
    const [pending, approved, returned] = within(list).getAllByRole('listitem') as [
      HTMLElement,
      HTMLElement,
      HTMLElement,
    ];
    for (const held of [pending, approved]) {
      expect(within(held).queryByRole('button', { name: /Edit/ })).toBeNull();
      expect(within(held).queryByRole('button', { name: /Delete/ })).toBeNull();
    }
    expect(within(returned).getByRole('button', { name: /Edit/ })).toBeInTheDocument();
    expect(within(returned).getByRole('button', { name: /Delete/ })).toBeInTheDocument();
  });

  it('tells the owner’s review whether another narrative is being edited', async () => {
    mock.list.mockResolvedValue([
      narrative({ id: 'n1', title: 'Report' }),
      narrative({ id: 'n2', title: 'Other', isSupplement: true }),
    ]);
    show(undefined, {
      canEditItem: (n) => n.id === 'n1',
      renderReview: (n, editing) => <p>{`${n.title}: ${editing ? 'an editor is open' : 'nothing open'}`}</p>,
    });
    expect(await screen.findByText('Other: nothing open')).toBeInTheDocument();
    await openEditor();
    expect(screen.getByText('Other: an editor is open')).toBeInTheDocument();
  });

  it('shows what the owner renders under each narrative, and not under the one being edited', async () => {
    mock.list.mockResolvedValue([narrative({ id: 'n1', title: 'Mine', isSupplement: true })]);
    show(undefined, { renderReview: (n) => <p>Review of {n.title}</p> });
    expect(await screen.findByText('Review of Mine')).toBeInTheDocument();
    await openEditor();
    expect(screen.queryByText('Review of Mine')).toBeNull();
  });
});

describe('NarrativesSection given another kind of owner', () => {
  // The incident's card is given its supplements outside Modify and its own narratives in it (post-MVP item 3).
  it('starts the add form afresh with that kind’s title, and reports nothing typed', async () => {
    const told = vi.fn();
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const card = (kind: Partial<NarrativeOwner>) => (
      <QueryClientProvider client={client}>
        <h2 id="sec-narratives" tabIndex={-1}>
          Narratives
        </h2>
        <NarrativesSection
          owner={{
            list: { queryKey: ['owners', 'o1', 'narratives'], queryFn: () => mock.list() as Promise<Narrative[]> },
            add: mock.add,
            mayWrite: true,
            mayDelete: false,
            isEditing: true,
            onActivity: () => undefined,
            noun: 'report',
            onAddHasText: told,
            ...kind,
          }}
          user={user}
          settings={settings()}
          addTitleId="new-narrative-title"
          headingId="sec-narratives"
        />
      </QueryClientProvider>
    );
    const { rerender } = render(card({ addLabel: 'Write supplement', defaultTitle: 'Supplement' }));
    await screen.findByRole('form', { name: 'Write supplement' });
    expect(screen.getByRole('textbox', { name: /^Title/ })).toHaveValue('Supplement');

    rerender(card({}));
    await screen.findByRole('form', { name: 'Add a narrative' });
    expect(screen.getByRole('textbox', { name: /^Title/ })).toHaveValue('');
    expect(told).not.toHaveBeenCalledWith(true);

    rerender(card({ addLabel: 'Write supplement', defaultTitle: 'Supplement' }));
    await screen.findByRole('form', { name: 'Write supplement' });
    expect(screen.getByRole('textbox', { name: /^Title/ })).toHaveValue('Supplement');
    expect(told).not.toHaveBeenCalledWith(true);
  });
});

describe('NarrativesSection read like a report (roadmap 4.13, D4)', () => {
  const supplements = { addLabel: 'Write supplement', defaultTitle: 'Supplement' };

  it('keeps Edit and Delete on the narrative’s title line', async () => {
    show();
    const article = await screen.findByRole('article', { name: 'Initial report' });
    const header = article.querySelector('header');
    expect(header).toContainElement(screen.getByRole('button', { name: /^Edit/ }));
    expect(header).toContainElement(screen.getByRole('button', { name: /^Delete/ }));
  });

  it('keeps the add form behind its button until it is asked for, and puts it away again on Cancel', async () => {
    show(undefined, supplements, { foldAddLabel: 'Write a supplement' });
    await screen.findByRole('article', { name: 'Initial report' });
    expect(screen.queryByRole('form', { name: 'Write supplement' })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Write a supplement' }));
    expect(screen.getByRole('form', { name: 'Write supplement' })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Title/ })).toHaveFocus());
    expect(screen.queryByRole('button', { name: 'Write a supplement' })).not.toBeInTheDocument();

    // Nothing typed: Cancel puts the form away without a question, and the button takes the focus back.
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('form', { name: 'Write supplement' })).not.toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Write a supplement' })).toHaveFocus());
  });

  it('asks before Cancel discards a supplement that holds text, and keeps the text when the answer is no', async () => {
    show(undefined, supplements, { foldAddLabel: 'Write a supplement' });
    await userEvent.click(await screen.findByRole('button', { name: 'Write a supplement' }));
    // The form takes the focus to its title a moment after it opens; typed before that, the text would go there.
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Title/ })).toHaveFocus());
    const text = screen.getByRole('textbox', { name: /^Narrative/ });
    await userEvent.type(text, 'Half typed');

    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    const question = await screen.findByRole('alertdialog', { name: 'Discard this narrative?' });
    await userEvent.click(within(question).getByRole('button', { name: 'Cancel' }));
    expect(screen.getByRole('textbox', { name: /^Narrative/ })).toHaveValue('Half typed');

    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Discard this narrative?' })).getByRole('button', {
        name: 'Discard',
      }),
    );
    await waitFor(() => expect(screen.queryByRole('form', { name: 'Write supplement' })).not.toBeInTheDocument());
    expect(screen.getByRole('button', { name: 'Write a supplement' })).toBeInTheDocument();
  });

  it('opens with the form showing when its button elsewhere on the page was pressed', async () => {
    show(undefined, supplements, { foldAddLabel: 'Write a supplement', startAdding: true });
    expect(await screen.findByRole('form', { name: 'Write supplement' })).toBeInTheDocument();
  });

  it('puts the supplement form behind its button after Modify was pressed to add the report’s own narrative', async () => {
    // "Add a narrative" on a report with none: pressed, then Modify, then Save, when supplements are what may be written.
    const { withOptions } = show();
    await screen.findByRole('form', { name: 'Add a narrative' });
    withOptions({ startAdding: true });
    withOptions({ startAdding: true, foldAddLabel: 'Write a supplement' });
    expect(screen.queryByRole('form', { name: 'Add a narrative' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Write a supplement' })).toBeInTheDocument();
  });

  it('opens one kind’s form at a time: the button pressed for a narrative does not open the supplement’s', async () => {
    const { withOptions } = show(undefined, {}, { foldAddLabel: 'Add a narrative' });
    await userEvent.click(await screen.findByRole('button', { name: 'Add a narrative' }));
    expect(screen.getByRole('form', { name: 'Add a narrative' })).toBeInTheDocument();
    withOptions({ foldAddLabel: 'Write a supplement' });
    expect(screen.getByRole('button', { name: 'Write a supplement' })).toBeInTheDocument();
  });

  it('leaves the form open, as it always was, where nothing asks for it to be folded', async () => {
    show();
    expect(await screen.findByRole('form', { name: 'Add a narrative' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel' })).not.toBeInTheDocument();
  });
});

describe('a first narrative started from what the report says (roadmap 4.13, entry by type, E18)', () => {
  const start = {
    label: 'Start from the entries',
    title: 'Narrative',
    text: 'Ana Rivera reported that a laptop was taken.',
    alone: 'Add what you saw and did.',
  };
  const title = () => screen.getByRole('textbox', { name: /^Title/ });
  const text = () => screen.getByRole('textbox', { name: /^Narrative/ });
  const begin = async () => userEvent.click(await screen.findByRole('button', { name: start.label }));
  const add = () => userEvent.click(screen.getByRole('button', { name: 'Add narrative' }));

  it('puts the text and a title in the box, with the cursor after it and what is left to do', async () => {
    mock.list.mockResolvedValue([]);
    show(undefined, {}, { start });
    await begin();
    expect(text()).toHaveValue(start.text);
    expect(title()).toHaveValue('Narrative');
    await waitFor(() => expect(text()).toHaveFocus());
    expect((text() as HTMLTextAreaElement).selectionStart).toBe(start.text.length);
    expect(screen.getByText('Started from what is on the report. Add what you saw and did.')).toBeInTheDocument();
    // Over text the writer has, nothing is offered to replace it.
    expect(screen.queryByRole('button', { name: start.label })).not.toBeInTheDocument();
  });

  it('is no narrative alone, spaces or not, and is one with what the writer adds', async () => {
    mock.list.mockResolvedValue([]);
    show(undefined, {}, { start });
    await begin();
    await waitFor(() => expect(text()).toHaveFocus());
    await userEvent.type(text(), '  ');
    await add();
    expect(mock.add).not.toHaveBeenCalled();
    expect(text()).toHaveAccessibleDescription(/Add what you saw and did\./);
    expect(text()).toHaveValue(`${start.text}  `);

    await userEvent.type(text(), 'I saw glass by the door.');
    expect(screen.queryByText(/^Started from what is on the report/)).not.toBeInTheDocument();
    await add();
    await waitFor(() => expect(mock.add).toHaveBeenCalledTimes(1));
    expect(JSON.stringify(mock.add.mock.calls[0])).toContain(`${start.text}  I saw glass by the door.`);
  });

  it('is still no narrative when the report has changed since it was put in the box', async () => {
    mock.list.mockResolvedValue([]);
    const { withOptions } = show(undefined, {}, { start });
    await begin();
    withOptions({ start: { ...start, text: 'Ana Rivera reported that two laptops were taken.' } });
    await add();
    expect(mock.add).not.toHaveBeenCalled();
    expect(text()).toHaveValue(start.text);
  });

  it('keeps a title already typed', async () => {
    mock.list.mockResolvedValue([]);
    show(undefined, {}, { start });
    await screen.findByRole('button', { name: start.label });
    await userEvent.type(title(), 'Vehicle burglary');
    await begin();
    expect(title()).toHaveValue('Vehicle burglary');
  });

  it('is offered while the box is empty, and on the first narrative only', async () => {
    mock.list.mockResolvedValue([]);
    show(undefined, {}, { start });
    await screen.findByRole('button', { name: start.label });
    await userEvent.type(text(), 'I');
    expect(screen.queryByRole('button', { name: start.label })).not.toBeInTheDocument();
    await userEvent.clear(text());
    expect(screen.getByRole('button', { name: start.label })).toBeInTheDocument();
    cleanup();

    mock.list.mockResolvedValue([narrative()]);
    show(undefined, {}, { start });
    await screen.findByRole('article', { name: 'Initial report' });
    expect(screen.queryByRole('button', { name: start.label })).not.toBeInTheDocument();
  });
});
