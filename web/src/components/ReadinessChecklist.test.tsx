import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { FieldLink, ReadinessChecklist } from './ReadinessChecklist';

const items = [
  { code: 'A', label: 'a linked name', targets: ['missing-id', 'second'] },
  { code: 'B', label: 'an arrest type', targets: ['third'] },
];

function mount(list = items, ready?: string) {
  return render(
    <>
      <ReadinessChecklist
        id="check"
        heading="Before this arrest is complete, add:"
        items={list}
        {...(ready ? { ready } : {})}
      />
      <h2 id="second" tabIndex={-1}>
        Details
      </h2>
      <input id="third" aria-label="Arrest type" />
    </>,
  );
}

describe('the completeness checklist', () => {
  it('lists what is missing as links that move the focus to the first field that exists; passes axe', async () => {
    const { container } = mount();
    expect(screen.getByRole('region', { name: 'Before this arrest is complete, add:' })).toBeInTheDocument();

    await userEvent.click(screen.getByRole('link', { name: 'a linked name' }));
    expect(document.getElementById('second')).toHaveFocus();
    await userEvent.click(screen.getByRole('link', { name: 'an arrest type' }));
    expect(screen.getByLabelText('Arrest type')).toHaveFocus();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says it is ready when nothing is missing, or says nothing', () => {
    const { unmount } = mount([], 'Complete.');
    expect(screen.getByRole('status')).toHaveTextContent('Complete.');
    unmount();
    mount([]);
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
  });

  it('shows an item with no field as text, not a link that goes nowhere', () => {
    render(<FieldLink targets={[]}>Something new</FieldLink>);
    expect(screen.getByText('Something new')).toBeInTheDocument();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });
});
