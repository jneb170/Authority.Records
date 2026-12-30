// Closing the report ends the edit, so it waits while a part that is saved by itself holds input (Documents/specs/family-violence.md, PR 2).
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { Incident } from './api';
import { LifecycleBar } from './LifecycleBar';
import type { LifecycleAction } from './lifecycle';
import { emptyNibrs, lists } from './nibrs/testLists';

vi.mock('../../components/useUnsavedGuard', () => ({ useReportUnsaved: () => undefined }));
vi.mock('./nibrs/api', async (original) => ({
  ...(await original<typeof import('./nibrs/api')>()),
  nibrsCodeListsQuery: () => ({ queryKey: ['nibrs-code-lists'], queryFn: () => lists }),
  incidentNibrsQuery: (id: string) => ({ queryKey: ['incidents', 'detail', id, 'nibrs'], queryFn: () => readNibrs() }),
}));
const readNibrs = vi.fn();
const runLifecycle = vi.fn();
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentReadinessQuery: () => ({ queryKey: ['readiness'], queryFn: () => ({ isComplete: true, missing: [] }) }),
  runLifecycle: (...args: unknown[]) => runLifecycle(...args),
}));

const close: LifecycleAction = {
  id: 'close',
  request: 'close',
  label: 'Close report',
  confirmTitle: 'Close this report?',
  confirmBody: 'It can be reopened.',
  confirmLabel: 'Close',
  needsReason: false,
  needsReadiness: true,
  destructive: false,
  done: 'Closed.',
};
const bar = (heldBy?: string) => (
  <QueryClientProvider client={new QueryClient()}>
    <LifecycleBar
      incident={{ id: '1' } as Incident}
      actions={[close]}
      pending={false}
      heldBy={heldBy}
      save={vi.fn()}
      onEditingEnded={vi.fn()}
      onDone={vi.fn()}
      showReadiness={vi.fn()}
    />
  </QueryClientProvider>
);

it('does not close the report over a section being filled in, says why, and closes once it is saved or cancelled', async () => {
  const { rerender } = render(bar('the family violence section'));
  await userEvent.click(screen.getByRole('button', { name: 'Close report' }));
  const why = await screen.findByText(/Save or cancel the family violence section first/);
  expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  await waitFor(() => expect(document.activeElement).toContainElement(why));

  rerender(bar());
  expect(screen.queryByText(/first: closing the report/)).not.toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: 'Close report' }));
  expect(await screen.findByRole('alertdialog', { name: 'Close this report?' })).toBeInTheDocument();
});

