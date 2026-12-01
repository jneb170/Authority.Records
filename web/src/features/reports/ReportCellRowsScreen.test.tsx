// A figure's drill-down with the router and the API replaced: it asks for the cell the URL names over the run's own
// dates, names the figure (its row, column, period and part), lists each row linking its record, shows a median's
// values, pages through the URL, says when the figures are refreshing, and names no figure when the URL has none.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { ReportCellReference, ReportCellRows, ReportParameters } from './api';
import type { CellSearch } from './reportSearch';

const navigate = vi.fn<(nav: { search: (prev: CellSearch) => CellSearch }) => void>();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/reports/standard/x">{children}</a>,
  useNavigate: () => navigate,
}));

let answer: Partial<ReportCellRows> = {};
const asked: { parameters: ReportParameters; cell: ReportCellReference; page: number; size: number }[] = [];
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  reportCatalogQuery: {
    queryKey: ['reports', 'catalog'],
    queryFn: () =>
      Promise.resolve({
        standard: [{ key: 'case-workload', title: 'Case workload and aging' }],
        measures: [
          { key: 'cases.age', kind: 'Median', title: 'Median age', unit: 'Case', atRunTime: true, howCounted: '' },
        ],
      }),
  },
  reportCellRowsQuery: (
    key: string,
    parameters: ReportParameters,
    cell: ReportCellReference,
    page: number,
    size: number,
  ) => ({
    queryKey: ['reports', 'cell-rows', key, parameters, cell, page, size],
    queryFn: () => {
      asked.push({ parameters, cell, page, size });
      return Promise.resolve({
        measure: 'cases.age',
        measureTitle: 'Median age',
        unit: 'Case',
        rowLabel: 'Burglary unit',
        columnLabel: null,
        period: 'Current',
        part: null,
        from: '2026-01-01',
        to: '2026-12-01',
        refreshing: false,
        items: [
          {
            recordType: 'Case',
            recordId: '11111111-1111-1111-1111-111111111111',
            recordNumber: 10006,
            number: '26-004571',
            date: null,
            detail: 'Active',
            value: 12,
            counted: 1,
          },
        ],
        totalCount: 51,
        pageNumber: page,
        pageSize: size,
        ...answer,
      } satisfies ReportCellRows);
    },
  }),
}));

const { ReportCellRowsScreen } = await import('./ReportCellRowsScreen');

function mount(search: CellSearch) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ReportCellRowsScreen reportKey="case-workload" search={search} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  answer = {};
  asked.length = 0;
  navigate.mockClear();
});

it("lists the rows of the figure the URL names, over the run's own dates", async () => {
  const { container } = mount({
    period: 'Last7Days',
    rows: 'unit',
    runFrom: '2026-11-25',
    runTo: '2026-12-01',
    cellMeasure: 'cases.age',
    cellRow: 'u-1',
    cellColumn: 'total',
  });
  expect(await screen.findByRole('heading', { level: 1, name: 'Median age: Burglary unit' })).toBeInTheDocument();
  expect(asked[0]).toEqual({
    parameters: expect.objectContaining({
      from: '2026-11-25',
      to: '2026-12-01',
      relative: null,
      rows: 'unit',
    }) as ReportParameters,
    cell: { measure: 'cases.age', row: 'u-1', column: 'total', period: 'Current', part: null },
    page: 1,
    size: 50,
  });
  expect(screen.getByText(/^51 case rows ·/)).toBeInTheDocument();
  const grid = screen.getByRole('grid', { name: 'Median age: Burglary unit' });
  const row = within(grid).getAllByRole('row')[1];
  expect(row).toHaveAttribute('data-href', '/app/cases/11111111-1111-1111-1111-111111111111');
  // A median's rows carry their values, in days.
  expect(within(grid).getByText('12 days')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it("names a comparison period and a rate's count, and pages through the URL", async () => {
  answer = { period: 'PriorPeriod', part: 'Denominator', rowLabel: null, columnLabel: 'March 2026' };
  const user = userEvent.setup();
  mount({ cellMeasure: 'cases.age', cellPeriod: 'PriorPeriod', cellPart: 'Denominator' });
  expect(
    await screen.findByRole('heading', {
      level: 1,
      name: "Median age: Every row, March 2026, prior period, the rate's second count",
    }),
  ).toBeInTheDocument();
  expect(asked[0]?.cell).toEqual({
    measure: 'cases.age',
    row: null,
    column: null,
    period: 'PriorPeriod',
    part: 'Denominator',
  });
  await user.click(screen.getByRole('button', { name: /next/i }));
  expect(navigate.mock.calls[0]?.[0].search({ cellMeasure: 'cases.age' })).toEqual({
    cellMeasure: 'cases.age',
    page: 2,
  });
});

it('says when the figures are refreshing', async () => {
  answer = { refreshing: true };
  mount({ cellMeasure: 'cases.age' });
  expect(await screen.findByText('The figures are being refreshed')).toBeInTheDocument();
});

it('names no figure, and asks for nothing, when the URL names none', async () => {
  mount({ period: 'Last7Days' });
  expect(await screen.findByRole('heading', { level: 1, name: 'Records counted' })).toBeInTheDocument();
  expect(asked).toEqual([]);
});
