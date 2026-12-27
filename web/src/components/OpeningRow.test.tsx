import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { axe } from 'vitest-axe';
import { OpeningRow, RowFact, openingRowList, useOpenedRow } from './OpeningRow';

function Rows({ opens = true, held = false }: { opens?: boolean; held?: boolean }) {
  const [open, setOpen] = useOpenedRow('row-1', opens && held);
  return (
    <ul className={openingRowList} aria-label="People">
      <OpeningRow
        headingId="row-1"
        heading="Victim: Doe, Jane"
        about="Victim: Doe, Jane"
        marks={<span>Pseudonym</span>}
        facts={
          <>
            <RowFact>34</RowFact>
            <RowFact standIn>Not recorded</RowFact>
          </>
        }
        always={<p>The name record has changed since this report copied it.</p>}
        opens={opens}
        open={open}
        onOpenChange={setOpen}
        held={held}
      >
        <p>What the card holds</p>
        <input aria-label="Reason" />
      </OpeningRow>
    </ul>
  );
}

describe('OpeningRow', () => {
  it('is closed at first: the heading, the short facts and one button, with the warning in view', () => {
    render(<Rows />);
    expect(screen.getByRole('heading', { level: 3, name: 'Victim: Doe, Jane' })).toBeInTheDocument();
    expect(screen.getByText('34')).toBeInTheDocument();
    expect(screen.getByText('Not recorded')).toHaveClass('standIn');
    // A warning never folds.
    expect(screen.getByText('The name record has changed since this report copied it.')).toBeInTheDocument();
    expect(screen.getByText('Pseudonym')).toBeInTheDocument();
    expect(screen.queryByText('What the card holds')).not.toBeInTheDocument();
    const button = screen.getByRole('button', { name: 'Open Victim: Doe, Jane' });
    expect(button).toHaveAttribute('aria-expanded', 'false');
    expect(button).not.toHaveAttribute('aria-controls');
    expect(screen.getAllByRole('button')).toHaveLength(1);
  });

  it('opens and closes by keyboard, and says so', async () => {
    const user = userEvent.setup();
    render(<Rows />);
    await user.tab();
    expect(screen.getByRole('button', { name: 'Open Victim: Doe, Jane' })).toHaveFocus();
    await user.keyboard('{Enter}');
    const close = screen.getByRole('button', { name: 'Close Victim: Doe, Jane' });
    expect(close).toHaveAttribute('aria-expanded', 'true');
    expect(close).toHaveFocus();
    const slot = screen.getByText('What the card holds').parentElement;
    expect(close).toHaveAttribute('aria-controls', slot?.id);
    // The slot says the facts with their terms: the row's own short ones are not said twice.
    expect(screen.queryByText('34')).not.toBeInTheDocument();
    expect(screen.getByText('The name record has changed since this report copied it.')).toBeInTheDocument();
    await user.keyboard(' ');
    expect(screen.queryByText('What the card holds')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Open Victim: Doe, Jane' })).toHaveFocus();
  });

  it('stays open, with no button to close it, while its slot holds a form', () => {
    render(<Rows held />);
    expect(screen.getByText('What the card holds')).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('keeps what is typed in its slot when it becomes a card and a row again', async () => {
    const user = userEvent.setup();
    const { rerender } = render(<Rows held />);
    await user.type(screen.getByRole('textbox', { name: 'Reason' }), 'half typed');
    rerender(<Rows held opens={false} />);
    expect(screen.getByRole('textbox', { name: 'Reason' })).toHaveValue('half typed');
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    rerender(<Rows held />);
    expect(screen.getByRole('textbox', { name: 'Reason' })).toHaveValue('half typed');
  });

  it('stays open once what held it is done, so that the focus has somewhere to go back to', () => {
    const { rerender } = render(<Rows held />);
    rerender(<Rows />);
    expect(screen.getByRole('button', { name: 'Close Victim: Doe, Jane' })).toHaveAttribute('aria-expanded', 'true');
  });

  it('keeps the focus when the card becomes a row: on its heading, or on a button in it, whose row is open', () => {
    const { rerender } = render(<Rows opens={false} />);
    const heading = screen.getByRole('heading', { level: 3 });
    act(() => heading.focus());
    rerender(<Rows />);
    expect(heading).toHaveFocus();

    rerender(<Rows opens={false} />);
    const reason = screen.getByRole('textbox', { name: 'Reason' });
    act(() => reason.focus());
    rerender(<Rows />);
    expect(reason).toHaveFocus();
    expect(screen.getByRole('button', { name: 'Close Victim: Doe, Jane' })).toBeInTheDocument();
  });

  it('is closed as a row when nothing in the card had the focus', () => {
    const { rerender } = render(<Rows opens={false} />);
    act(() => screen.getByRole('textbox', { name: 'Reason' }).focus());
    act(() => screen.getByRole('textbox', { name: 'Reason' }).blur());
    rerender(<Rows />);
    expect(screen.getByRole('button', { name: 'Open Victim: Doe, Jane' })).toBeInTheDocument();
  });

  it('opens when a link in the page names it, and not for another row’s', () => {
    render(<Rows />);
    const follow = (hash: string) =>
      act(() => {
        window.history.replaceState(null, '', hash);
        window.dispatchEvent(new HashChangeEvent('hashchange'));
      });
    follow('#row-2');
    expect(screen.getByRole('button', { name: 'Open Victim: Doe, Jane' })).toBeInTheDocument();
    follow('#row-1');
    expect(screen.getByRole('button', { name: 'Close Victim: Doe, Jane' })).toBeInTheDocument();
    window.history.replaceState(null, '', window.location.pathname);
  });

  it('is a card that is always open where rows do not open', () => {
    render(<Rows opens={false} />);
    expect(screen.getByText('What the card holds')).toBeInTheDocument();
    expect(screen.queryByText('34')).not.toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('passes axe closed and open', async () => {
    const user = userEvent.setup();
    const { container } = render(<Rows />);
    expect((await axe(container)).violations).toEqual([]);
    await user.click(screen.getByRole('button', { name: 'Open Victim: Doe, Jane' }));
    expect((await axe(container)).violations).toEqual([]);
  });
});
