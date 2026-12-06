import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { CheckboxField, SelectField } from './fields';

// A list longer than the room beside its field. React Aria caps the popover's height at that room; the popover must
// then scroll inside it, or the options spill over the field and the release of the click that opened the list picks
// whatever lies under the pointer. jsdom lays nothing out, so the e2e test "a list too tall for a short window"
// (e2e/incidents.spec.ts) checks the painting; this pins the parts jsdom can see.
const options = Array.from({ length: 40 }, (_, i) => ({ id: `c${i}`, label: `Condition ${i + 1}` }));

describe('SelectField with a long list', () => {
  it('scrolls inside its popover', async () => {
    render(<SelectField label="Condition" options={options} placeholder="Choose a condition" />);
    await userEvent.click(screen.getByRole('button', { name: /Choose a condition/ }));
    const list = await screen.findByRole('listbox');
    const popover = list.closest('[data-trigger="Select"]');
    if (!popover) throw new Error('The list is not in a popover.');
    expect(getComputedStyle(popover).overflowY).toBe('auto');
    expect(within(list).getAllByRole('option')).toHaveLength(40);
  });

  // Not a guard on the overflow (jsdom puts no option under the pointer); it pins that opening chooses nothing.
  it('opens on a click without choosing an option', async () => {
    const chosen = vi.fn();
    render(
      <SelectField label="Condition" options={options} placeholder="Choose a condition" onSelectionChange={chosen} />,
    );
    const trigger = screen.getByRole('button', { name: /Choose a condition/ });
    const user = userEvent.setup({ delay: null });
    await user.pointer({ keys: '[MouseLeft>]', target: trigger });
    await new Promise((r) => setTimeout(r, 120));
    await user.pointer({ keys: '[/MouseLeft]', target: trigger });
    expect(await screen.findByRole('listbox')).toBeInTheDocument();
    expect(chosen).not.toHaveBeenCalled();
    expect(trigger).toHaveTextContent('Choose a condition');
  });
});

describe('CheckboxField descriptions', () => {
  it('announces its error as the description of the box and marks it invalid', () => {
    render(<CheckboxField label="Commercial vehicle" error="Tick it." />);
    const box = screen.getByRole('checkbox', { name: 'Commercial vehicle' });
    expect(box).toHaveAccessibleDescription('Tick it.');
    expect(box).toBeInvalid();
  });

  it('announces a hint and an error together', () => {
    render(<CheckboxField label="Certify" description="Read the text first." error="Required." />);
    expect(screen.getByRole('checkbox', { name: 'Certify' })).toHaveAccessibleDescription(
      'Read the text first. Required.',
    );
  });

  it('drops the description once the error clears', () => {
    const { rerender } = render(<CheckboxField label="Certify" error="Required." />);
    rerender(<CheckboxField label="Certify" />);
    expect(screen.getByRole('checkbox', { name: 'Certify' })).not.toHaveAttribute('aria-describedby');
  });

  it('has no aria-describedby when there is nothing to describe', () => {
    render(<CheckboxField label="Commercial vehicle" />);
    const box = screen.getByRole('checkbox', { name: 'Commercial vehicle' });
    expect(box).not.toHaveAttribute('aria-describedby');
    expect(box).not.toBeInvalid();
  });
});
