// The question before restricted access is given (R10): what the server says a change opens, in the Roles page's words; the
// change sent again confirmed, or not at all; any other refusal left to the screen.
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import { notConfirmed, openedBy, useConfirmedChange } from './ConfirmRestrictedAccessDialog';

const opens = [
  { permission: 'release.read', area: 'Records release', description: 'See release requests' },
  { permission: 'release.write', area: 'Records release', description: 'Work release requests' },
];
const refused = (over: object = {}) =>
  new ApiProblem(422, {
    title: 'Confirm restricted access',
    status: 422,
    code: 'confirmation-required',
    permissions: opens.map((o) => o.permission),
    opens,
    ...over,
  });

function Screen({ send }: { send: (confirm: boolean) => Promise<string> }) {
  const confirmed = useConfirmedChange();
  const [outcome, setOutcome] = useState('');
  const change = async () => {
    try {
      const result = await confirmed.run(send);
      setOutcome(result === notConfirmed ? 'not confirmed' : result);
    } catch (error) {
      setOutcome(error instanceof Error ? `threw ${error.message}` : 'threw');
    }
  };
  return (
    <>
      <button onClick={() => void change()}>Change</button>
      <output>{outcome}</output>
      {confirmed.dialog}
    </>
  );
}

async function start(send: (confirm: boolean) => Promise<string>) {
  const u = userEvent.setup();
  render(<Screen send={send} />);
  await u.click(screen.getByRole('button', { name: 'Change' }));
  return u;
}

describe('the restricted access question', () => {
  it('sends a change that opens nothing once, without asking', async () => {
    const send = vi.fn().mockResolvedValue('saved');
    await start(send);
    expect(await screen.findByText('saved')).toBeInTheDocument();
    expect(send.mock.calls).toEqual([[false]]);
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('lists what the change opens, with Cancel first and focused, and sends it again confirmed', async () => {
    const send = vi.fn().mockRejectedValueOnce(refused()).mockResolvedValue('saved');
    const u = await start(send);
    const ask = await screen.findByRole('alertdialog', { name: 'Give this access?' });
    expect(
      within(ask)
        .getAllByRole('listitem')
        .map((li) => li.textContent),
    ).toEqual(['Records release: See release requests', 'Records release: Work release requests']);
    expect(within(ask).getByRole('button', { name: 'Cancel' })).toHaveFocus();
    // Focus starts past the list, so a screen reader is told it with the title.
    expect(ask).toHaveAccessibleDescription(expect.stringContaining('Records release: See release requests'));
    expect((await axe(ask)).violations).toEqual([]);
    await u.click(within(ask).getByRole('button', { name: 'Give the access' }));
    expect(await screen.findByText('saved')).toBeInTheDocument();
    expect(send.mock.calls).toEqual([[false], [true]]);
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
  });

  it('says why restricted access is kept apart, in the server’s words', async () => {
    const reason = 'Opens records about children. (Family Code 58.008(b)(2))';
    const juvenile = { permission: 'restricted.juvenile', area: 'Restricted records', description: 'See juvenile records', reason };
    await start(vi.fn().mockRejectedValue(refused({ opens: [juvenile, { ...opens[0], reason: null }] })));
    const [first, second] = within(await screen.findByRole('alertdialog')).getAllByRole('listitem');
    expect(first).toHaveTextContent(`Restricted records: See juvenile records ${reason}`);
    expect(second).toHaveTextContent(/^Records release: See release requests$/);
  });

  it.each(['Cancel', 'Escape'])('sends nothing more after %s', async (way) => {
    const send = vi.fn().mockRejectedValue(refused());
    const u = await start(send);
    const ask = await screen.findByRole('alertdialog');
    if (way === 'Escape') await u.keyboard('{Escape}');
    else await u.click(within(ask).getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByText('not confirmed')).toBeInTheDocument();
    expect(send).toHaveBeenCalledTimes(1);
  });

  it('leaves every other refusal to the screen, before the question and after it', async () => {
    const other = new ApiProblem(409, { title: 'Changed meanwhile', status: 409, code: 'concurrency-conflict' });
    const send = vi.fn().mockRejectedValueOnce(refused()).mockRejectedValueOnce(other).mockRejectedValueOnce(other);
    const u = await start(send);
    await u.click(await screen.findByRole('button', { name: 'Give the access' }));
    expect(await screen.findByText(/^threw/)).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    await u.click(screen.getByRole('button', { name: 'Change' }));
    await waitFor(() => expect(send).toHaveBeenCalledTimes(3));
    expect(screen.queryByRole('alertdialog')).toBeNull();
  });

  it('names the permissions themselves where the refusal describes none', () => {
    expect(openedBy(refused({ opens: undefined }))?.map((o) => o.description)).toEqual(['release.read', 'release.write']);
    expect(openedBy(new Error('offline'))).toBeUndefined();
  });
});
