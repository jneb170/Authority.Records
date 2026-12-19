import { useRef } from 'react';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { DateTimeField } from './DateTimeField';
import { CheckboxField, FileField, SelectField, TextField } from './fields';
import { SearchComboBox } from './SearchComboBox';
import { useFocusFirstInvalid } from './useFocusFirstInvalid';

const help = 'Its place in the list: lower numbers come first.';

describe('help from the (i) beside a label (InfoTip)', () => {
  it('is read with the field, shown on a press, and closed by Escape with the focus back on the (i)', async () => {
    const user = userEvent.setup();
    const { container } = render(<TextField label="Order" help={help} />);
    const box = screen.getByRole('textbox', { name: 'Order' });
    expect(box).toHaveAccessibleDescription(help);
    // The help is not on the page until asked for, beyond the hidden copy a screen reader reads with the field.
    expect(screen.queryByRole('dialog')).toBeNull();

    const tip = screen.getByRole('button', { name: 'Help' });
    expect(tip).toHaveAccessibleDescription('Order');
    expect((await axe(container)).violations).toEqual([]);

    await user.click(tip);
    expect(await screen.findByRole('dialog', { name: 'Help: Order' })).toHaveTextContent(help);
    await user.click(document.body);
    expect(screen.queryByRole('dialog')).toBeNull();

    tip.focus();
    await user.keyboard('{Enter}');
    const dialog = await screen.findByRole('dialog', { name: 'Help: Order' });
    expect(dialog).toHaveTextContent(help);
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('dialog')).toBeNull();
    await waitFor(() => expect(tip).toHaveFocus());
  });

  it('opens from the keyboard: Tab reaches the (i) after the label, then Enter', async () => {
    const user = userEvent.setup();
    render(
      <>
        <TextField label="Before" />
        <TextField label="Order" help={help} />
      </>,
    );
    await user.click(screen.getByRole('textbox', { name: 'Before' }));
    await user.tab();
    expect(screen.getByRole('button', { name: 'Help' })).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(await screen.findByRole('dialog', { name: 'Help: Order' })).toHaveTextContent(help);
  });

  it('keeps a visible description visible and adds the help after it for a screen reader', () => {
    render(<TextField label="Unit" description="Optional." help="A short code, unique in the agency." />);
    expect(screen.getByText('Optional.')).toBeVisible();
    expect(screen.getByRole('textbox', { name: 'Unit' })).toHaveAccessibleDescription(
      'Optional. A short code, unique in the agency.',
    );
  });

  it('leaves a field with no help as it was: no (i)', () => {
    render(<TextField label="Name" description="Up to 50 characters." />);
    expect(screen.queryByRole('button', { name: 'Help' })).toBeNull();
    expect(screen.getByRole('textbox', { name: 'Name' })).toHaveAccessibleDescription('Up to 50 characters.');
  });

  it('in a select, opens the help and not the list, and the select still opens its list', async () => {
    const user = userEvent.setup();
    render(
      <SelectField
        label="Kind"
        help="A division groups the units beneath it."
        options={[
          { id: 'unit', label: 'Unit' },
          { id: 'division', label: 'Division' },
        ]}
        placeholder="Choose a kind"
      />,
    );
    const trigger = screen.getByRole('button', { name: /Choose a kind/ });
    expect(trigger).toHaveAccessibleDescription('A division groups the units beneath it.');
    await user.click(screen.getByRole('button', { name: 'Help' }));
    expect(await screen.findByRole('dialog', { name: 'Help: Kind' })).toBeInTheDocument();
    expect(screen.queryByRole('listbox')).toBeNull();
    await user.keyboard('{Escape}');
    await user.click(trigger);
    expect(await screen.findByRole('listbox')).toBeInTheDocument();
  });

  it('in a search box, opens the help and not the list', async () => {
    const user = userEvent.setup();
    render(
      <SearchComboBox<string>
        label="Owner"
        help="A person or a business in the name index."
        inputValue=""
        onInputChange={() => undefined}
        items={[]}
        getKey={(s) => s}
        textValue={(s) => s}
        renderItem={(s) => s}
        onChoose={() => undefined}
      />,
    );
    expect(screen.getByRole('combobox', { name: 'Owner' })).toHaveAccessibleDescription(
      'A person or a business in the name index.',
    );
    await user.click(screen.getByRole('button', { name: 'Help' }));
    expect(await screen.findByRole('dialog', { name: 'Help: Owner' })).toBeInTheDocument();
    expect(screen.queryByRole('listbox')).toBeNull();
  });

  it('on a checkbox, a date and time and a file, is read with the control', () => {
    render(
      <>
        <CheckboxField label="Zero report" help="Only for a month with nothing to report." />
        <DateTimeField
          label="Taken"
          help="When the photo was taken."
          value=""
          onChange={() => undefined}
          timeZone="UTC"
        />
        <FileField label="Photo" help="The clearest one." file={undefined} onChange={() => undefined} />
      </>,
    );
    expect(screen.getByRole('checkbox', { name: 'Zero report' })).toHaveAccessibleDescription(
      'Only for a month with nothing to report.',
    );
    expect(screen.getByRole('textbox', { name: 'Taken, time' })).toHaveAccessibleDescription(
      /When the photo was taken\./,
    );
    expect(screen.getByRole('button', { name: /Choose a file/ })).toHaveAccessibleDescription(/The clearest one\./);
    expect(screen.getAllByRole('button', { name: 'Help' })).toHaveLength(3);
  });

  it('is never the field an invalid form focuses, though it comes before the control', async () => {
    function Refused() {
      const form = useRef<HTMLFormElement>(null);
      const focusFirstInvalid = useFocusFirstInvalid(form);
      return (
        <form ref={form}>
          <SelectField
            label="Kind"
            help="A division groups the units beneath it."
            error="Choose a kind."
            options={[{ id: 'unit', label: 'Unit' }]}
            placeholder="Choose a kind"
          />
          <button type="button" onClick={focusFirstInvalid}>
            Save
          </button>
        </form>
      );
    }
    render(<Refused />);
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(screen.getByRole('button', { name: /Choose a kind/ })).toHaveFocus();
    expect(within(document.body).getByRole('button', { name: 'Help' })).not.toHaveFocus();
  });
});
