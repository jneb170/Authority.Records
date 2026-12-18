// The merge history (classic retirement B8c): nothing until there is a merge; each merge with who, when, why and the
// evidence; Undo merge for a reviewer while the name is not being edited, with a reason, and what it did.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import type { NameMerge } from './mergesApi';

const user = { userId: 'me', permissions: ['name.read', 'name.merge', 'records.read'] };
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, params }: { children: ReactNode; params?: { recordNumber?: string } }) => (
    <a href={`/app/names/by-number/${params?.recordNumber}`}>{children}</a>
  ),
}));
vi.mock('../../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
let merges: NameMerge[] = [];
let reads = 0;
const unmergeName = vi.fn();
vi.mock('./mergesApi', async (original) => ({
  ...(await original<typeof import('./mergesApi')>()),
  nameMergesQuery: (id: string) => ({
    queryKey: ['names', 'merges', id],
    queryFn: () => {
      reads += 1;
      return Promise.resolve(merges);
    },
  }),
  unmergeName: (...args: unknown[]) => unmergeName(...args) as unknown,
}));
vi.mock('../api', async (original) => ({
  ...(await original<typeof import('../api')>()),
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', 'display-names', ids],
    queryFn: () => Promise.resolve(Object.fromEntries(ids.map((id) => [id, id === 'u1' ? 'D. Reyes' : 'K. Lowe']))),
    enabled: ids.length > 0,
  }),
}));
const { NameMergeHistory } = await import('./NameMergeHistory');
const { unmergeText } = await import('./mergesApi');

const merge = (over: Partial<NameMerge> = {}): NameMerge => ({
  mergeId: 'm1',
  survivorNameId: 's',
  survivorRecordNumber: 10000,
  retiredNameId: 'r',
  retiredRecordNumber: 10002,
  mergedAtUtc: '2026-12-01T18:00:00',
  mergedByUserId: 'u1',
  reason: 'Same person: matching FBI number.',
  evidence: [
    { code: 'FBI', strength: 3, points: 100, description: 'Same FBI number' },
    { code: 'DOB', strength: 2, points: 30, description: 'Same date of birth' },
  ],
  unmergedAtUtc: null,
  unmergedByUserId: null,
  unmergeReason: null,
  canUndo: true,
  isUndone: false,
  ...over,
});

const when = (utc: string) => `at ${utc}`;

function show(editing = false) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const invalidate = vi.spyOn(client, 'invalidateQueries');
  const view = (now: boolean) => (
    <QueryClientProvider client={client}>
      <NameMergeHistory nameId="s" editing={now} when={when} />
    </QueryClientProvider>
  );
  const result = render(view(editing));
  return { ...result, invalidate, rerenderWith: (now: boolean) => result.rerender(view(now)) };
}

beforeEach(() => {
  reads = 0;
  unmergeName.mockReset();
  user.permissions = ['name.read', 'name.merge', 'records.read'];
});

