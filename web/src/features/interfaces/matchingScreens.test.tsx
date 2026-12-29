// The three matching screens (roadmap 1G.0 PR 7) with the router and the API replaced: what each shows for each status and
// permission, what a save sends, that work not saved is never lost to someone else's change, and that content is opened only
// by one who may open it.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Acceptance, Connection, MappingVersion } from './api';
import type { Crosswalk, Mapping, OnRecent, Preview } from './mappingApi';
import { aCadConnection, aConnection, anAcceptance, draftRule } from './testConnection';
import { aList, aMapping, anEntry, aPreview, aSample, mappingId } from './testMapping';

const navigate = vi.fn<(to: unknown) => Promise<void>>(() => Promise.resolve());
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, className }: { children: ReactNode; className?: string }) => (
    <a href="/app/x" className={className}>
      {children}
    </a>
  ),
  useNavigate: () => navigate,
  useBlocker: () => ({ status: 'idle' }),
}));

const everything = ['interface.read', 'interface.configure', 'interface.activate', 'interface.content'];
let permissions: string[] = everything;
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h', hotkeys: [] } }),
}));

let connection: Connection;
let versions: MappingVersion[];
let mapping: Mapping;
/** The versions beside the one shown, by id. */
let others: Record<string, Mapping>;
let onRecent: OnRecent;
const runOnRecent = vi.fn();
let lists: Crosswalk[];
let preview: Preview;
let previewFails: Error | false = false;
const openSample = vi.fn();
const runPreview = vi.fn();
const calls = {
  startDraft: vi.fn(),
  saveLines: vi.fn(),
  putLive: vi.fn(),
  discardDraft: vi.fn(),
  uploadSample: vi.fn(),
  answerCode: vi.fn(),
};
// What the connection accepts without a person: nothing, unless a test says otherwise.
let accepting: Acceptance | Promise<Acceptance> = anAcceptance();
vi.mock('./api', async (original) => {
  const real = await original<typeof import('./api')>();
  return {
    ...real,
    connectionQuery: (id: string) => ({
      queryKey: real.interfaceKeys.detail(id),
      queryFn: () => Promise.resolve(connection),
    }),
    mappingsQuery: (id: string) => ({
      queryKey: real.interfaceKeys.mappings(id),
      queryFn: () => Promise.resolve(versions),
    }),
    acceptanceQuery: (id: string) => ({
      queryKey: real.interfaceKeys.acceptance(id),
      queryFn: () => Promise.resolve(accepting),
    }),
  };
});
vi.mock('./mappingApi', async (original) => {
  const real = await original<typeof import('./mappingApi')>();
  return {
    ...real,
    mappingQuery: (id: string, m: string) => ({
      queryKey: real.mappingKeys.mapping(id, m),
      queryFn: () => Promise.resolve(others[m] ?? mapping),
    }),
    onRecentQuery: (id: string, v: { id: string; revision: number }, isAskedFor: boolean) => ({
      enabled: isAskedFor,
      queryKey: [...real.mappingKeys.previews(id), 'recent', v.id, v.revision],
      queryFn: () => {
        runOnRecent(v.id);
        return Promise.resolve(onRecent);
      },
    }),
    sampleQuery: (id: string, s: { id: string }) => ({
      queryKey: real.mappingKeys.sample(id, s.id),
      queryFn: () => openSample() as Promise<unknown>,
      staleTime: Infinity,
    }),
    previewQuery: (id: string, m: Mapping) => ({
      queryKey: [...real.mappingKeys.previews(id), m.version.id, m.version.revision, m.sample?.id],
      queryFn: () => {
        runPreview();
        return previewFails ? Promise.reject(previewFails) : Promise.resolve(preview);
      },
    }),
    crosswalksQuery: (id: string) => ({
      queryKey: real.mappingKeys.crosswalks(id),
      queryFn: () => Promise.resolve(lists),
    }),
    ...Object.fromEntries(
      Object.entries(calls).map(([name, call]) => [name, (...args: unknown[]) => call(...args) as unknown]),
    ),
  };
});

const { MatchFieldsScreen } = await import('./MatchFieldsScreen');
const { MatchCodesScreen } = await import('./MatchCodesScreen');
const { SampleTestScreen } = await import('./SampleTestScreen');
const { RecentMessagesScreen } = await import('./RecentMessagesScreen');
const { mappingKeys } = await import('./mappingApi');
const { ApiProblem } = await import('../../api/problems');

const id = aConnection().id;
let client: QueryClient;
async function open(Screen: typeof MatchFieldsScreen, title: string, search = {}) {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <Screen connectionId={id} search={search} />
    </QueryClientProvider>,
  );
  await screen.findByRole('heading', { level: 1, name: title });
  await waitFor(() => expect(screen.queryByText(/^(Loading|Opening|Running)/)).toBeNull());
  return view;
}
const fieldsPage = (search = {}) => open(MatchFieldsScreen, 'Match fields', search);
const codesPage = () => open(MatchCodesScreen, 'Match codes');
const testPage = () => open(SampleTestScreen, 'Test with the sample');

/** The page moves the focus to what it has just said, a few frames later, which closes a drop-down opened meanwhile. */
const told = (text: string | RegExp) =>
  waitFor(() => {
    expect(document.activeElement).not.toBe(document.body);
    expect(document.activeElement).toHaveTextContent(text);
  });

async function pick(label: string | RegExp, option: string) {
  await userEvent.click(screen.getByRole('button', { name: label }));
  await userEvent.click(await screen.findByRole('option', { name: option }));
}
const stale = () =>
  new ApiProblem(409, { status: 409, code: 'conflict', title: 'Conflict', detail: 'Someone else changed it first.' });

