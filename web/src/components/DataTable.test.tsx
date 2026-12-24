// Columns a person left out of a list (roadmap 3.11 PR 9b): gone from the table and from the cards, and still there to sort by.
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { DataTable, type DataColumn } from './DataTable';

interface Report {
  id: string;
  number: string;
  created: string;
}
const columns: DataColumn<Report>[] = [
  { id: 'number', header: 'Number', isRowHeader: true, phone: 'title', sortKey: 'number', cell: (r) => r.number },
  { id: 'created', header: 'Created', sortKey: 'created', cell: (r) => r.created },
  { id: 'lock', header: 'Lock', cell: () => 'Not locked' },
];
const rows = [{ id: 'a', number: '26-0001', created: 'Monday' }];
const table = (hidden: string[], layout: 'table' | 'cards' = 'table', onSortChange = vi.fn()) => (
  <DataTable
    label="Reports"
    columns={columns}
    hidden={new Set(hidden)}
    rows={rows}
    rowKey={(r) => r.id}
    sort={{ key: 'created', descending: true }}
    onSortChange={onSortChange}
    layout={layout}
  />
);

it('leaves a hidden column out, and shows it again when it is no longer hidden', () => {
  const { rerender } = render(table(['created', 'lock']));
  expect(screen.getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Number↕']);
  expect(screen.queryByText('Monday')).toBeNull();

  rerender(table(['lock']));
  expect(screen.getAllByRole('columnheader')).toHaveLength(2);
  expect(screen.getByRole('columnheader', { name: /Created/ })).toHaveAttribute('aria-sort', 'descending');
  expect(screen.getByText('Monday')).toBeInTheDocument();
});

it('shows "Sort by" over a table that lacks a header to sort by, and only there', () => {
  const { container, rerender } = render(table(['created']));
  const wrapper = container.firstElementChild;
  expect(wrapper).toHaveAttribute('data-layout', 'table');
  expect(wrapper).toHaveAttribute('data-sort-control');
  expect(screen.getByRole('button', { name: /Sort by/ })).toHaveTextContent('Created, descending');
  rerender(table(['lock']));
  expect(wrapper).not.toHaveAttribute('data-sort-control');
});

it('still offers a hidden column to sort by, since the list may be sorted by it now', async () => {
  const onSortChange = vi.fn();
  const user = userEvent.setup();
  render(table(['created'], 'cards', onSortChange));
  const sort = screen.getByRole('button', { name: /Sort by/ });
  expect(sort).toHaveTextContent('Created, descending');
  await user.click(sort);
  await user.click(await screen.findByRole('option', { name: 'Created, ascending' }));
  expect(onSortChange).toHaveBeenCalledWith({ key: 'created', descending: false });
});

it('sets apart the rows it is told to, and no other', () => {
  render(
    <DataTable
      label="Reports"
      columns={columns}
      rows={[...rows, { id: 'b', number: '26-0002', created: 'Tuesday' }]}
      rowKey={(r) => r.id}
      isHatched={(r) => r.id === 'b'}
    />,
  );
  expect(screen.getByRole('row', { name: '26-0002' }).className).toMatch(/hatched/);
  expect(screen.getByRole('row', { name: '26-0001' }).className).not.toMatch(/hatched/);
});
