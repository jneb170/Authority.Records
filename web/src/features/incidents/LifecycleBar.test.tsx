// Closing the report ends the edit, so it waits while a part that is saved by itself holds input (Documents/specs/family-violence.md, PR 2).
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { Incident } from './api';
import { LifecycleBar } from './LifecycleBar';
import type { LifecycleAction } from './lifecycle';

vi.mock('../../components/useUnsavedGuard', () => ({ useReportUnsaved: () => undefined }));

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
