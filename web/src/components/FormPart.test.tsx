// One part of a record's form that opens where it is read (roadmap 4.13, D6): what opens it, what holds it open, where the
// focus goes, and that what is typed in it is kept and sent whatever else is open.
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { useEffect, useState } from 'react';
import { useForm } from 'react-hook-form';
import { vi } from 'vitest';
import { goToSection } from '../layout/screenSections';
import { doubleClickWait, FormPart, longPress } from './FormPart';
import { FormTextField } from './form';
import { useFormParts } from './useFormParts';

interface Values {
  plate: string;
  color: string;
  notes: string;
}
const record: Values = { plate: 'TX-1', color: 'Red', notes: '' };
const sent = vi.fn();
let api: { setEditing: (now: boolean) => void; refuse: (field: keyof Values) => void; release: () => void };

/** A record with two parts of one form, and a third the agency requires (`asks`). */
function Screen({
  asks = false,
  mayChangeNotes = true,
  all = false,
}: {
  asks?: boolean;
  mayChangeNotes?: boolean;
  all?: boolean;
}) {
  const [editing, setEditing] = useState(false);
  const form = useForm<Values>({ defaultValues: record });
  const { dirtyFields, errors } = form.formState;
  const facts = (...fields: (keyof Values)[]) => ({
    unsaved: fields.some((f) => dirtyFields[f] === true),
    hasError: fields.some((f) => errors[f] !== undefined),
  });
  const parts = useFormParts(
    {
      vehicle: { ...facts('plate', 'color'), asks: false },
      notes: { ...facts('notes'), asks },
    },
    editing,
    { on: all },
  );
  useEffect(() => {
    api = {
      setEditing,
      refuse: (field) => form.setError(field, { type: 'server', message: 'No.' }),
      release: () => {
        form.reset(record);
        setEditing(false);
      },
    };
  }, [form]);
  const submit = form.handleSubmit((values) => sent(values));
  const text = (name: keyof Values, label: string) => (
    <FormTextField formId="t" control={form.control} name={name} label={label} isReadOnly={!editing} />
  );
  return (
    <main>
      <h1 data-page-heading="" tabIndex={-1}>
        Record
      </h1>
      <FormPart
        headingId="sec-vehicle"
        title="Vehicle"
        part={parts.of('vehicle')}
        anchors={['vehicle-plate']}
        text={
          <>
            <p id="vehicle-plate">Plate TX-1</p>
            <p data-edit="t-color">Red</p>
            <a href="#elsewhere">Its history</a>
          </>
        }
        always={<p>Checked on patrol.</p>}
        onSubmit={(e) => void submit(e)}
      >
        {() => (
          <>
            {text('plate', 'Plate')}
            {text('color', 'Colour')}
          </>
        )}
      </FormPart>
      <FormPart
        headingId="sec-notes"
        title="Notes"
        level={3}
        part={parts.of('notes')}
        canChange={mayChangeNotes}
        text={<p>No notes yet.</p>}
        onSubmit={(e) => void submit(e)}
      >
        {() => text('notes', 'Your notes')}
      </FormPart>
    </main>
  );
}

const edit = () => act(() => api.setEditing(true));
const part = (name: string) => within(screen.getByRole('region', { name }));
const change = (name: string) => screen.getByRole('button', { name: `Change ${name}` });
const settle = () => act(() => new Promise((done) => setTimeout(done, 60)));

beforeEach(() => sent.mockReset());