describe('NameMergeHistory', () => {
  it('shows nothing while the name took part in no merge', async () => {
    merges = [];
    const { container } = show();
    await waitFor(() => expect(reads).toBe(1));
    expect(container).toBeEmptyDOMElement();
  });

  it('shows each merge with its names, who and when, the reason and the evidence', async () => {
    merges = [
      merge(),
      merge({
        mergeId: 'm0',
        retiredRecordNumber: 10005,
        isUndone: true,
        canUndo: false,
        unmergedAtUtc: '2026-12-02T09:00:00',
        unmergedByUserId: 'u2',
        unmergeReason: 'Different people after all.',
        evidence: [],
      }),
    ];
    const { container } = show();
    const card = await screen.findByRole('region', { name: 'Merge history' });
    const [latest, undone] = within(card).getAllByRole('listitem') as [HTMLElement, HTMLElement];
    expect(within(latest).getByRole('link', { name: '10002' })).toHaveAttribute('href', '/app/names/by-number/10002');
    expect(within(latest).getByRole('link', { name: '10000' })).toHaveAttribute('href', '/app/names/by-number/10000');
    expect(latest).toHaveTextContent('No. 10002 merged into No. 10000');
    expect(await within(latest).findByText(/at 2026-12-01T18:00:00 by D\. Reyes/)).toBeInTheDocument();
    expect(latest).toHaveTextContent('Same person: matching FBI number.');
    expect(latest).toHaveTextContent('Same FBI number; Same date of birth');
    expect(within(latest).getByRole('button', { name: 'Undo merge of No. 10002 into No. 10000' })).toBeInTheDocument();
    expect(undone).toHaveTextContent('Undone');
    expect(undone).toHaveTextContent('at 2026-12-02T09:00:00 by K. Lowe: Different people after all.');
    expect(within(undone).queryByRole('button')).toBeNull();
    expect(within(undone).queryByText('Evidence')).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('names nobody to a user who may not read display names, and offers no undo without name.merge', async () => {
    user.permissions = ['name.read'];
    merges = [merge()];
    show();
    const card = await screen.findByRole('region', { name: 'Merge history' });
    expect(card).toHaveTextContent('at 2026-12-01T18:00:00');
    expect(card).not.toHaveTextContent('D. Reyes');
    expect(within(card).queryByRole('button')).toBeNull();
  });

  it('offers no undo the server says can no longer be made', async () => {
    merges = [merge({ canUndo: false })];
    show();
    const card = await screen.findByRole('region', { name: 'Merge history' });
    expect(within(card).queryByRole('button')).toBeNull();
  });

  it('asks to save or release first while the name is being edited', async () => {
    merges = [merge()];
    show(true);
    const card = await screen.findByRole('region', { name: 'Merge history' });
    expect(within(card).queryByRole('button')).toBeNull();
    expect(card).toHaveTextContent('Save or release the name to undo this merge.');
  });

  it('withdraws an open undo when the name starts being edited, and does not bring it back after', async () => {
    merges = [merge()];
    const { rerenderWith } = show();
    await userEvent.click(await screen.findByRole('button', { name: /Undo merge of/ }));
    expect(await screen.findByRole('dialog', { name: 'Undo this merge?' })).toBeInTheDocument();
    act(() => rerenderWith(true));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    act(() => rerenderWith(false));
    expect(await screen.findByRole('button', { name: /Undo merge of/ })).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(unmergeName).not.toHaveBeenCalled();
  });

  it('undoes a merge with a reason, says what it did, reads everything again and focuses the heading', async () => {
    merges = [merge()];
    const result = {
      survivorRecordNumber: 10000,
      restoredRecordNumber: 10002,
      fieldsRestored: 2,
      fieldsKept: 1,
      itemsMovedBack: 5,
      itemsKept: 0,
    };
    unmergeName.mockResolvedValue(result);
    const { invalidate } = show();
    await userEvent.click(await screen.findByRole('button', { name: /Undo merge of/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Undo this merge?' });
    expect(dialog).toHaveTextContent(
      'No. 10002 comes back with what came from it. Anything changed or added on No. 10000 since the merge stays there.',
    );
    const reason = within(dialog).getByRole('textbox', { name: /Reason for undoing the merge/ });
    expect(reason).toHaveFocus();
    // No reason: said on the field, nothing sent.
    await userEvent.click(within(dialog).getByRole('button', { name: 'Undo merge' }));
    expect(within(dialog).getByText('Give a reason for undoing the merge.')).toBeInTheDocument();
    expect(unmergeName).not.toHaveBeenCalled();
    // The dialog is portalled outside the card: checked where it is.
    expect((await axe(document.body)).violations).toEqual([]);
    await userEvent.type(reason, '  Two brothers.  ');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Undo merge' }));
    expect(unmergeName).toHaveBeenCalledWith('m1', 'Two brothers.');
    expect(await screen.findByText(unmergeText(result))).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(invalidate).toHaveBeenCalledWith();
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Merge history' })).toHaveFocus());
  });

  it('keeps the dialog open while the undo is sent, so a refusal is shown', async () => {
    merges = [merge()];
    let refuse: (e: unknown) => void = () => undefined;
    unmergeName.mockImplementation(
      () =>
        new Promise((_resolve, reject) => {
          refuse = reject;
        }),
    );
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Undo merge of/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Undo this merge?' });
    await userEvent.type(within(dialog).getByRole('textbox'), 'Two brothers.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Undo merge' }));
    await userEvent.keyboard('{Escape}');
    expect(screen.getByRole('dialog', { name: 'Undo this merge?' })).toBeInTheDocument();
    act(() =>
      refuse(new ApiProblem(409, { status: 409, code: 'record.locked', detail: 'Someone else is editing No. 10000.' })),
    );
    expect(await within(dialog).findByText('Someone else is editing No. 10000.')).toBeInTheDocument();
    // Answered: Cancel closes it again.
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
  });

  it("puts the server's refusal of the reason on the field, and any other refusal in the dialog", async () => {
    merges = [merge()];
    unmergeName.mockRejectedValueOnce(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        errors: { reason: ['The reason can be at most 500 characters.'] },
      }),
    );
    unmergeName.mockRejectedValueOnce(
      new ApiProblem(409, { status: 409, code: 'name.unmerge.chained', detail: 'Undo the later merge first.' }),
    );
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Undo merge of/ }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(within(dialog).getByRole('textbox'), 'x');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Undo merge' }));
    expect(await within(dialog).findByText('The reason can be at most 500 characters.')).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Undo merge' }));
    expect(await within(dialog).findByText('Undo the later merge first.')).toBeInTheDocument();
  });
});

describe('unmergeText', () => {
  it('says what moved back, what was put back and what was kept, in the singular or plural', () => {
    expect(
      unmergeText({
        survivorRecordNumber: 10000,
        restoredRecordNumber: 10002,
        fieldsRestored: 0,
        fieldsKept: 0,
        itemsMovedBack: 1,
        itemsKept: 0,
      }),
    ).toBe('Merge undone. No. 10002 is back in the index; 1 link or detail row went back to it.');
    expect(
      unmergeText({
        survivorRecordNumber: 10000,
        restoredRecordNumber: 10002,
        fieldsRestored: 1,
        fieldsKept: 2,
        itemsMovedBack: 3,
        itemsKept: 1,
      }),
    ).toBe(
      'Merge undone. No. 10002 is back in the index; 3 links and detail rows went back to it and 1 field of No. 10000 was put back. 3 items changed or moved since the merge were left as they are.',
    );
  });
});
