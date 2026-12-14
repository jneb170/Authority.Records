import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useForm } from 'react-hook-form';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../api/problems';
import { DataTable } from './DataTable';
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
