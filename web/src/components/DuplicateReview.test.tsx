import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../api/problems';
import { DuplicateReviewPanel, duplicateProblem, type DuplicateProblem } from './DuplicateReview';

const candidate = {
  nameId: '22222222-2222-4222-8222-222222222222',
  recordNumber: 10000,
  nameType: 'Person',
  lastOrBusinessName: 'Carter',
  firstName: 'Marcus',
  middleName: 'James',
  dateOfBirth: '1994-03-12T00:00:00',
  score: 60,
  strength: 3,
  hasConflicts: true,
  evidence: [
    { code: 'name-dob', strength: 3, points: 60, description: 'Same last name, first name and date of birth' },
    { code: 'sex', strength: 0, points: -20, description: 'Sex differs' },
  ],
};

const problem = (change: Partial<DuplicateProblem> = {}): DuplicateProblem => ({
  matches: [{ candidate, action: 1 }],
  blocked: false,
  reasonRequired: false,
  reasonMissing: false,
  ...change,
});

describe('duplicateProblem', () => {
  it('reads the 409 the API sends, and nothing else', () => {
    const e = new ApiProblem(409, {
      code: 'name.possible-duplicate',
      matches: [{ candidate, action: 2 }],
      reasonRequired: true,
    } as never);
    expect(duplicateProblem(e)).toMatchObject({ blocked: false, reasonRequired: true });
    expect(duplicateProblem(new ApiProblem(409, { code: 'record.locked' }))).toBeUndefined();
    expect(duplicateProblem(new Error('x'))).toBeUndefined();
  });
});

describe('DuplicateReviewPanel', () => {
  it('offers no "Open this record" while the save it reviews is out', async () => {
    const onOpen = vi.fn();
    const { rerender } = render(
      <DuplicateReviewPanel problem={problem()} mode="create" isSending onOpen={onOpen} onConfirm={vi.fn()} />,
    );
    const open = screen.getByRole('button', { name: 'Open this record' });
    expect(open).toBeDisabled();
    await userEvent.click(open);
    expect(onOpen).not.toHaveBeenCalled();
    rerender(
      <DuplicateReviewPanel problem={problem()} mode="create" isSending={false} onOpen={onOpen} onConfirm={vi.fn()} />,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Open this record' }));
    expect(onOpen).toHaveBeenCalledWith(candidate.nameId);
  });

  it('takes focus, says why with words, and sends the reviewed ids once confirmed', async () => {
    const onConfirm = vi.fn();
    const { container } = render(
      <DuplicateReviewPanel problem={problem()} mode="save" isSending={false} onOpen={vi.fn()} onConfirm={onConfirm} />,
    );
    expect(screen.getByRole('heading', { name: /Possible duplicate/ })).toHaveFocus();
    expect(screen.getByText('Strong · 60')).toBeInTheDocument();
    expect(screen.getByText('Against:')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Save anyway' }));
    expect(onConfirm).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('checkbox'));
    await userEvent.click(screen.getByRole('button', { name: 'Save anyway' }));
    expect(onConfirm).toHaveBeenCalledWith({ reviewedMatchNameIds: [candidate.nameId], notDuplicateReason: null });
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks for a reason when the agency requires one', async () => {
    const onConfirm = vi.fn();
    render(
      <DuplicateReviewPanel
        problem={problem({ reasonRequired: true })}
        mode="create"
        isSending={false}
        onOpen={vi.fn()}
        onConfirm={onConfirm}
      />,
    );
    // Unticked: the message is announced and focus goes to the box; the reason field is not blamed.
    await userEvent.click(screen.getByRole('button', { name: 'Create new record anyway' }));
    expect(screen.getByRole('alert')).toHaveTextContent('Tick the box to confirm you have checked these records.');
    expect(screen.getByRole('checkbox')).toHaveAccessibleDescription(
      'Tick the box to confirm you have checked these records.',
    );
    expect(screen.getByRole('checkbox')).toHaveFocus();
    expect(screen.getByRole('textbox', { name: /Why it is a different one/ })).not.toHaveAttribute('aria-invalid');
    await userEvent.click(screen.getByRole('checkbox'));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    // Ticked without the reason: focus goes to the reason field, which says why.
    await userEvent.click(screen.getByRole('button', { name: 'Create new record anyway' }));
    expect(onConfirm).not.toHaveBeenCalled();
    const why = screen.getByRole('textbox', { name: /Why it is a different one/ });
    expect(why).toHaveFocus();
    expect(why).toHaveAccessibleDescription(/Give the reason this is a different one/);
    await userEvent.type(screen.getByRole('textbox', { name: /Why it is a different one/ }), 'Twin brother');
    await userEvent.click(screen.getByRole('button', { name: 'Create new record anyway' }));
    expect(onConfirm).toHaveBeenCalledWith({
      reviewedMatchNameIds: [candidate.nameId],
      notDuplicateReason: 'Twin brother',
    });
  });

  it('offers no override when the existing record has to be used', () => {
    const onOpen = vi.fn();
    render(
      <DuplicateReviewPanel
        problem={problem({ blocked: true })}
        mode="create"
        isSending={false}
        onOpen={onOpen}
        onConfirm={vi.fn()}
      />,
    );
    expect(screen.getByRole('heading', { name: 'This one is already in the index' })).toBeInTheDocument();
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect(screen.getByRole('button', { name: 'Open this record' })).toBeInTheDocument();
  });

  it('starts unconfirmed when a new review lists other records, and keeps the entry for the same ones', async () => {
    const props = { mode: 'save' as const, isSending: false, onOpen: vi.fn(), onConfirm: vi.fn() };
    const { rerender } = render(<DuplicateReviewPanel {...props} problem={problem()} />);
    await userEvent.click(screen.getByRole('checkbox'));
    await userEvent.type(screen.getByRole('textbox', { name: /Why it is a different one/ }), 'Twin');
    rerender(<DuplicateReviewPanel {...props} problem={problem({ reasonRequired: true, reasonMissing: true })} />);
    expect(screen.getByRole('checkbox')).toBeChecked();
    expect(screen.getByRole('textbox', { name: /Why it is a different one/ })).toHaveValue('Twin');
    const other = { ...candidate, nameId: '33333333-3333-4333-8333-333333333333', recordNumber: 10002 };
    rerender(<DuplicateReviewPanel {...props} problem={problem({ matches: [{ candidate: other, action: 1 }] })} />);
    expect(screen.getByRole('checkbox')).not.toBeChecked();
    expect(screen.getByRole('textbox', { name: /Why it is a different one/ })).toHaveValue('');
  });
});