describe('opening a draft whose state answers were filled in (roadmap 4.13, entry by type, E14 and E23)', () => {
  beforeEach(() => void runLifecycle.mockReset());
  const open: LifecycleAction = {
    ...close,
    id: 'open',
    request: 'open',
    label: 'Open report',
    confirmTitle: 'Open this report?',
    confirmBody: 'It becomes part of the record.',
    confirmLabel: 'Open',
  };
  const filledIn = () =>
    emptyNibrs({
      administrative: { ...emptyNibrs().administrative, cargoTheft: false, usesCargoTheft: true },
      filledAnswers: { answers: [{ answer: '2A', entryId: null, kind: 'Usual' }] },
    });
  function mount(
    actions: LifecycleAction[],
    settled?: () => Promise<unknown>,
    save?: () => Promise<boolean>,
    isRead = true,
  ) {
    const client = new QueryClient();
    readNibrs.mockResolvedValue(filledIn());
    if (isRead) client.setQueryData(['incidents', 'detail', '1', 'nibrs'], filledIn());
    render(
      <QueryClientProvider client={client}>
        <LifecycleBar
          incident={{ id: '1', status: 'Draft' } as Incident}
          actions={actions}
          pending={save !== undefined}
          save={save ?? vi.fn()}
          settled={settled}
          onEditingEnded={vi.fn()}
          onDone={vi.fn()}
          showReadiness={vi.fn()}
        />
      </QueryClientProvider>,
    );
    return client;
  }

  it('names them in the question, which is the check where the agency reviews no reports', async () => {
    mount([open, close]);
    await userEvent.click(screen.getByRole('button', { name: 'Open report' }));
    const question = await screen.findByRole('alertdialog', { name: 'Open this report?' });
    expect(await within(question).findByText(/Filled in for you for the state report/)).toHaveTextContent(
      'not a cargo theft. Opening the report records that you checked them.',
    );
    expect(within(question).queryByRole('link')).not.toBeInTheDocument();
  });

  it('names none in another action’s question', async () => {
    mount([open, close]);
    await userEvent.click(screen.getByRole('button', { name: 'Close report' }));
    const question = await screen.findByRole('alertdialog', { name: 'Close this report?' });
    expect(within(question).queryByText(/Filled in for you/)).not.toBeInTheDocument();
  });

  it('records no check of an answer that the save changed after the question listed it', async () => {
    const client = mount([open], undefined, async () => {
      // What a follow of that save does: the cargo answer went with the last offense that asks it.
      readNibrs.mockResolvedValue(emptyNibrs());
      client.setQueryData(['incidents', 'detail', '1', 'nibrs'], emptyNibrs());
      return true;
    });
    await userEvent.click(screen.getByRole('button', { name: 'Open report' }));
    const question = await screen.findByRole('alertdialog', { name: 'Open this report?' });
    await within(question).findByText(/Filled in for you/);
    await userEvent.click(within(question).getByRole('button', { name: 'Save and open' }));
    const said = await screen.findByText(
      'Saved, but not opened: an answer filled in for the state report has changed since it was listed here. Check it, then open the report.',
    );
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    await waitFor(() => expect(said.closest('[tabindex="-1"]')).toHaveFocus());
    expect(runLifecycle).not.toHaveBeenCalled();

    // Asked again, the question lists them as they are now.
    await userEvent.click(screen.getByRole('button', { name: 'Open report' }));
    expect(screen.queryByText(/Filled in for you/)).not.toBeInTheDocument();
    await userEvent.click(await screen.findByRole('button', { name: 'Save and open' }));
    await waitFor(() => expect(runLifecycle).toHaveBeenCalledWith('1', 'open', undefined));
    expect(screen.queryByText(/^Saved, but not opened/)).not.toBeInTheDocument();
  });

  it('records no check of answers the question could not list yet', async () => {
    mount([open], undefined, undefined, false);
    await userEvent.click(screen.getByRole('button', { name: 'Open report' }));
    const question = await screen.findByRole('alertdialog', { name: 'Open this report?' });
    expect(within(question).queryByText(/Filled in for you/)).not.toBeInTheDocument();
    await userEvent.click(within(question).getByRole('button', { name: 'Open' }));
    expect(
      await screen.findByText(
        'Not opened: the answers filled in for the state report were not on the page yet. Check them, then open the report.',
      ),
    ).toBeInTheDocument();
    expect(runLifecycle).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole('button', { name: 'Open report' }));
    const again = await screen.findByRole('alertdialog', { name: 'Open this report?' });
    expect(await within(again).findByText(/Filled in for you/)).toHaveTextContent('not a cargo theft');
    await userEvent.click(within(again).getByRole('button', { name: 'Open' }));
    await waitFor(() => expect(runLifecycle).toHaveBeenCalledWith('1', 'open', undefined));
  });

  it('records no check of an answer somebody changed elsewhere since the question listed it', async () => {
    mount([open]);
    await userEvent.click(screen.getByRole('button', { name: 'Open report' }));
    const question = await screen.findByRole('alertdialog', { name: 'Open this report?' });
    await within(question).findByText(/Filled in for you/);
    readNibrs.mockResolvedValue(emptyNibrs());
    await userEvent.click(within(question).getByRole('button', { name: 'Open' }));
    expect(await screen.findByText(/^Not opened: an answer filled in/)).toBeVisible();
    expect(runLifecycle).not.toHaveBeenCalled();
  });

  it('waits for the answers still following a save', async () => {
    let followed: () => void = () => undefined;
    mount([open], () => new Promise<void>((resolve) => (followed = resolve)));
    await userEvent.click(screen.getByRole('button', { name: 'Open report' }));
    const question = await screen.findByRole('alertdialog', { name: 'Open this report?' });
    await userEvent.click(within(question).getByRole('button', { name: 'Open' }));
    await Promise.resolve();
    expect(runLifecycle).not.toHaveBeenCalled();
    followed();
    await waitFor(() => expect(runLifecycle).toHaveBeenCalledWith('1', 'open', undefined));
  });
});
