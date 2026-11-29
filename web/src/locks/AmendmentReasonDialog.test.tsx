import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../api/problems';
import { AmendmentReasonDialog, amendmentReasonMaxLength } from './AmendmentReasonDialog';

function renderDialog(onConfirm: (reason: string) => Promise<void>, onCancel = vi.fn()) {
  render(<AmendmentReasonDialog isOpen onCancel={onCancel} onConfirm={onConfirm} />);
  const dialog = screen.getByRole('dialog', { name: 'Change an approved report?' });
  const field = screen.getByRole('textbox', { name: /Why are you changing it/ });
  const send = () => userEvent.click(screen.getByRole('button', { name: 'Change the report' }));
  return { dialog, field, send, onCancel };
}

describe('AmendmentReasonDialog (1.1 PR 3)', () => {
  it('asks for the reason with the focus on its field, and sends it trimmed', async () => {
    const onConfirm = vi.fn(async () => undefined);
    const { dialog, field, send } = renderDialog(onConfirm);
    expect(field).toHaveFocus();
    expect(field).toHaveAttribute('maxlength', String(amendmentReasonMaxLength));
    expect((await axe(dialog)).violations).toEqual([]);

    await send();
    expect(onConfirm).not.toHaveBeenCalled();
    expect(screen.getByText('Say why you are changing this approved report.')).toBeInTheDocument();
    expect(field).toHaveFocus();

    await userEvent.type(field, '  Correct the time it occurred.  ');
    await send();
    expect(onConfirm).toHaveBeenCalledWith('Correct the time it occurred.');
  });

  it('says a refused reason on the field, and keeps the reason when the server gives no answer', async () => {
    const onConfirm = vi
      .fn<(reason: string) => Promise<void>>()
      .mockRejectedValueOnce(
        new ApiProblem(400, { code: 'validation', errors: { Reason: ['The reason is too long.'] } }),
      )
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(undefined);
    const { field, send } = renderDialog(onConfirm);
    await userEvent.type(field, 'Correct the address.');

    await send();
    expect(screen.getByText('The reason is too long.')).toBeInTheDocument();
    expect(field).toHaveFocus();

    // Offline: the dialog stays, with the reason, and says what failed.
    await send();
    expect(screen.getByText(/Could not start changing the report/)).toBeInTheDocument();
    expect(field).toHaveValue('Correct the address.');

    await send();
    expect(onConfirm).toHaveBeenCalledTimes(3);
  });

  it('cancels on Escape', async () => {
    const { onCancel } = renderDialog(vi.fn(async () => undefined));
    await userEvent.keyboard('{Escape}');
    expect(onCancel).toHaveBeenCalled();
  });
});