beforeEach(() => {
  permissions = everything;
  connection = aCadConnection();
  mapping = aMapping();
  versions = [mapping.version];
  others = {};
  lists = [aList()];
  preview = aPreview();
  previewFails = false;
  vi.clearAllMocks();
  openSample.mockResolvedValue({
    sample: aSample(),
    fields: [
      { name: 'Ref', examples: ['A-1', 'A-2'] },
      { name: 'When', examples: ['12/21/2026 14:30'] },
    ],
    suggestions: [{ line: { to: 'reference', change: 'Copy', from: ['Ref'] }, reason: 'Same name' }],
  });
});

describe('matching fields', () => {
  it('fills in the suggestions, and saves the whole draft with the revision it was opened on', async () => {
    const { container } = await fieldsPage();
    expect(screen.getByText(/0 of 6 matched; required and not matched: Reference/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save the draft' })).toBeDisabled();

    await userEvent.click(screen.getByRole('button', { name: 'Fill in 1 suggested match' }));
    await told(/1 match is filled in/);
    await pick(/Their field for “Occurred”/, 'When');
    expect(screen.getByText('Written as 12/21/2026 14:30')).toBeInTheDocument();
    expect(screen.getByText('Changes not saved')).toBeInTheDocument();
    expect(screen.getByText('A-1 · A-2')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    calls.saveLines.mockImplementation((_c, _m, lines: Mapping['lines']) =>
      Promise.resolve(aMapping({ version: { revision: 2 }, lines, beforeLive: [] })),
    );
    await userEvent.click(screen.getByRole('button', { name: 'Save the draft' }));
    expect(await screen.findByText('Version 1 is saved as a draft.')).toBeInTheDocument();
    const [, savedId, lines, revision] = calls.saveLines.mock.calls[0] as [string, string, Mapping['lines'], number];
    expect([savedId, revision]).toEqual([mappingId, 1]);
    expect(lines).toEqual([
      { to: 'reference', change: 'Copy', from: ['Ref'] },
      expect.objectContaining({ to: 'occurred', from: ['When'], pattern: 'MonthDayYear24Hour' }),
    ]);
    expect(screen.queryByText('Changes not saved')).toBeNull();
    expect(screen.getByRole('button', { name: /Put version 1 live|Put it live/ })).toBeInTheDocument();
  });

  it('can open the sample again after a failure, with the fields kept meanwhile', async () => {
    const opens = { sample: aSample(), fields: [{ name: 'Ref', examples: ['1'] }], suggestions: [] };
    let arrive: (sample: unknown) => void = () => undefined;
    openSample.mockRejectedValueOnce(new Error('unread')).mockReturnValueOnce(new Promise((r) => (arrive = r)));
    await fieldsPage();
    expect(await screen.findByText('Could not open the sample')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    // Still read: the message, its button and the fields stay.
    expect(screen.getByText('Could not open the sample')).toBeInTheDocument();
    const field = screen.getByRole('list', { name: /Our fields/ });
    expect(within(field).getAllByRole('textbox')[0]).toBeDisabled();
    arrive(opens);
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Our fields' })).toHaveFocus());
    expect(screen.queryByText('Could not open the sample')).toBeNull();
  });

  it('says nothing of a sample that failed to open once there is another', async () => {
    openSample.mockRejectedValueOnce(new Error('unread')).mockReturnValueOnce(new Promise(() => undefined));
    await fieldsPage();
    expect(await screen.findByText('Could not open the sample')).toBeInTheDocument();
    mapping = aMapping({ ...mapping, sample: { ...aSample(), id: 'another' } });
    await act(() => client.invalidateQueries({ queryKey: mappingKeys.mapping(id, mapping.version.id) }));
    await waitFor(() => expect(openSample).toHaveBeenCalledTimes(2));
    expect(screen.queryByText('Could not open the sample')).toBeNull();
  });

  it('does not save a match that lacks a setting, and says which', async () => {
    openSample.mockResolvedValue({
      sample: aSample(),
      fields: [{ name: 'When', examples: ['soon'] }],
      suggestions: [],
    });
    await fieldsPage();
    await pick(/Their field for “Occurred”/, 'When');
    await userEvent.click(screen.getByRole('button', { name: 'Save the draft' }));
    expect(screen.getByRole('alert')).toHaveTextContent('Choose how its dates are written.');
    expect(calls.saveLines).not.toHaveBeenCalled();

    await waitFor(() => expect(document.activeElement).toHaveAttribute('id', 'match-occurred'));
    await userEvent.click(screen.getByRole('button', { name: 'Change how: Occurred' }));
    const dialog = await screen.findByRole('dialog');
    expect((await axe(dialog)).violations).toEqual([]);
    await userEvent.click(within(dialog).getByRole('button', { name: /How its dates are written/ }));
    await userEvent.click(await screen.findByRole('option', { name: '12/21/2026 14:30' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Use this' }));
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('combines two of their fields', async () => {
    await fieldsPage();
    await userEvent.click(screen.getByRole('button', { name: 'Make it another way: Title' }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.click(within(dialog).getByRole('button', { name: /Copy as it is/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Combine fields' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Use this' }));
    expect(within(dialog).getByText('Choose two or more fields to combine.')).toBeInTheDocument();
    for (const [box, name] of [
      [/Field 1/, 'Ref'],
      [/Field 2/, 'When'],
    ] as const) {
      await userEvent.click(within(dialog).getByRole('button', { name: box }));
      await userEvent.click(await screen.findByRole('option', { name }));
    }
    await userEvent.click(within(dialog).getByRole('button', { name: 'Use this' }));
    expect(await screen.findByText('Ref + When')).toBeInTheDocument();
  });

  it('keeps what was typed when someone else saved the draft first, and offers theirs', async () => {
    await fieldsPage();
    await userEvent.click(screen.getByRole('button', { name: 'Fill in 1 suggested match' }));
    mapping = aMapping({ version: { revision: 2 }, lines: [{ to: 'title', change: 'Copy', from: ['When'] }] });
    calls.saveLines.mockRejectedValue(stale());
    await userEvent.click(screen.getByRole('button', { name: 'Save the draft' }));
    expect(await screen.findByText(/Someone else changed it first/)).toBeInTheDocument();
    expect(await screen.findByText(/changed by someone else while you worked on it/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Their field for “Reference”/ })).toHaveTextContent('Ref');

    await userEvent.click(screen.getByRole('button', { name: 'Drop my changes and load it' }));
    expect(screen.getByRole('button', { name: /Their field for “Title”/ })).toHaveTextContent('When');
    expect(screen.queryByText(/changed by someone else/)).toBeNull();
  });

  it('keeps what was typed when someone else put the draft live meanwhile', async () => {
    await fieldsPage();
    await userEvent.click(screen.getByRole('button', { name: 'Fill in 1 suggested match' }));
    mapping = aMapping({ version: { revision: 2, status: 'Live' }, sample: null, beforeLive: [] });
    await client.invalidateQueries({ queryKey: mappingKeys.mapping(id, mappingId) });
    expect(await screen.findByText(/changed by someone else while you worked on it/)).toBeInTheDocument();
    expect(screen.getByRole('list', { name: /Our fields/ })).toHaveTextContent('Ref');
    // A copy is made of what was saved, so it is not offered over what was not.
    expect(screen.queryByRole('button', { name: 'Change the matches' })).toBeNull();
  });

  it('keeps the version with unsaved matches on the page when someone else ended the draft and began another', async () => {
    const live = aMapping({ version: { id: 'v0', number: 1, status: 'Live' } });
    mapping = aMapping({ version: { number: 2 } });
    versions = [mapping.version, live.version];
    await fieldsPage();
    await userEvent.click(screen.getByRole('button', { name: 'Fill in 1 suggested match' }));
    mapping = aMapping({ version: { number: 2, revision: 2, status: 'Discarded' } });
    versions = [aMapping({ version: { id: 'v3', number: 3 } }).version, mapping.version, live.version];
    await client.invalidateQueries({ queryKey: ['interfaces'] });
    expect(await screen.findByText(/changed by someone else while you worked on it/)).toBeInTheDocument();
    expect(screen.getByRole('list', { name: /Our fields/ })).toHaveTextContent('Ref');
    expect(screen.queryByRole('button', { name: 'Copy into a new draft' })).toBeNull();

    // Once they are dropped, the page is on the draft of now.
    await userEvent.click(screen.getByRole('button', { name: 'Drop my changes and load it' }));
    expect(await screen.findByText('Version 3 (shown)')).toBeInTheDocument();
  });

  it('says that unsaved matches were not saved when the connection was retired meanwhile', async () => {
    await fieldsPage();
    await userEvent.click(screen.getByRole('button', { name: 'Fill in 1 suggested match' }));
    connection = aCadConnection({ status: 'Retired' });
    await client.invalidateQueries({ queryKey: ['interfaces'] });
    expect(await screen.findByText('The matches you changed were not saved')).toBeInTheDocument();
    expect(screen.getByText(/0 of 6 matched/)).toBeInTheDocument();
  });

  it('discards the draft with what was not saved, and says so', async () => {
    versions = [mapping.version];
    await fieldsPage();
    await userEvent.click(screen.getByRole('button', { name: 'Fill in 1 suggested match' }));
    await userEvent.click(screen.getByRole('button', { name: 'Discard the draft' }));
    const question = await screen.findByRole('alertdialog');
    expect(within(question).getByText(/not saved are lost/)).toBeInTheDocument();
    mapping = aMapping({ version: { status: 'Discarded', revision: 2 } });
    versions = [mapping.version];
    calls.discardDraft.mockResolvedValue(mapping);
    await userEvent.click(within(question).getByRole('button', { name: 'Discard' }));
    expect(await screen.findByText('Version 1 is discarded.')).toBeInTheDocument();
    expect(calls.discardDraft).toHaveBeenCalledWith(id, mappingId, 1);
    expect(await screen.findByRole('button', { name: 'Start matching' })).toBeInTheDocument();
  });

  it('offers no test of a sample whose kind of content the reader may not open', async () => {
    openSample.mockRejectedValue(
      new ApiProblem(403, { status: 403, code: 'forbidden', title: 'No', detail: 'This takes call.remarks.' }),
    );
    await fieldsPage();
    expect(await screen.findByText('This takes call.remarks.')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Their field for “Reference”/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Test with the sample/ })).toBeNull();
  });

  it('starts a code made another way as a crosswalk', async () => {
    await fieldsPage();
    await userEvent.click(screen.getByRole('button', { name: 'Make it another way: Kind' }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByRole('button', { name: /Match its codes/ })).toBeInTheDocument();
  });

  it('takes no change while a save is on its way, as its answer replaces the lines', async () => {
    await fieldsPage();
    await userEvent.click(screen.getByRole('button', { name: 'Fill in 1 suggested match' }));
    calls.saveLines.mockReturnValue(new Promise(() => undefined));
    await userEvent.click(screen.getByRole('button', { name: 'Save the draft' }));
    expect(screen.getByRole('button', { name: /Their field for “Title”/ })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Change how: Reference' })).toBeDisabled();
  });

  it('keeps how a field is made while its typed name is typed again, and takes it off when left empty', async () => {
    permissions = ['interface.read', 'interface.configure'];
    mapping = aMapping({ lines: [{ to: 'title', change: 'Split', from: ['Old'], separator: ',', part: 2 }] });
    await fieldsPage();
    const box = () => screen.getByRole('textbox', { name: /Their field for “Title”/ });
    await userEvent.clear(box());
    await userEvent.type(box(), 'New');
    expect(screen.getByText('Part 2 between “,”')).toBeInTheDocument();
    await userEvent.clear(box());
    await userEvent.tab();
    expect(screen.queryByText(/^Part 2/)).toBeNull();
  });

  it('trims a typed name when Enter sends the dialog', async () => {
    permissions = ['interface.read', 'interface.configure'];
    await fieldsPage();
    await userEvent.click(screen.getByRole('button', { name: 'Make it another way: Title' }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Their field/ }), 'Nature {Enter}');
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(screen.getByRole('textbox', { name: /Their field for “Title”/ })).toHaveValue('Nature');
  });

  it('shows a draft saved elsewhere at once where nothing was changed here', async () => {
    await fieldsPage();
    mapping = aMapping({ version: { revision: 2 }, lines: [{ to: 'title', change: 'Copy', from: ['When'] }] });
    await client.invalidateQueries({ queryKey: mappingKeys.mapping(id, mappingId) });
    await waitFor(() =>
      expect(screen.getByRole('button', { name: /Their field for “Title”/ })).toHaveTextContent('When'),
    );
    expect(screen.queryByText('Changes not saved')).toBeNull();
  });

  it('never opens the sample for one who may not: field names are typed', async () => {
    permissions = ['interface.read', 'interface.configure'];
    await fieldsPage();
    expect(openSample).not.toHaveBeenCalled();
    expect(screen.getByText(/type the other system’s field names/)).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: /Their field for “Reference”/ }), 'CALL NO ');
    await userEvent.tab();
    calls.saveLines.mockResolvedValue(aMapping({ version: { revision: 2 } }));
    await userEvent.click(screen.getByRole('button', { name: 'Save the draft' }));
    expect(calls.saveLines.mock.calls[0]?.[2]).toEqual([{ to: 'reference', change: 'Copy', from: ['CALL NO'] }]);
    expect(screen.queryByRole('button', { name: /Test with the sample/ })).toBeNull();
  });

  it('shows the live version to read, and changes it through a new draft', async () => {
    mapping = aMapping({
      version: { status: 'Live' },
      lines: [{ to: 'reference', change: 'Copy', from: ['Ref'] }],
      beforeLive: [],
      sample: null,
    });
    versions = [mapping.version];
    await fieldsPage();
    expect(screen.getAllByText('Ref')).not.toHaveLength(0);
    expect(screen.queryByRole('button', { name: /Their field/ })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Save the draft' })).toBeNull();
    const draft = aMapping({ version: { id: 'new', number: 2, copiedFromNumber: 1 } });
    calls.startDraft.mockResolvedValue(draft);
    await userEvent.click(screen.getByRole('button', { name: 'Change the matches' }));
    expect(await screen.findByText(/Version 2 is a draft copied from version 1/)).toBeInTheDocument();
    expect(calls.startDraft.mock.calls[0]?.[2]).toBe(mappingId);
    expect(navigate).toHaveBeenCalledWith(expect.objectContaining({ search: { mapping: 'new' } }));
  });

  describe('beside another version', () => {
    const line = (to: string, from: string) => ({ to, change: 'Copy' as const, from: [from] });
    const live = aMapping({
      version: { id: 'v2', number: 2, status: 'Live', wentLiveUtc: '2026-12-10T15:00:00' },
      lines: [line('reference', 'Ref'), line('title', 'Nature')],
    });
    const earlier = aMapping({
      version: { number: 1, status: 'Earlier', wentLiveUtc: '2026-12-01T15:00:00' },
      lines: [line('reference', 'Ref'), line('note', 'Remark')],
      beforeLive: [],
      sample: null,
    });

    it('shows what an earlier one matches another way than the live one, and brings it back as a draft', async () => {
      mapping = earlier;
      others = { v2: live };
      versions = [live.version, earlier.version];
      const { container } = await fieldsPage({ mapping: mappingId });
      const differs = await screen.findByRole('region', { name: 'What differs from version 2, live now' });
      const grid = await within(differs).findByRole('grid', { name: 'Fields matched another way, 2 of 6' });
      expect(within(grid).getByText('Title').closest('[role="row"]')).toHaveTextContent('Nature: copy as it is');
      expect(within(grid).getByText('Note').closest('[role="row"]')).toHaveTextContent('Not matched');
      expect(within(grid).queryByText('Reference')).toBeNull();
      expect(differs).toHaveTextContent('those of today count, whichever is live');
      expect(screen.getByRole('link', { name: 'Try it on recent messages' })).toBeInTheDocument();
      expect((await axe(container)).violations).toEqual([]);

      calls.startDraft.mockResolvedValue(aMapping({ version: { id: 'new', number: 3, copiedFromNumber: 1 } }));
      await userEvent.click(screen.getByRole('button', { name: 'Bring back version 1' }));
      expect(await screen.findByText(/Version 3 is a draft copied from version 1/)).toBeInTheDocument();
      expect(calls.startDraft.mock.calls[0]?.[2]).toBe(mappingId);
    });

    it('says that a draft is in the way of bringing one back', async () => {
      const draft = aMapping({ version: { id: 'v3', number: 3 } });
      mapping = earlier;
      others = { v2: live, v3: draft };
      versions = [draft.version, live.version, earlier.version];
      await fieldsPage({ mapping: mappingId });
      expect(screen.queryByRole('button', { name: /Bring back/ })).toBeNull();
      expect(screen.getByText(/first put version 3 live or discard it/)).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Open the draft, version 3' })).toBeInTheDocument();
    });

    it('compares a draft with what is on the page, saved or not, and with another version when asked', async () => {
      permissions = ['interface.read', 'interface.configure'];
      const draft = aMapping({ version: { number: 3 }, lines: live.lines });
      mapping = draft;
      others = { v2: live, v1: earlier };
      versions = [draft.version, live.version, { ...earlier.version, id: 'v1' }];
      await fieldsPage();
      expect(await screen.findByText('Nothing: every field is matched as in version 2.')).toBeInTheDocument();
      const box = screen.getByRole('textbox', { name: /Their field for “Title”/ });
      await userEvent.clear(box);
      await userEvent.type(box, 'Type');
      const differs = screen.getByRole('region', { name: 'What differs from version 2, live now' });
      expect(await within(differs).findByRole('grid')).toHaveTextContent('Type: copy as it is');
    });

    it('takes no room where there is only one version', async () => {
      await fieldsPage();
      expect(screen.queryByRole('heading', { name: /^(Compare|What differs)/ })).toBeNull();
    });
  });

  it('lets a reader look and change nothing', async () => {
    permissions = ['interface.read'];
    await fieldsPage();
    expect(openSample).not.toHaveBeenCalled();
    for (const name of [
      /Their field/,
      /Change how|another way/,
      'Save the draft',
      'Discard the draft',
      /Upload/,
      /live/,
    ])
      expect(screen.queryByRole('button', { name })).toBeNull();
  });

  it('puts the draft live only when asked twice, with the revision asked about', async () => {
    mapping = aMapping({
      version: { revision: 4 },
      beforeLive: [],
      lines: [{ to: 'reference', change: 'Copy', from: ['Ref'] }],
    });
    versions = [mapping.version];
    await fieldsPage();
    await userEvent.click(screen.getByRole('button', { name: /live/ }));
    const question = await screen.findByRole('alertdialog');
    expect(calls.putLive).not.toHaveBeenCalled();
    calls.putLive.mockResolvedValue(
      aMapping({ version: { status: 'Live', revision: 5 }, sample: null, beforeLive: [] }),
    );
    await userEvent.click(within(question).getByRole('button', { name: /live/i }));
    expect(await screen.findByText(/Version 1 is live/)).toBeInTheDocument();
    expect(calls.putLive).toHaveBeenCalledWith(id, mappingId, 4, false);
  });

  it('asks whether automatic acceptance goes on under the new version, and stops it unless that is ticked', async () => {
    accepting = anAcceptance({ kinds: [draftRule({ position: 'On', revision: 1 })] });
    mapping = aMapping({
      version: { revision: 4 },
      beforeLive: [],
      lines: [{ to: 'reference', change: 'Copy', from: ['Ref'] }],
    });
    versions = [mapping.version];
    await fieldsPage();
    calls.putLive.mockResolvedValue(
      aMapping({ version: { status: 'Live', revision: 5 }, sample: null, beforeLive: [] }),
    );
    await userEvent.click(await screen.findByRole('button', { name: 'Put version 1 live' }));
    const question = await screen.findByRole('alertdialog');
    expect(question).toHaveTextContent('automatic acceptance stops when this one goes live');
    const goesOn = await within(question).findByRole('checkbox', {
      name: /Keep accepting automatically under this version/,
    });
    expect(goesOn).not.toBeChecked();
    await userEvent.click(goesOn);
    await userEvent.click(within(question).getByRole('button', { name: 'Put it live' }));
    await waitFor(() => expect(calls.putLive).toHaveBeenCalledWith(id, mappingId, 4, true));
    accepting = anAcceptance();
  });

  it('asks on what stands when the button is pressed, and says so when that could not be read', async () => {
    mapping = aMapping({
      version: { revision: 4 },
      beforeLive: [],
      lines: [{ to: 'reference', change: 'Copy', from: ['Ref'] }],
    });
    versions = [mapping.version];
    await fieldsPage();
    calls.putLive.mockResolvedValue(
      aMapping({ version: { status: 'Live', revision: 5 }, sample: null, beforeLive: [] }),
    );
    const press = () => userEvent.click(screen.getByRole('button', { name: 'Put version 1 live' }));
    // Somebody turned a kind on since the page was opened.
    accepting = anAcceptance({ kinds: [draftRule({ position: 'On', revision: 1 })] });
    await press();
    let question = await screen.findByRole('alertdialog');
    expect(question).toHaveTextContent('automatic acceptance stops when this one goes live');
    await userEvent.click(within(question).getByRole('button', { name: 'Not yet' }));

    // Not read: the question says what the server will do, and offers no box for what it cannot know.
    const unread = Promise.reject<Acceptance>(new Error('offline'));
    unread.catch(() => undefined);
    accepting = unread;
    await press();
    question = await screen.findByRole('alertdialog');
    expect(question).toHaveTextContent(
      'We could not check whether this connection accepts incoming data automatically.',
    );
    expect(within(question).queryByRole('checkbox')).toBeNull();
    await userEvent.click(within(question).getByRole('button', { name: 'Put it live' }));
    await waitFor(() => expect(calls.putLive).toHaveBeenCalledWith(id, mappingId, 4, false));
    accepting = anAcceptance();
  });

  it('reads the draft again when it could not be put live, so the next try is about what stands now', async () => {
    const lines = [{ to: 'reference', change: 'Copy' as const, from: ['Ref'] }];
    mapping = aMapping({ version: { revision: 4 }, beforeLive: [], lines });
    versions = [mapping.version];
    await fieldsPage();
    calls.putLive.mockRejectedValue(stale());
    const ask = async () => {
      await userEvent.click(screen.getByRole('button', { name: 'Put version 1 live' }));
      await userEvent.click(
        within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Put it live' }),
      );
    };
    mapping = aMapping({ version: { revision: 5 }, beforeLive: [], lines });
    await ask();
    await told(/Could not put it live/);
    await ask();
    await waitFor(() => expect(calls.putLive).toHaveBeenLastCalledWith(id, mappingId, 5, false));
  });

  it('uploads a sample as the type its name says, and refuses another file here', async () => {
    mapping = aMapping({ sample: null });
    await fieldsPage();
    const input = document.querySelector('input[type=file]') as HTMLInputElement;
    await userEvent.upload(input, new File(['x'], 'calls.xlsx'), { applyAccept: false });
    expect(screen.getByText('Choose a CSV, JSON or XML file.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Upload the sample' })).toBeDisabled();
    const file = new File(['a,b'], 'calls.csv', { type: 'application/vnd.ms-excel' });
    await userEvent.upload(input, file);
    calls.uploadSample.mockResolvedValue(aSample());
    await userEvent.click(screen.getByRole('button', { name: 'Upload the sample' }));
    expect(calls.uploadSample).toHaveBeenCalledWith(
      id,
      expect.objectContaining({ key: 'call-for-service' }),
      file,
      'text/csv',
    );
  });
});

describe('matching codes', () => {
  beforeEach(() => {
    lists = [
      aList({
        unmatched: 1,
        entries: [
          anEntry({ theirValue: 'P7', timesHeld: 2, revision: 3 }),
          anEntry({
            theirValue: 'P1',
            disposition: 'MapTo',
            ourValue: 'urgent',
            ourLabel: 'Urgent',
            answeredBy: 'Ada',
            revision: 6,
          }),
        ],
      }),
    ];
    preview = aPreview({ unmatchedCodeCount: 1, unmatchedCodes: [{ listKey: 'kinds', theirValue: 'P9', items: 2 }] });
  });

  it('saves the answers chosen, one after the other, with the revision each was seen at', async () => {
    const { container } = await codesPage();
    expect(await screen.findByText('In 2 items of the sample')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    await pick(/Answer for “P7”/, 'Urgent');
    await pick(/Answer for “P9”/, 'Skip messages with this code');
    expect(screen.getByText('2 answers not saved')).toBeInTheDocument();
    let running = 0;
    calls.answerCode.mockImplementation(async () => {
      expect(++running).toBe(1);
      await Promise.resolve();
      running--;
    });
    await userEvent.click(screen.getByRole('button', { name: 'Save answers' }));
    expect(await screen.findByText('2 answers are saved.')).toBeInTheDocument();
    expect(calls.answerCode.mock.calls.map((c) => c[2] as unknown)).toEqual([
      { theirValue: 'P7', disposition: 'MapTo', ourValue: 'urgent', expectedRevision: 3 },
      { theirValue: 'P9', disposition: 'SkipMessage', ourValue: null, expectedRevision: null },
    ]);
    expect(screen.queryByText(/not saved/)).toBeNull();
  });

  it('says which answer was refused, and does not keep one made on an answer that changed', async () => {
    await codesPage();
    await pick(/Answer for “P7”/, 'Urgent');
    await pick(/Answer for “P9”/, 'Routine');
    calls.answerCode.mockRejectedValueOnce(stale()).mockResolvedValueOnce(undefined);
    await userEvent.click(screen.getByRole('button', { name: 'Save answers' }));
    expect(await screen.findByText('1 answer is saved. 1 was not: see the list.')).toBeInTheDocument();
    expect(screen.getByText('Someone else changed it first.')).toBeInTheDocument();
    expect(screen.queryByText(/not saved$/)).toBeNull();
  });

  it('says why when no answer was taken', async () => {
    await codesPage();
    await pick(/Answer for “P7”/, 'Urgent');
    calls.answerCode.mockRejectedValue(stale());
    await userEvent.click(screen.getByRole('button', { name: 'Save answers' }));
    expect(await screen.findByText('Could not save the answers')).toBeInTheDocument();
    expect(screen.getAllByText('Someone else changed it first.')).toHaveLength(2);
    expect(screen.queryByText(/could not be reached/)).toBeNull();
  });

  it('never says a list has no code to answer before the sample was read', async () => {
    lists = [aList()];
    previewFails = new Error('unread');
    await codesPage();
    expect(await screen.findByText('Could not read the codes in the sample')).toBeInTheDocument();
    expect(screen.getByText(/^No code from a message is waiting/)).toBeInTheDocument();
    previewFails = false;
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('In 2 items of the sample')).toBeInTheDocument();
    expect(screen.queryByText(/^No code/)).toBeNull();
    // The button is gone, and the focus is on the list it was about.
    await waitFor(() => expect(document.activeElement).toHaveProperty('tagName', 'H2'));
  });

  it('leaves the focus with who went on to something else while the sample was read again', async () => {
    previewFails = new Error('unread');
    await codesPage();
    await userEvent.click(await screen.findByRole('button', { name: 'Try again' }));
    await screen.findByText('Could not read the codes in the sample');
    previewFails = false;
    const elsewhere = screen.getAllByRole('button', { name: /^Add/ })[0] as HTMLElement;
    const again = screen.getByRole('button', { name: 'Try again' });
    fireEvent.click(again);
    elsewhere.focus();
    expect(await screen.findAllByText('In 2 items of the sample')).not.toHaveLength(0);
    await new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)));
    expect(elsewhere).toHaveFocus();
  });

  it('never says so to one who may not open the sample either', async () => {
    permissions = ['interface.read', 'interface.configure'];
    lists = [aList()];
    await codesPage();
    // Once the mapping is read too: the same words show while it is not.
    await waitFor(() => expect(client.getQueryData(mappingKeys.mapping(id, mapping.version.id))).toBeDefined());
    await act(() => Promise.resolve());
    expect(screen.getByText(/^No code from a message is waiting/)).toBeInTheDocument();
  });

  it('stops at the first answer the server could not take, and keeps the rest', async () => {
    await codesPage();
    await pick(/Answer for “P7”/, 'Urgent');
    await pick(/Answer for “P9”/, 'Routine');
    calls.answerCode.mockRejectedValue(new TypeError('Failed to fetch'));
    await userEvent.click(screen.getByRole('button', { name: 'Save answers' }));
    expect(await screen.findByText(/Could not save the answers/)).toBeInTheDocument();
    expect(calls.answerCode).toHaveBeenCalledTimes(1);
    expect(screen.getByText('2 answers not saved')).toBeInTheDocument();
  });

  it('keeps every answer when the session moved to another agency', async () => {
    await codesPage();
    await pick(/Answer for “P7”/, 'Urgent');
    await pick(/Answer for “P9”/, 'Routine');
    calls.answerCode.mockRejectedValue(new ApiProblem(409, { status: 409, code: 'agency-changed' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save answers' }));
    expect(await screen.findByText(/Could not save the answers/)).toBeInTheDocument();
    expect(calls.answerCode).toHaveBeenCalledTimes(1);
    expect(screen.getByText('2 answers not saved')).toBeInTheDocument();
  });

  it('changes an answer, and adds a code before a message brings it', async () => {
    await codesPage();
    await userEvent.click(screen.getByRole('button', { name: 'Change the answer for “P1”' }));
    await waitFor(() => expect(screen.getByRole('button', { name: /Answer for “P1”/ })).toHaveFocus());
    await pick(/Answer for “P1”/, 'Unknown, on purpose');
    await userEvent.click(screen.getByRole('button', { name: 'Add a code to Kind of item' }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Their code/ }), 'p1');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add to the answers' }));
    expect(within(dialog).getByText('This code is already on the list.')).toBeInTheDocument();
    expect((await axe(dialog)).violations).toEqual([]);
    const box = within(dialog).getByRole('textbox', { name: /Their code/ });
    await userEvent.clear(box);
    await userEvent.type(box, 'X2');
    await userEvent.click(within(dialog).getByRole('button', { name: /^Choose one|Answer/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Routine' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add to the answers' }));
    expect(await screen.findByText('Added by you, not saved yet')).toBeInTheDocument();
    expect(screen.getByText('2 answers not saved')).toBeInTheDocument();
  });

  it('hides the codes and the answers from one who may not open messages, and runs no test', async () => {
    permissions = ['interface.read', 'interface.configure'];
    lists = [aList({ unmatched: 1, entries: [anEntry({ theirValue: null, valueHidden: true })] })];
    await codesPage();
    expect(screen.getByText(/1 code is not shown/)).toBeInTheDocument();
    expect(runPreview).not.toHaveBeenCalled();
    expect(screen.queryByRole('button')).toBeNull();
  });

  it('keeps only the call types of a retired connection open to answers', async () => {
    connection = aCadConnection({ status: 'Retired' });
    lists = [aList(), aList({ listKey: 'call-type', name: 'Call type' })];
    await codesPage();
    expect(screen.queryByRole('button', { name: 'Add a code to Kind of item' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Add a code to Call type' })).toBeInTheDocument();
  });
});

describe('a version on recent messages', () => {
  const recentPage = () => open(RecentMessagesScreen, 'Try it on recent messages');
  beforeEach(() => {
    onRecent = {
      mappingId,
      number: 2,
      comparedWith: 1,
      messages: 12,
      oldestUtc: '2026-12-20T20:30:00',
      mapped: 9,
      held: 2,
      skipped: 0,
      notRead: 1,
      same: 6,
      different: 3,
      heldOnlyNow: 2,
      heldOnlyLive: 0,
      fields: [{ field: 'title', name: 'Title', messages: 3 }],
      heldFor: [{ cause: 'UnmatchedCode', reason: 'Kind has a code nobody has answered', messages: 2 }],
      examples: [
        {
          messageId: '0f0f0f0f-0000-4000-8000-0000000000d1',
          receivedUtc: '2026-12-23T15:00:00',
          liveOutcome: 'Mapped',
          nowOutcome: 'Mapped',
          reason: null,
          changes: [{ item: 1, field: 'title', name: 'Title', live: 'THEFT', now: null }],
        },
      ],
      leftOut: 1,
    };
    mapping = aMapping({ version: { number: 2 }, beforeLive: [] });
    versions = [mapping.version];
  });

  it('says first what would newly be held, then the fields, and shows a message as both versions make it', async () => {
    const { container } = await recentPage();
    expect(await screen.findByText('2 of 11 recent messages would be held that version 1 takes')).toBeInTheDocument();
    expect(screen.getByText(/Messages since Dec 20, 2026, 14:30/)).toBeInTheDocument();
    expect(screen.getByText('Fields that come out another way: Title (3).')).toBeInTheDocument();
    expect(screen.getByText('Kind has a code nobody has answered (2)')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Match codes' })).toBeInTheDocument();
    expect(screen.getByRole('row', { name: 'Title THEFT Empty' })).toBeInTheDocument();
    expect(screen.getByText(/1 more was left out: you may not see what it is about\./)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(screen.getByRole('button', { name: 'Put version 2 live' }));
    expect(await screen.findByRole('alertdialog')).toHaveTextContent('2 of 11 recent messages would be held');
  });

  it('is not run for who may open no such message: it says why, and offers the test with a sample', async () => {
    mapping = { ...mapping, recentRefusal: 'It reads them. This takes call.remarks.' };
    await recentPage();
    expect(await screen.findByText('It reads them. This takes call.remarks.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Test it with a sample of your own' })).toBeInTheDocument();
    expect(runOnRecent).not.toHaveBeenCalled();
  });

  it('runs once when it opens, and again only when asked', async () => {
    await recentPage();
    await waitFor(() => expect(runOnRecent).toHaveBeenCalledExactlyOnceWith(mappingId));
    await userEvent.click(await screen.findByRole('button', { name: 'Run it again' }));
    await waitFor(() => expect(runOnRecent).toHaveBeenCalledTimes(2));
  });

  it('is not run by itself on the version it was put live as, and says so beside the way to', async () => {
    await recentPage();
    await userEvent.click(await screen.findByRole('button', { name: 'Put version 2 live' }));
    calls.putLive.mockResolvedValue(
      aMapping({
        version: { ...mapping.version, status: 'Live', revision: mapping.version.revision + 1 },
        beforeLive: [],
      }),
    );
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Put it live' }));
    expect(await screen.findByText(/Version 2 is live/)).toBeInTheDocument();
    expect(screen.getByText('The version has changed since it was tried.')).toBeInTheDocument();
    expect(screen.queryByText(/live now/)).toBeNull();
    expect(runOnRecent).toHaveBeenCalledTimes(1);
    await userEvent.click(screen.getByRole('button', { name: 'Run it again' }));
    await waitFor(() => expect(runOnRecent).toHaveBeenCalledTimes(2));
  });
});

describe('the sample test', () => {
  it('says what would be held first, opens that item, and names each code with no answer', async () => {
    preview = aPreview({
      itemCount: 2,
      itemsWithProblems: 1,
      unmatchedCodeCount: 1,
      unmatchedCodes: [{ listKey: 'kinds', theirValue: 'P9', items: 1 }],
      items: [
        {
          number: 1,
          skipped: false,
          values: [
            { field: 'reference', name: 'Reference', state: 'Given', value: 'A-1', label: null },
            { field: 'occurred', name: 'Occurred', state: 'Given', value: '2026-12-21T20:30:00Z', label: null },
            { field: 'title', name: 'Title', state: 'Empty', value: null, label: null },
          ],
          problems: [],
          unmatched: [],
        },
        {
          number: 2,
          skipped: false,
          values: [{ field: 'reference', name: 'Reference', state: 'Given', value: 'A-2', label: null }],
          problems: [{ field: 'kind', kind: 'UnmatchedCode', reason: 'Kind has a code nobody has answered' }],
          unmatched: [{ field: 'kind', listKey: 'kinds', theirValue: 'P9' }],
        },
      ],
    } as Partial<Preview>);
    const { container } = await testPage();
    expect(await screen.findByText('1 item of 2 would be held for a person')).toBeInTheDocument();
    const second = screen.getByText(/Item 2, would be held: 1 problem/).closest('details');
    expect(second).toHaveAttribute('open');
    expect(screen.getByText(/Item 1, read in full/).closest('details')).not.toHaveAttribute('open');
    expect(screen.getByText(/14:30/)).toBeInTheDocument();
    expect(screen.getByText(/Before it can go live/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /live/ })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('runs again only when asked', async () => {
    await testPage();
    expect(await screen.findByText('The item is read in full')).toBeInTheDocument();
    expect(runPreview).toHaveBeenCalledTimes(1);
    await userEvent.click(screen.getByRole('button', { name: 'Run it again' }));
    await waitFor(() => expect(runPreview).toHaveBeenCalledTimes(2));
  });

  it('can be run again after a failure', async () => {
    previewFails = new Error('unread');
    await testPage();
    expect(await screen.findByText('Could not run the test')).toBeInTheDocument();
    previewFails = false;
    await userEvent.click(screen.getByRole('button', { name: 'Run it again' }));
    expect(await screen.findByText('The item is read in full')).toBeInTheDocument();
  });

  it('offers no second run where the reader may not open what the sample holds', async () => {
    previewFails = new ApiProblem(403, {
      status: 403,
      code: 'forbidden',
      title: 'No',
      detail: 'This takes call.remarks.',
    });
    await testPage();
    expect(await screen.findByText('This takes call.remarks.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Run it again' })).toBeNull();
  });

  it('says beside the button that a second person puts it live, where the agency asks for one', async () => {
    mapping = aMapping({ beforeLive: [], secondPersonRequired: true });
    await testPage();
    expect(await screen.findByRole('button', { name: 'Put version 1 live' })).toBeInTheDocument();
    expect(screen.getByText(/requires a second person to put it live: not Ada Admin/)).toBeInTheDocument();
  });

  it('is not run for one who may not open the sample', async () => {
    permissions = ['interface.read', 'interface.configure'];
    await testPage();
    expect(screen.getByText('You may not open the sample')).toBeInTheDocument();
    expect(runPreview).not.toHaveBeenCalled();
  });

  it('says there is nothing to match on a connection whose connector reads its messages as they are', async () => {
    connection = aConnection();
    await testPage();
    expect(screen.getByText('There is nothing to match on this connection')).toBeInTheDocument();
  });
});
