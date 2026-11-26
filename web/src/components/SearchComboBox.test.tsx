import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { SearchComboBox } from './SearchComboBox';

const places = [
  { id: '1', name: '1200 Main St' },
  { id: '2', name: '1300 Main St' },
];

function Picker({ onChoose, onAction }: { onChoose: (id: string) => void; onAction?: () => void }) {
  const [text, setText] = useState('');
  return (
    <SearchComboBox
      label="Location"
      description="Type part of the address."
      inputValue={text}
      onInputChange={setText}
      items={text.length >= 2 ? places : []}
      getKey={(p) => p.id}
      textValue={(p) => p.name}
      renderItem={(p) => p.name}
      onChoose={(p) => {
        onChoose(p.id);
        setText('');
      }}
      action={onAction && text.length >= 2 ? { label: `New location from “${text}”…`, onAction } : undefined}
    />
  );
}

describe('SearchComboBox', () => {
  it('is a labelled combobox with its description, and passes axe', async () => {
    const { container } = render(<Picker onChoose={() => undefined} />);
    const input = screen.getByRole('combobox', { name: 'Location' });
    expect(input).toHaveAccessibleDescription('Type part of the address.');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('chooses with the arrow keys and Enter', async () => {
    const chosen = vi.fn();
    render(<Picker onChoose={chosen} />);
    const user = userEvent.setup();
    await user.type(screen.getByRole('combobox', { name: 'Location' }), 'Main');
    expect(await screen.findAllByRole('option')).toHaveLength(2);
    await user.keyboard('{ArrowDown}{ArrowDown}{Enter}');
    expect(chosen).toHaveBeenCalledWith('2');
  });

  it('offers the action after the results, reachable by keyboard', async () => {
    const action = vi.fn();
    render(<Picker onChoose={() => undefined} onAction={action} />);
    const user = userEvent.setup();
    await user.type(screen.getByRole('combobox', { name: 'Location' }), 'Elm');
    expect(await screen.findByRole('option', { name: 'New location from “Elm”…' })).toBeInTheDocument();
    await user.keyboard('{ArrowUp}{Enter}');
    expect(action).toHaveBeenCalled();
  });
});

describe('SearchComboBox after a choice', () => {
  it('closes its list, so the page is not left hidden from screen readers', async () => {
    render(<Picker onChoose={() => undefined} />);
    const user = userEvent.setup();
    const input = screen.getByRole('combobox', { name: 'Location' });
    await user.type(input, 'Main');
    await screen.findAllByRole('option');
    await user.keyboard('{ArrowDown}{Enter}');
    expect(input).toHaveAttribute('aria-expanded', 'false');
  });
});
