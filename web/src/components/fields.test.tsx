import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { CheckboxField, SelectField, TextField } from './fields';
import { shownMatches } from './optionFilter';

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

// Spec 1.23, D11: what a field holds reaches the input, so the on-screen keyboard fits it; a browser never offers the
// officer's own details unless the field asks.
describe('TextField keyboard attributes', () => {
  it('turns autocomplete off unless the field names a token', () => {
    render(
      <>
        <TextField label="Suspect's street" />
        <TextField label="Password" type="password" autoComplete="current-password" />
        <TextField label="Narrative" multiline />
      </>,
    );
    expect(screen.getByRole('textbox', { name: "Suspect's street" })).toHaveAttribute('autocomplete', 'off');
    expect(screen.getByLabelText('Password')).toHaveAttribute('autocomplete', 'current-password');
    expect(screen.getByRole('textbox', { name: 'Narrative' })).toHaveAttribute('autocomplete', 'off');
  });

  it('passes the kind of a number, a phone number, a plate and a name to the input', () => {
    render(
      <>
        <TextField label="ZIP" inputMode="numeric" enterKeyHint="next" />
        <TextField label="Phone" type="tel" />
        <TextField label="Plate" autoCapitalize="characters" spellCheck={false} />
        <TextField label="Last name" autoCapitalize="words" spellCheck={false} />
        <TextField label="Remarks" />
      </>,
    );
    const zip = screen.getByRole('textbox', { name: 'ZIP' });
    expect(zip).toHaveAttribute('inputmode', 'numeric');
    expect(zip).toHaveAttribute('enterkeyhint', 'next');
    expect(screen.getByRole('textbox', { name: 'Phone' })).toHaveAttribute('type', 'tel');
    const plate = screen.getByRole('textbox', { name: 'Plate' });
    expect(plate).toHaveAttribute('autocapitalize', 'characters');
    expect(plate).toHaveAttribute('spellcheck', 'false');
    expect(screen.getByRole('textbox', { name: 'Last name' })).toHaveAttribute('autocapitalize', 'words');
    // Safari has no other word for "do not correct what is typed"; prose keeps the browser's own.
    expect(plate).toHaveAttribute('autocorrect', 'off');
    expect(screen.getByRole('textbox', { name: 'Last name' })).toHaveAttribute('autocorrect', 'off');
    expect(screen.getByRole('textbox', { name: 'Remarks' })).not.toHaveAttribute('autocorrect');
  });

  it('passes the attributes to a text area too', () => {
    render(<TextField label="Description" multiline enterKeyHint="done" autoCapitalize="sentences" />);
    const area = screen.getByRole('textbox', { name: 'Description' });
    expect(area.tagName).toBe('TEXTAREA');
    expect(area).toHaveAttribute('enterkeyhint', 'done');
    expect(area).toHaveAttribute('autocapitalize', 'sentences');
  });

  it('leaves the keyboard to the browser when the field says nothing', () => {
    render(<TextField label="Notes" />);
    const notes = screen.getByRole('textbox', { name: 'Notes' });
    for (const a of ['inputmode', 'enterkeyhint', 'autocapitalize', 'spellcheck']) expect(notes).not.toHaveAttribute(a);
  });
});