describe('a part of a record’s form', () => {
  it('is its text while the record is read, with no button and no field, and passes axe in both looks', async () => {
    const user = userEvent.setup();
    const { container } = render(<Screen />);
    expect(part('Vehicle').getByText('Plate TX-1')).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    edit();
    // Being edited changes nothing but that each part offers to be changed.
    expect(part('Vehicle').getByText('Plate TX-1')).toBeInTheDocument();
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    await user.click(change('Vehicle'));
    expect((await axe(container)).violations).toEqual([]);
  });

  it('opens alone to its fields, with the focus in the first, and closes again with the focus on its button', async () => {
    const user = userEvent.setup();
    render(<Screen />);
    edit();
    expect(change('Vehicle')).toHaveAttribute('aria-expanded', 'false');
    await user.click(change('Vehicle'));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Plate' })).toHaveFocus());
    expect(screen.queryByText('Plate TX-1')).not.toBeInTheDocument();
    expect(screen.getByText('Checked on patrol.')).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Your notes' })).not.toBeInTheDocument();
    const close = screen.getByRole('button', { name: 'Close Vehicle' });
    expect(close).toHaveAttribute('aria-expanded', 'true');
    await user.click(close);
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    expect(change('Vehicle')).toHaveFocus();
  });

  it('is held open by a typed value, says so, and may be closed once the value is put back', async () => {
    const user = userEvent.setup();
    render(<Screen />);
    edit();
    await user.click(change('Vehicle'));
    await user.type(screen.getByRole('textbox', { name: 'Plate' }), '2');
    expect(part('Vehicle').getByText('Not saved')).toBeInTheDocument();
    expect(part('Vehicle').queryByRole('button')).not.toBeInTheDocument();
    await user.keyboard('{Backspace}');
    // Nothing goes from under whoever is typing: the field stays, and Close is offered again.
    expect(screen.getByRole('textbox', { name: 'Plate' })).toHaveFocus();
    expect(part('Vehicle').queryByText('Not saved')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Close Vehicle' })).toBeInTheDocument();
  });

  it('sends every value, of the parts that are open, closed and never opened', async () => {
    const user = userEvent.setup();
    render(<Screen />);
    edit();
    await user.click(change('Vehicle'));
    await user.type(screen.getByRole('textbox', { name: 'Plate' }), '2');
    await user.click(change('Notes'));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Your notes' })).toHaveFocus());
    await user.click(screen.getByRole('button', { name: 'Close Notes' }));
    // Enter in a field saves, as in one form.
    await user.type(screen.getByRole('textbox', { name: 'Colour' }), '{Enter}');
    await waitFor(() => expect(sent).toHaveBeenCalledWith({ plate: 'TX-12', color: 'Red', notes: '' }));
  });

  it('is opened by an error in one of its fields, and stays when the error goes', async () => {
    const user = userEvent.setup();
    render(<Screen />);
    edit();
    act(() => api.refuse('color'));
    const colour = screen.getByRole('textbox', { name: 'Colour' });
    expect(colour).toHaveAccessibleDescription(/No\./);
    expect(part('Vehicle').queryByRole('button')).not.toBeInTheDocument();
    await user.type(colour, 'X{Backspace}');
    expect(colour).toBeInTheDocument();
  });

  it('opens by itself once where it is asked for, and stays closed when it is closed', async () => {
    const user = userEvent.setup();
    render(<Screen asks />);
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    edit();
    expect(screen.getByRole('textbox', { name: 'Your notes' })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Plate' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Close Notes' }));
    await user.click(change('Vehicle'));
    expect(screen.queryByRole('textbox', { name: 'Your notes' })).not.toBeInTheDocument();
    // In the next edit it is asked for again.
    act(() => api.release());
    edit();
    expect(screen.getByRole('textbox', { name: 'Your notes' })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Plate' })).not.toBeInTheDocument();
  });

  it('opens when somebody goes to it, or to what its text names, and only while the record is edited', async () => {
    render(<Screen />);
    act(() => goToSection('sec-vehicle'));
    await settle();
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    edit();
    act(() => goToSection('sec-vehicle'));
    await screen.findByRole('textbox', { name: 'Plate' });
    expect(screen.getByRole('heading', { name: 'Vehicle' })).toHaveFocus();
  });

  it('keeps what was typed, readable, when the lock is lost, and is as it was when it is taken again', async () => {
    const user = userEvent.setup();
    render(<Screen />);
    edit();
    await user.click(change('Notes'));
    await user.click(change('Vehicle'));
    const plate = screen.getByRole('textbox', { name: 'Plate' });
    await user.type(plate, '2');
    act(() => api.setEditing(false));
    expect(plate).toHaveValue('TX-12');
    expect(plate).toHaveAttribute('readonly');
    // A part with nothing typed is text again, never a read-only field.
    expect(screen.queryByRole('textbox', { name: 'Your notes' })).not.toBeInTheDocument();
    edit();
    expect(screen.getByRole('textbox', { name: 'Plate' })).toBe(plate);
    expect(plate).toHaveValue('TX-12');
    expect(screen.getByRole('textbox', { name: 'Your notes' })).toBeInTheDocument();
  });

  it.each([
    ['a field', () => screen.getByRole('textbox', { name: 'Plate' })],
    ['its button', () => screen.getByRole('button', { name: 'Close Vehicle' })],
  ])('takes the focus to its heading when the edit ends with the focus on %s', async (_, focused) => {
    const user = userEvent.setup();
    render(<Screen />);
    edit();
    await user.click(change('Vehicle'));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Plate' })).toHaveFocus());
    act(() => focused().focus());
    act(() => api.release());
    expect(screen.getByRole('heading', { name: 'Vehicle' })).toHaveFocus();
  });

  it('opens where it is clicked, at the field of the value clicked, and only while the record is edited', async () => {
    const user = userEvent.setup();
    render(<Screen />);
    await user.click(screen.getByText('Red'));
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    edit();
    await user.click(screen.getByText('Red'));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Colour' })).toHaveFocus());
  });

  it('opens at its first field where no value was clicked', async () => {
    const user = userEvent.setup();
    render(<Screen />);
    edit();
    await user.click(screen.getByRole('heading', { name: 'Vehicle' }));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Plate' })).toHaveFocus());
  });

  it('stays closed for a link in it, and for text selected to be copied', async () => {
    const user = userEvent.setup();
    render(<Screen />);
    edit();
    await user.click(screen.getByRole('link', { name: 'Its history' }));
    const red = screen.getByText('Red');
    window.getSelection()?.selectAllChildren(red);
    fireEvent.click(red);
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    window.getSelection()?.removeAllRanges();
  });

  it('waits for a mouse’s second click, so a double click selects a word and opens nothing', () => {
    vi.useFakeTimers();
    try {
      render(<Screen />);
      edit();
      const red = screen.getByText('Red');
      // The press says it was a mouse; the click after it does not, as in some browsers.
      const press = (detail: number) => {
        const down = new MouseEvent('pointerdown', { bubbles: true });
        Object.defineProperty(down, 'pointerType', { value: 'mouse' });
        fireEvent(red, down);
        fireEvent(red, new MouseEvent('click', { bubbles: true, detail }));
      };
      press(1);
      press(2);
      act(() => vi.advanceTimersByTime(doubleClickWait * 2));
      expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
      // A press elsewhere in that time: the work went on, and nothing opens under it.
      press(1);
      fireEvent.pointerDown(screen.getByRole('heading', { name: 'Record' }));
      act(() => vi.advanceTimersByTime(doubleClickWait * 2));
      expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
      press(1);
      expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
      act(() => vi.advanceTimersByTime(doubleClickWait));
      expect(screen.getByRole('textbox', { name: 'Colour' })).toHaveFocus();
    } finally {
      vi.useRealTimers();
    }
  });

  it('has every part open with "Open all", closes one by one, and going back keeps what is not saved', async () => {
    const user = userEvent.setup();
    const { rerender } = render(<Screen all />);
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    edit();
    expect(screen.getAllByRole('textbox')).toHaveLength(3);
    await user.click(screen.getByRole('button', { name: 'Close Notes' }));
    expect(screen.queryByRole('textbox', { name: 'Your notes' })).not.toBeInTheDocument();
    rerender(<Screen />);
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    rerender(<Screen all />);
    await user.type(screen.getByRole('textbox', { name: 'Plate' }), '2');
    rerender(<Screen />);
    expect(screen.getByRole('textbox', { name: 'Plate' })).toHaveValue('TX-12');
    expect(screen.queryByRole('textbox', { name: 'Your notes' })).not.toBeInTheDocument();
    // Put back as it was, the field does not go from under whoever is typing.
    await user.type(screen.getByRole('textbox', { name: 'Plate' }), '{Backspace}');
    expect(screen.getByRole('textbox', { name: 'Plate' })).toBeInTheDocument();
  });

  it('takes a press held to select text for no tap', () => {
    render(<Screen />);
    edit();
    const red = screen.getByText('Red');
    const at = (type: string, timeStamp: number) => {
      const event = new MouseEvent(type, { bubbles: true, detail: 1 });
      Object.defineProperty(event, 'timeStamp', { value: timeStamp });
      fireEvent(red, event);
    };
    at('pointerdown', 1000);
    at('click', 1000 + longPress);
    expect(screen.queryByRole('textbox')).not.toBeInTheDocument();
    at('pointerdown', 3000);
    at('click', 3080);
    expect(screen.getByRole('textbox', { name: 'Colour' })).toHaveFocus();
  });

  it('offers no change to somebody who may not make one', () => {
    render(<Screen mayChangeNotes={false} />);
    edit();
    expect(part('Notes').queryByRole('button')).not.toBeInTheDocument();
    expect(change('Vehicle')).toBeInTheDocument();
  });
});
