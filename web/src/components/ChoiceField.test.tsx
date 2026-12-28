import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ChoiceField, yesNo, yesNoText, yesNoValue } from './ChoiceField';

function Question({ error, isRequired }: { error?: string; isRequired?: boolean }) {
  const [value, setValue] = useState('');
  return (
    <ChoiceField
      id="q"
      label="Was a search made?"
      options={yesNo}
      value={value}
      onChange={setValue}
      description="Of the vehicle or a person."
      error={error}
      isRequired={isRequired ?? false}
    />
  );
}

it('is a labelled group with nothing chosen until it is answered, by pointer or by key', async () => {
  render(<Question />);
  const group = screen.getByRole('radiogroup', { name: 'Was a search made?' });
  expect(group).toHaveAccessibleDescription('Of the vehicle or a person.');
  expect(screen.getAllByRole('radio').some((r) => (r as HTMLInputElement).checked)).toBe(false);
  await userEvent.click(screen.getByText('No'));
  expect(screen.getByRole('radio', { name: 'No' })).toBeChecked();
  await userEvent.keyboard('{ArrowUp}');
  expect(screen.getByRole('radio', { name: 'Yes' })).toBeChecked();
});

it('takes the focus of a link to its id to the answer chosen, or to the first', async () => {
  render(<Question error="Answer the question." />);
  document.getElementById('q')?.focus();
  expect(screen.getByRole('radio', { name: 'Yes' })).toHaveFocus();
  await userEvent.click(screen.getByText('No'));
  (document.activeElement as HTMLElement).blur();
  document.getElementById('q')?.focus();
  expect(screen.getByRole('radio', { name: 'No' })).toHaveFocus();
});

it('says its error, and that it is required', () => {
  render(<Question error="Answer the question." isRequired />);
  const group = screen.getByRole('radiogroup');
  expect(group).toBeInvalid();
  expect(group).toBeRequired();
  expect(group).toHaveAccessibleDescription('Of the vehicle or a person. Answer the question.');
});

it('reads and writes a yes or no, and tells no from no answer', () => {
  expect([true, false, null, undefined].map(yesNoText)).toEqual(['yes', 'no', '', '']);
  expect(['yes', 'no', ''].map(yesNoValue)).toEqual([true, false, null]);
});

it('chooses no answer by an arrow key pressed on its help', async () => {
  const chosen = vi.fn();
  render(<ChoiceField label="Was a search made?" options={yesNo} value="" onChange={chosen} help="Of the vehicle." />);
  await userEvent.tab();
  expect(screen.getByRole('button', { name: 'Help' })).toHaveFocus();
  await userEvent.keyboard('{ArrowDown}{ArrowRight}');
  expect(chosen).not.toHaveBeenCalled();
  await userEvent.keyboard('{Enter}');
  expect(await screen.findByRole('dialog', { name: 'Help: Was a search made?' })).toBeInTheDocument();
  await userEvent.keyboard('{Escape}{ArrowDown}');
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  expect(chosen).not.toHaveBeenCalled();
});

it('gives an answer its own description, and sends the answer chosen with the form it is in', async () => {
  const { container } = render(
    <form>
      <ChoiceField
        label="Role"
        name="DemoRole"
        options={[
          { id: 'patrol', label: 'Patrol officer', description: 'Writes reports.' },
          { id: 'records', label: 'Records clerk' },
        ]}
        value="patrol"
        onChange={() => {}}
      />
    </form>,
  );
  expect(screen.getByRole('radio', { name: 'Patrol officer' })).toHaveAccessibleDescription('Writes reports.');
  expect(screen.getByRole('radio', { name: 'Records clerk' })).not.toHaveAccessibleDescription();
  expect(Object.fromEntries(new FormData(container.querySelector('form') as HTMLFormElement))).toEqual({
    DemoRole: 'patrol',
  });
});