// The NCIC vehicle make table has about 10,000 codes with names up to 200 characters. Rendered as a plain select the
// list took seconds to open; past longListSize the field filters as you type and renders only the best matches.
describe('SelectField with a very long list', () => {
  const makes = [
    { id: '', label: 'Not set' },
    ...Array.from({ length: 3000 }, (_, i) => ({ id: `M${i}`, label: `M${i} · MAKER ${i} TRAILER AND COACH CO` })),
    { id: 'FORD', label: 'FORD · FORD' },
    { id: 'MBH', label: 'MBH · MOBILE HOMES BY FORD-STYLE' },
  ];

  function Harness({ onChange }: { onChange?: (key: string) => void }) {
    const [key, setKey] = useState('');
    return (
      <>
        <SelectField
          label="Make"
          options={makes}
          selectedKey={key}
          onSelectionChange={(k) => {
            setKey(k);
            onChange?.(k);
          }}
        />
        <button type="button">After</button>
      </>
    );
  }

  it('lists only the best matches for what is typed and chooses one', async () => {
    const chosen = vi.fn();
    render(<Harness onChange={chosen} />);
    const user = userEvent.setup();
    const box = screen.getByRole('combobox', { name: 'Make' });
    await user.click(box);
    await user.keyboard('ford');
    const list = await screen.findByRole('listbox');
    expect(
      within(list)
        .getAllByRole('option')
        .map((o) => o.textContent),
    ).toEqual(['Not set', 'FORD · FORD', 'MBH · MOBILE HOMES BY FORD-STYLE']);
    await user.click(within(list).getByRole('option', { name: 'FORD · FORD' }));
    expect(chosen).toHaveBeenLastCalledWith('FORD');
    expect(box).toHaveValue('FORD · FORD');

    // The name React Aria writes into the box on a choice is not typed text: a click selects it, typing replaces it.
    await user.click(box);
    await user.keyboard('mobile');
    expect(box).toHaveValue('mobile');
  });

  it('says that its list closed when a choice is made or put aside, not when the box is left', async () => {
    const closed = vi.fn();
    const Unset = () => {
      const [key, setKey] = useState<string | null>(null);
      return (
        <>
          <SelectField label="Make" options={makes} selectedKey={key} onSelectionChange={setKey} onClose={closed} />
          <button type="button">After</button>
        </>
      );
    };
    render(<Unset />);
    const user = userEvent.setup();
    const box = screen.getByRole('combobox', { name: 'Make' });
    // None chosen by the screen is none shown.
    expect(box).toHaveValue('');
    await user.click(box);
    await user.keyboard('ford');
    await user.click(await screen.findByRole('option', { name: 'FORD · FORD' }));
    expect(box).toHaveValue('FORD · FORD');
    expect(closed).toHaveBeenCalledTimes(1);
    // The choice it had, chosen again.
    await user.click(screen.getByRole('button', { name: /Show choices/ }));
    await user.click(await screen.findByRole('option', { name: 'FORD · FORD' }));
    expect(closed).toHaveBeenCalledTimes(2);
    await user.keyboard('mobile');
    await screen.findByRole('listbox');
    await user.tab();
    expect(screen.queryByRole('listbox')).not.toBeInTheDocument();
    expect(closed).toHaveBeenCalledTimes(2);
    // A Tab long past does not count against a choice made with the mouse.
    await user.click(screen.getByRole('button', { name: /Show choices/ }));
    await user.click(await screen.findByRole('option', { name: 'FORD · FORD' }));
    expect(closed).toHaveBeenCalledTimes(3);
  });

  it('opens from the chevron with the first matches and says how many there are', async () => {
    render(<Harness />);
    await userEvent.click(screen.getByRole('button', { name: /Show choices/ }));
    const list = await screen.findByRole('listbox');
    const options = within(list).getAllByRole('option');
    expect(options[0]).toHaveTextContent('Not set');
    expect(options).toHaveLength(1 + shownMatches + 1);
    expect(options.at(-1)).toHaveTextContent(`${shownMatches} of 3,002 shown`);
    expect(options.at(-1)).toHaveAttribute('aria-disabled', 'true');
  });

  it('chooses a code typed in full when the box is left, and drops other text', async () => {
    const chosen = vi.fn();
    render(<Harness onChange={chosen} />);
    const user = userEvent.setup();
    const box = screen.getByRole('combobox', { name: 'Make' });
    await user.click(box);
    await user.keyboard('mbh');
    await user.tab();
    expect(chosen).toHaveBeenLastCalledWith('MBH');
    expect(box).toHaveValue('MBH · MOBILE HOMES BY FORD-STYLE');

    await user.click(box);
    await user.keyboard('nothing like it');
    await user.tab();
    expect(chosen).toHaveBeenCalledTimes(1);
    expect(box).toHaveValue('MBH · MOBILE HOMES BY FORD-STYLE');
  });

  it.each([
    ['after', '{End}'],
    ['inside', '{Home}{ArrowRight}{ArrowRight}'],
  ])('starts a new search when typing %s the choice shown in the box', async (_, keys) => {
    render(<Harness />);
    const user = userEvent.setup();
    const box = screen.getByRole('combobox', { name: 'Make' });
    await user.click(box);
    await user.keyboard('{Escape}');
    await user.keyboard(`${keys}ford`);
    const list = await screen.findByRole('listbox');
    expect(box).toHaveValue('ford');
    expect(within(list).getByRole('option', { name: 'FORD · FORD' })).toBeInTheDocument();
  });

  it('chooses a code typed in full on Enter', async () => {
    const chosen = vi.fn();
    render(<Harness onChange={chosen} />);
    const user = userEvent.setup();
    const box = screen.getByRole('combobox', { name: 'Make' });
    await user.click(box);
    await user.keyboard('ford{Enter}');
    expect(chosen).toHaveBeenLastCalledWith('FORD');
    expect(box).toHaveValue('FORD · FORD');
  });

  it('keeps the option highlighted with the arrow keys over a code typed in full', async () => {
    const chosen = vi.fn();
    render(<Harness onChange={chosen} />);
    const user = userEvent.setup();
    const box = screen.getByRole('combobox', { name: 'Make' });
    await user.click(box);
    await user.keyboard('ford');
    await screen.findByRole('listbox');
    // Not set, FORD, then MBH: the third option down.
    await user.keyboard('{ArrowDown}{ArrowDown}{ArrowDown}');
    expect(box.getAttribute('aria-activedescendant')).toBeTruthy();
    await user.tab();
    expect(chosen).toHaveBeenLastCalledWith('MBH');
    expect(chosen).toHaveBeenCalledTimes(1);
    expect(box).toHaveValue('MBH · MOBILE HOMES BY FORD-STYLE');
  });

  it('shows a saved code that is not in the list as it is', () => {
    render(<SelectField label="Make" options={makes} selectedKey="GONE" />);
    expect(screen.getByRole('combobox', { name: 'Make' })).toHaveValue('GONE');
  });

  it('can be cleared with Not set', async () => {
    const chosen = vi.fn();
    render(<Harness onChange={chosen} />);
    const user = userEvent.setup();
    const box = screen.getByRole('combobox', { name: 'Make' });
    await user.click(box);
    await user.keyboard('ford');
    await user.click(await screen.findByRole('option', { name: 'FORD · FORD' }));
    await user.click(box);
    await user.keyboard('xx');
    await user.click(await screen.findByRole('option', { name: 'Not set' }));
    expect(chosen).toHaveBeenLastCalledWith('');
    expect(box).toHaveValue('Not set');
  });
});
