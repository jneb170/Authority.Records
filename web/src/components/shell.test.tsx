import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useForm } from 'react-hook-form';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../api/problems';
import { DataTable, columnWidth, type DataColumn } from './DataTable';
import { observerCount, resizeTo } from '../test/resizeObserver';
import { ErrorSummary, FormTextField, applyServerErrors, serverFieldKey } from './form';
import { Pager } from './Pager';
import { ProblemMessage } from './ProblemMessage';
import { StatusMessage } from './StatusMessage';

describe('StatusMessage', () => {
  it('announces errors assertively and everything else politely', () => {
    render(
      <>
        <StatusMessage kind="error" title="Failed" />
        <StatusMessage kind="success" title="Saved" />
      </>,
    );
    expect(screen.getByRole('alert')).toHaveAttribute('aria-live', 'assertive');
    expect(screen.getByRole('status')).toHaveAttribute('aria-live', 'polite');
  });
});

describe('ProblemMessage', () => {
  it('shows a server error with its trace id, by code not status', () => {
    render(<ProblemMessage error={new ApiProblem(500, { code: 'server-error', traceId: 'abc-123', title: 'x' })} />);
    expect(screen.getByText('Something went wrong')).toBeInTheDocument();
    expect(screen.getByText('Reference: abc-123')).toBeInTheDocument();
  });

  it('says plainly when the server could not be reached', () => {
    render(<ProblemMessage error={new TypeError('Failed to fetch')} action="Could not save" />);
    expect(screen.getByRole('alert')).toHaveTextContent('Could not save');
  });
});

