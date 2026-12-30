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
}));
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
  const open: LifecycleAction = {
    ...close,
    id: 'open',
    request: 'open',
    label: 'Open report',
    confirmTitle: 'Open this report?',
    confirmBody: 'It becomes part of the record.',
    confirmLabel: 'Open',
  };
  function mount(actions: LifecycleAction[], settled?: () => Promise<unknown>) {
    const client = new QueryClient();
    client.setQueryData(
      ['incidents', 'detail', '1', 'nibrs'],
      emptyNibrs({
        administrative: { ...emptyNibrs().administrative, cargoTheft: false, usesCargoTheft: true },
        filledAnswers: { answers: [{ answer: '2A', entryId: null, kind: 'Usual' }] },
      }),
    );
    render(
      <QueryClientProvider client={client}>
        <LifecycleBar
          incident={{ id: '1', status: 'Draft' } as Incident}
          actions={actions}
          pending={false}
          save={vi.fn()}
          settled={settled}
          onEditingEnded={vi.fn()}
          onDone={vi.fn()}
          showReadiness={vi.fn()}
        />
      </QueryClientProvider>,
    );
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
