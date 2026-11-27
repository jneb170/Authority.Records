// The record's lifecycle actions with the API replaced: the confirmation, the server's refusal, and a delete that
// leads to the list without reading the arrest again.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import { unlessDeleted, type Arrest } from './api';

const navigate = vi.fn().mockResolvedValue(undefined);
const sent: string[] = [];
let answer: unknown;

vi.mock('@tanstack/react-router', () => ({ useNavigate: () => navigate }));
vi.mock('./lifecycle', async (original) => ({
  ...(await original<typeof import('./lifecycle')>()),
  runArrestAction: (_id: string, which: string) => {
    sent.push(which);
    return answer instanceof Error ? Promise.reject(answer) : Promise.resolve();
  },
}));

const { ArrestActions } = await import('./ArrestActions');

const user = { userId: 'me', permissions: ['arrest.read', 'arrest.write', 'arrest.delete'] } as unknown as CurrentUser;
const arrest = (status: string, isFinalized = false) =>
  ({ id: 'a1', recordNumber: 30001, status, isFinalized }) as unknown as Arrest;

let client: QueryClient;
function mount(a: Arrest) {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const spy = vi.spyOn(client, 'invalidateQueries');
  const view = render(
    <QueryClientProvider client={client}>
      <ArrestActions arrest={a} user={user} editing={false} heldByOther={false} />
    </QueryClientProvider>,
  );
  return { ...view, spy };
}

describe('the arrest lifecycle actions on the record', () => {
  beforeEach(() => {
    sent.length = 0;
    answer = undefined;
    navigate.mockClear();
  });

  it('asks in the classic words, sends the action, reads the arrest again and says so; passes axe', async () => {
    const { container, spy } = mount(arrest('Draft'));
    await userEvent.click(screen.getByRole('button', { name: 'Open' }));
    expect(await screen.findByText('Its status changes from Draft to Open.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Open the arrest' }));
    expect(await screen.findByText('Arrest opened.')).toBeInTheDocument();
    expect(sent).toEqual(['open']);
    expect(spy).toHaveBeenCalledWith({ queryKey: ['arrests'] });
    expect(spy).toHaveBeenCalledWith({ queryKey: ['incidents'] });
    await waitFor(() => expect(document.getElementById('arrest-action-result')).toHaveFocus());
    expect((await axe(container)).violations).toEqual([]);
  });

  it("shows the server's refusal as it words it", async () => {
    answer = new ApiProblem(422, {
      status: 422,
      code: 'lifecycle.rules',
      title: 'Not yet',
      detail: 'Link at least one charge before closing.',
    });
    const { spy } = mount(arrest('Open'));
    await userEvent.click(screen.getByRole('button', { name: 'Close' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Close the arrest' }));
    expect(await screen.findByText(/Link at least one charge before closing\./)).toBeInTheDocument();
    // Read again, so the buttons and the lock banner follow the server after a refusal too.
    expect(spy).toHaveBeenCalledWith({ queryKey: ['arrests'] });
  });

  it('after a delete goes to the list with the arrest to undo, and never reads the arrest again', async () => {
    const { spy } = mount(arrest('Draft'));
    client.setQueryData(['arrests', 'detail', 'a1'], arrest('Draft'));
    client.setQueryData(['arrests', 'list', {}], { items: [] });
    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Delete', hidden: false }));
    await waitFor(() => expect(sent).toEqual(['delete']));
    expect(navigate).toHaveBeenCalledWith({
      to: '/arrests',
      search: {},
      state: { arrestDeleted: { id: 'a1', recordNumber: 30001 } },
    });
    expect(spy).not.toHaveBeenCalledWith({ queryKey: ['arrests'] });
    // The list is read afresh, so the deleted row is never shown there.
    expect(client.getQueryCache().findAll({ queryKey: ['arrests', 'list'] })).toHaveLength(0);
    // Marked before the navigation: every read of the arrest is off when a fetch is next decided.
    expect(unlessDeleted(client, 'a1')()).toBe(false);
    expect(unlessDeleted(client, 'other')()).toBe(true);
    // Its cached record goes, so Back to it is not a live Draft; the linked incidents are read again.
    expect(client.getQueryData(['arrests', 'detail', 'a1'])).toBeUndefined();
    expect(spy).toHaveBeenCalledWith({ queryKey: ['incidents'] });
  });

  it('leaves the reads on when the delete is refused', async () => {
    answer = new ApiProblem(409, { status: 409, code: 'lifecycle.rules', title: 'No', detail: 'Only a draft.' });
    mount(arrest('Draft'));
    await userEvent.click(screen.getByRole('button', { name: 'Delete' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Delete', hidden: false }));
    expect(await screen.findByText(/Only a draft\./)).toBeInTheDocument();
    expect(unlessDeleted(client, 'a1')()).toBe(true);
    expect(navigate).not.toHaveBeenCalled();
  });
});
