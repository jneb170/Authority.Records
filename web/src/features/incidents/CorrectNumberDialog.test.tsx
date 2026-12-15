import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import {
  CorrectNumberDialog,
  correctedNumberMaxLength,
  incidentNumberProblem,
  numberCorrectionReasonMaxLength,
} from './CorrectNumberDialog';

function renderDialog(onConfirm: (incidentNumber: string, reason: string) => Promise<void>, onCancel = vi.fn()) {
  render(<CorrectNumberDialog isOpen current="26-00I07" onCancel={onCancel} onConfirm={onConfirm} />);
  const dialog = screen.getByRole('dialog', { name: 'Correct the incident number' });
  const number = screen.getByRole('textbox', { name: /Corrected incident number/ });
  const reason = screen.getByRole('textbox', { name: /Why are you correcting it/ });
  const send = () => userEvent.click(screen.getByRole('button', { name: 'Correct number' }));
  return { dialog, number, reason, send, onCancel };
}

describe('CorrectNumberDialog (the owner ruling of 14 December 2026)', () => {
  it("holds the number to the server's rules, in its words", () => {
    expect(incidentNumberProblem(' 26-00107 ')).toBeUndefined();
    expect(incidentNumberProblem('')).toBe('Enter the corrected incident number.');
    expect(incidentNumberProblem('26 00107')).toMatch(/NIBRS error 115/);
    expect(incidentNumberProblem('26_00107')).toMatch(/NIBRS error 117/);
    expect(incidentNumberProblem('2'.repeat(correctedNumberMaxLength + 1))).toMatch(/longer than 12/);
  });

  it('asks for the number with the focus on it, checks both fields, and sends them in capitals and trimmed', async () => {
    const onConfirm = vi.fn(async () => undefined);
    const { dialog, number, reason, send } = renderDialog(onConfirm);
    expect(number).toHaveFocus();
    expect(number).toHaveAttribute('maxlength', String(correctedNumberMaxLength));
    expect(reason).toHaveAttribute('maxlength', String(numberCorrectionReasonMaxLength));
    expect(screen.getByText(/The report is now 26-00I07/)).toBeInTheDocument();
    expect((await axe(dialog)).violations).toEqual([]);

    await send();
    expect(onConfirm).not.toHaveBeenCalled();
    expect(screen.getByText('Enter the corrected incident number.')).toBeInTheDocument();
    expect(screen.getByText('Say why the incident number is being corrected.')).toBeInTheDocument();
    expect(number).toHaveFocus();

    await userEvent.type(number, '26-00i07');
    await userEvent.type(reason, 'Typed wrong.');
    await send();
    expect(onConfirm).not.toHaveBeenCalled();
    expect(screen.getByText("26-00I07 is already this report's incident number.")).toBeInTheDocument();

    await userEvent.clear(number);
    await userEvent.type(number, '26-00107');
    await userEvent.clear(reason);
    await userEvent.type(reason, '  The letter I was typed for the digit 1.  ');
    await send();
    expect(onConfirm).toHaveBeenCalledWith('26-00107', 'The letter I was typed for the digit 1.');
  });

  it("says the server's refusal on its field, and keeps what was typed when the refusal is not about a field", async () => {
    const onConfirm = vi
      .fn<(incidentNumber: string, reason: string) => Promise<void>>()
      .mockRejectedValueOnce(
        new ApiProblem(422, {
          code: 'incident.number.taken',
          detail: 'Another incident in your agency already has the number 26-00107.',
        }),
      )
      .mockRejectedValueOnce(
        new ApiProblem(400, { code: 'validation', errors: { Reason: ['The reason is too long.'] } }),
      )
      .mockRejectedValueOnce(new TypeError('Failed to fetch'))
      .mockResolvedValueOnce(undefined);
    const { number, reason, send } = renderDialog(onConfirm);
    await userEvent.type(number, '26-00107');
    await userEvent.type(reason, 'Typed wrong.');

    await send();
    expect(screen.getByText('Another incident in your agency already has the number 26-00107.')).toBeInTheDocument();
    expect(number).toHaveFocus();

    await send();
    expect(screen.getByText('The reason is too long.')).toBeInTheDocument();
    expect(reason).toHaveFocus();

    // Offline: the dialog stays, with what was typed, and says what failed.
    await send();
    expect(screen.getByText(/Could not correct the incident number/)).toBeInTheDocument();
    expect(number).toHaveValue('26-00107');
    expect(reason).toHaveValue('Typed wrong.');

    await send();
    expect(onConfirm).toHaveBeenCalledTimes(4);
  });

  it('cancels on Escape', async () => {
    const { onCancel } = renderDialog(vi.fn(async () => undefined));
    await userEvent.keyboard('{Escape}');
    expect(onCancel).toHaveBeenCalled();
  });
});