describe('DataTable', () => {
  const rows = [
    { id: '1', name: 'Alpha', count: 2 },
    { id: '2', name: 'Bravo', count: 5 },
  ];
  it('is a labelled grid with aria-sort on the sorted column and reports sorting', async () => {
    const onSortChange = vi.fn();
    const { container } = render(
      <DataTable
        label="Things"
        rows={rows}
        rowKey={(r) => r.id}
        columns={[
          { id: 'name', header: 'Name', sortKey: 'name', isRowHeader: true, cell: (r) => r.name },
          { id: 'count', header: 'Count', sortKey: 'count', cell: (r) => r.count },
        ]}
        sort={{ key: 'name', descending: false }}
        onSortChange={onSortChange}
      />,
    );
    expect(screen.getByRole('grid', { name: 'Things' })).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: /Name/ })).toHaveAttribute('aria-sort', 'ascending');
    await userEvent.click(screen.getByRole('columnheader', { name: /Count/ }));
    expect(onSortChange).toHaveBeenCalledWith({ key: 'count', descending: false });
    expect((await axe(container)).violations).toEqual([]);
  });

  // Roadmap 1.23 D16: the table while the list has room for its columns' widths, the cards when it has not.
  type Thing = { id: string; name: string; status: string; place: string; officer: string };
  const things: Thing[] = [
    { id: '1', name: 'Alpha', status: 'Open', place: 'Main St', officer: 'Ortiz' },
    { id: '2', name: 'Bravo', status: 'Closed', place: 'Elm St', officer: 'Nguyen' },
  ];
  // 12 + 6 + 8 + 8 = 34 rem: 544 px at the 16 px root jsdom reports.
  const thingColumns: DataColumn<Thing>[] = [
    { id: 'name', header: 'Name', sortKey: 'name', isRowHeader: true, phone: 'title', cell: (r) => r.name },
    { id: 'status', header: 'Status', phone: 'badge', cell: (r) => r.status },
    { id: 'place', header: 'Place', sortKey: 'place', cell: (r) => r.place },
    { id: 'officer', header: 'Reporting officer', phoneLabel: 'Officer', cell: (r) => r.officer },
  ];
  const list = (rows: Thing[] = things, layout?: 'table' | 'cards') =>
    render(
      <DataTable
        label="Things"
        rows={rows}
        rowKey={(r) => r.id}
        columns={thingColumns}
        sort={{ key: 'name', descending: false }}
        onSortChange={() => {}}
        layout={layout}
      />,
    );
  const wrapperOf = (container: HTMLElement) => container.firstElementChild as HTMLElement;

  it('declares widths: the title 12 rem, a badge or a number 6, anything else 8, or its own', () => {
    expect(thingColumns.map(columnWidth)).toEqual([12, 6, 8, 8]);
    expect(columnWidth({ id: 'n', header: 'N', align: 'end', cell: () => '' })).toBe(6);
    expect(columnWidth({ id: 'w', header: 'W', width: 20, phone: 'title', cell: () => '' })).toBe(20);
  });

  it('is the table, with aria-sort and each column its share, when it has room for every column', async () => {
    const { container } = list();
    const wrapper = wrapperOf(container);
    resizeTo(wrapper, 544);
    expect(wrapper).toHaveAttribute('data-layout', 'table');
    expect(screen.getByRole('columnheader', { name: /Name/ })).toHaveAttribute('aria-sort', 'ascending');
    const share = (name: RegExp) => Number.parseFloat(screen.getByRole('columnheader', { name }).style.width);
    expect(share(/Name/)).toBeCloseTo((100 * 12) / 34, 3);
    expect(share(/Reporting officer/)).toBeCloseTo((100 * 8) / 34, 3);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('is cards, with the sort select and a visible label per value, when it has not', async () => {
    const { container } = list();
    const wrapper = wrapperOf(container);
    // 1.5 rem less than the columns ask for is still the table.
    resizeTo(wrapper, 520);
    expect(wrapper).toHaveAttribute('data-layout', 'table');
    resizeTo(wrapper, 519);
    expect(wrapper).toHaveAttribute('data-layout', 'cards');
    resizeTo(wrapper, 400);
    expect(wrapper).not.toHaveAttribute('data-card-columns');
    // The sort select and the labels are always in the page; the layout decides which the stylesheet shows.
    expect(screen.getAllByText('Sort by').length).toBeGreaterThan(0);
    const [, firstRow] = screen.getAllByRole('row');
    if (!firstRow) throw new Error('no row');
    expect(firstRow).toHaveTextContent('Place');
    expect(firstRow).toHaveTextContent('Officer');
    // The title and the badge carry no label of their own.
    expect(firstRow.querySelectorAll('.cellLabel')).toHaveLength(2);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('sets a card in two columns from 30 rem of its own width', () => {
    const { container } = list();
    const wrapper = wrapperOf(container);
    resizeTo(wrapper, 480);
    expect(wrapper).toHaveAttribute('data-layout', 'cards');
    expect(wrapper).toHaveAttribute('data-card-columns', '2');
    resizeTo(wrapper, 479);
    expect(wrapper).not.toHaveAttribute('data-card-columns');
  });

  it('chooses by the columns and the width, never the rows', () => {
    const long = things.map((t) => ({ ...t, place: `${t.place} ${'and a very long cross street name '.repeat(8)}` }));
    const { container, rerender } = list();
    const wrapper = wrapperOf(container);
    resizeTo(wrapper, 600);
    const before = screen.getByRole('columnheader', { name: /Place/ }).style.width;
    rerender(
      <DataTable
        label="Things"
        rows={long}
        rowKey={(r) => r.id}
        columns={thingColumns}
        sort={{ key: 'name', descending: false }}
        onSortChange={() => {}}
      />,
    );
    expect(wrapper).toHaveAttribute('data-layout', 'table');
    expect(screen.getByRole('columnheader', { name: /Place/ }).style.width).toBe(before);
  });

  it('follows the width as it changes and stops watching when it goes', () => {
    const { container, unmount } = list();
    const wrapper = wrapperOf(container);
    resizeTo(wrapper, 300);
    expect(wrapper).toHaveAttribute('data-layout', 'cards');
    resizeTo(wrapper, 900);
    expect(wrapper).toHaveAttribute('data-layout', 'table');
    expect(observerCount(wrapper)).toBe(1);
    unmount();
    expect(observerCount(wrapper)).toBe(0);
  });

  it('lets a column of controls wrap in the table rather than cut it to one line', () => {
    render(
      <DataTable
        label="Things"
        rows={things}
        rowKey={(r) => r.id}
        columns={[
          ...thingColumns,
          { id: 'act', header: 'Actions', wraps: true, cell: () => <button>Switch off</button> },
        ]}
        layout="table"
      />,
    );
    const [, firstRow] = screen.getAllByRole('row');
    const cells = firstRow?.querySelectorAll('[role="gridcell"]') ?? [];
    expect(cells[cells.length - 1]).toHaveClass('wraps');
    expect(cells[0]).not.toHaveClass('wraps');
  });

  it('takes a forced layout and does not measure', () => {
    const { container } = list(things, 'cards');
    const wrapper = wrapperOf(container);
    expect(observerCount(wrapper)).toBe(0);
    expect(wrapper).toHaveAttribute('data-layout', 'cards');
  });

  it('says when there is nothing to show', () => {
    render(
      <DataTable
        label="Things"
        rows={[]}
        rowKey={() => ''}
        columns={[{ id: 'a', header: 'A', cell: () => '' }]}
        empty="No things."
      />,
    );
    expect(screen.getByText('No things.')).toBeInTheDocument();
  });
});

describe('Pager', () => {
  it('names its buttons, announces the range and stops at the ends', async () => {
    const onPageChange = vi.fn();
    render(
      <Pager
        label="Thing pages"
        page={1}
        pageSize={50}
        totalCount={120}
        onPageChange={onPageChange}
        onPageSizeChange={() => {}}
      />,
    );
    expect(screen.getByRole('navigation', { name: 'Thing pages' })).toBeInTheDocument();
    expect(screen.getByText('1–50 of 120')).toHaveAttribute('aria-live', 'polite');
    expect(screen.getByRole('button', { name: 'Previous page' })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
    expect(onPageChange).toHaveBeenCalledWith(2);
  });
});

describe('server validation errors', () => {
  it('maps the validator property names to fields, case-insensitively, and returns the rest', () => {
    expect(serverFieldKey('Details.IncidentNum')).toBe('incidentnum');
    let placed: Record<string, string> = {};
    const form = { setError: (name: string, e: { message: string }) => (placed = { ...placed, [name]: e.message }) };
    const error = new ApiProblem(400, {
      code: 'validation',
      errors: { 'Details.CFSNum': ['Too long.'], Other: ['Something else.'] },
    });
    const result = applyServerErrors(error, form as never, (n) =>
      serverFieldKey(n) === 'cfsnum' ? ('cfsNum' as never) : undefined,
    );
    expect(result).toEqual({ handled: true, unplaced: ['Something else.'] });
    expect(placed).toEqual({ cfsNum: 'Too long.' });
  });

  it('leaves anything that is not a validation error to the caller', () => {
    expect(
      applyServerErrors(new ApiProblem(409, { code: 'record.lock.required' }), {} as never, () => undefined).handled,
    ).toBe(false);
  });
});

function SummaryHarness() {
  const form = useForm<{ name: string }>({ defaultValues: { name: '' } });
  return (
    <form
      noValidate
      onSubmit={form.handleSubmit(
        () => {},
        () => {},
      )}
    >
      <ErrorSummary
        formId="t"
        errors={form.formState.errors}
        labels={{ name: 'Name' }}
        submitCount={form.formState.submitCount}
      />
      <FormTextField formId="t" control={form.control} name="name" label="Name" />
      <button type="button" onClick={() => form.setError('name', { message: 'Enter a name.' })}>
        Fail
      </button>
    </form>
  );
}

describe('ErrorSummary', () => {
  it('lists each error as a link to its field and is an alert', async () => {
    const { container } = render(<SummaryHarness />);
    await userEvent.click(screen.getByRole('button', { name: 'Fail' }));
    const link = screen.getByRole('link', { name: 'Name: Enter a name.' });
    expect(link).toHaveAttribute('href', '#t-name');
    expect(screen.getByRole('textbox', { name: 'Name' })).toHaveAttribute('id', 't-name');
    expect(screen.getByRole('alert')).toHaveTextContent('1 field needs attention');
    await userEvent.click(link);
    expect(screen.getByRole('textbox', { name: 'Name' })).toHaveFocus();
    expect((await axe(container)).violations).toEqual([]);
  });
});

function UpperCaseHarness({ stored }: { stored: string }) {
  const form = useForm<{ licence: string }>({ defaultValues: { licence: stored } });
  return <FormTextField formId="u" control={form.control} name="licence" label="Licence" upperCase />;
}

describe('FormTextField upperCase', () => {
  it('upper-cases what the user typed when they leave the field, and asks the keyboard for capitals', async () => {
    render(<UpperCaseHarness stored="" />);
    const field = screen.getByRole('textbox', { name: 'Licence' });
    expect(field).toHaveAttribute('autocapitalize', 'characters');
    await userEvent.type(field, 'ab12x');
    expect(field).toHaveValue('ab12x');
    await userEvent.tab();
    expect(field).toHaveValue('AB12X');
  });

  it('leaves a stored value alone when the user only tabs through it', async () => {
    render(<UpperCaseHarness stored="ab12x" />);
    const field = screen.getByRole('textbox', { name: 'Licence' });
    await userEvent.click(field);
    await userEvent.tab();
    expect(field).toHaveValue('ab12x');
  });
});

describe('FormTextField upperCase read-only', () => {
  it('does not change a read-only value on leaving it', async () => {
    function Harness() {
      const form = useForm<{ licence: string }>({ defaultValues: { licence: 'ab1' } });
      return <FormTextField formId="r" control={form.control} name="licence" label="Licence" upperCase isReadOnly />;
    }
    render(<Harness />);
    const field = screen.getByRole('textbox', { name: 'Licence' });
    await userEvent.click(field);
    await userEvent.tab();
    expect(field).toHaveValue('ab1');
  });
});
