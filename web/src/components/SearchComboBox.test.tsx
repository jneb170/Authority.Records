import { useEffect, useState } from 'react';
import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { SearchComboBox } from './SearchComboBox';

const places = [
  { id: '1', name: '1200 Main St' },
  { id: '2', name: '1300 Main St' },
];

function Picker({
  onChoose,
  onAction,
  autoCapitalize,
}: {
  onChoose: (id: string) => void;
  onAction?: () => void;
  autoCapitalize?: 'words';
}) {
  const [text, setText] = useState('');
  return (
    <SearchComboBox
      label="Location"
      description="Type part of the address."
      autoCapitalize={autoCapitalize}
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

  it('tells the on-screen keyboard which capitals the text takes, and never to correct it', () => {
    render(<Picker onChoose={() => undefined} autoCapitalize="words" />);
    const input = screen.getByRole('combobox', { name: 'Location' });
    expect(input).toHaveAttribute('autocapitalize', 'words');
    expect(input).toHaveAttribute('autocorrect', 'off');
    expect(input).toHaveAttribute('spellcheck', 'false');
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

// A search that answers only when the test says so, as on a slow connection: until then it is loading and lists
// nothing for the text typed.
function SlowPicker({ onChoose, onAction }: { onChoose: (id: string) => void; onAction: () => void }) {
  const [text, setText] = useState('');
  const [answeredFor, setAnsweredFor] = useState<string>();
  useEffect(() => {
    slow.answer = () => setAnsweredFor(text);
  }, [text]);
  const answered = text.length >= 2 && answeredFor === text;
  return (
    <SearchComboBox
      label="Location"
      inputValue={text}
      onInputChange={setText}
      items={answered ? places : []}
      isLoading={text.length >= 2 && !answered}
      getKey={(p) => p.id}
      textValue={(p) => p.name}
      renderItem={(p) => p.name}
      onChoose={(p) => onChoose(p.id)}
      action={text.length >= 2 ? { label: `New location from “${text}”…`, onAction } : undefined}
    />
  );
}
const slow = { answer: () => {} };

describe('SearchComboBox while the search is on its way', () => {
  it('offers the action only once the search has answered, so an early Enter takes nothing', async () => {
    const chosen = vi.fn();
    const action = vi.fn();
    render(<SlowPicker onChoose={chosen} onAction={action} />);
    const user = userEvent.setup();
    await user.type(screen.getByRole('combobox', { name: 'Location' }), 'Ave');
    expect(await screen.findByText('Searching…')).toBeInTheDocument();
    expect(screen.queryByRole('option', { name: /New location/ })).toBeNull();
    expect(screen.queryByRole('option', { name: /Main St/ })).toBeNull();
    await user.keyboard('{ArrowDown}{Enter}');
    expect(action).not.toHaveBeenCalled();
    expect(chosen).not.toHaveBeenCalled();

    // That Enter closed the list. Once the answer is in, ArrowDown opens it on the first result, the action last.
    act(() => slow.answer());
    await user.keyboard('{ArrowDown}');
    expect(await screen.findAllByRole('option')).toHaveLength(3);
    expect(screen.getByRole('option', { name: 'New location from “Ave”…' })).toBeInTheDocument();
    await user.keyboard('{Enter}');
    expect(chosen).toHaveBeenCalledWith('1');
    expect(action).not.toHaveBeenCalled();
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
