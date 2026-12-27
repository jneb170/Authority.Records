// The duplicate numbers, with the API itself replaced: each shared number with its records, a link to each, and the page in the URL.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import type { DuplicateNumber } from './api';

const navigate = vi.fn();
vi.mock('@tanstack/react-router', () => ({
  Link: ({ to, children }: { to: string; children: ReactNode }) => <a href={`/app${to}`}>{children}</a>,
  useNavigate: () => navigate,
}));
const { DuplicateNumbersScreen } = await import('./DuplicateNumbersScreen');
const { duplicateNumbersSearch } = await import('./duplicateNumbers');

let items: DuplicateNumber[] = [];
let status = 200;
const asked: string[] = [];
beforeEach(() => {
  status = 200;
  asked.length = 0;
  navigate.mockReset();
  items = [
    {
      recordType: 'Arrest',
      recordCount: 2,
      records: [
        { id: 'a1', recordNumber: 20001, number: '26-A7', on: '2026-07-14', status: 'Open' },
        { id: 'a2', recordNumber: 20002, number: '26-a7', on: null, status: 'Draft' },
      ],
    },
    {
      recordType: 'Citation',
      recordCount: 1202,
      records: [
        { id: 'c1', recordNumber: 30001, number: 'CT-1', on: '2026-07-15', status: 'Issued' },
        { id: 'c2', recordNumber: 30002, number: 'CT-1', on: '2026-07-16', status: 'Draft' },
      ],
    },
  ];
  vi.stubGlobal('fetch', async (input: Request) => {
    asked.push(new URL(input.url, 'http://x').search);
    const body = status === 200 ? { items, pageNumber: 1, pageSize: 25, totalCount: 60 } : { status, code: 'server', title: 'x' };
    return new Response(JSON.stringify(body), {
      status,
      headers: { 'Content-Type': status === 200 ? 'application/json' : 'application/problem+json' },
    });
  });
});

const mount = (search = {}) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <DuplicateNumbersScreen search={search} />
    </QueryClientProvider>,
  );

it('lists each shared number with a link to every record that has it, and passes axe', async () => {
  const { container } = mount();
  const first = (await screen.findByRole('link', { name: 'Arrest record 20001' })).closest('ul') as HTMLElement;
  expect(within(first).getAllByRole('link').map((a) => a.getAttribute('href'))).toEqual(['/app/arrests/a1', '/app/arrests/a2']);
  expect(first).toHaveTextContent('Jul 14, 2026, Open');
  expect(first.lastElementChild).toHaveTextContent(/^Arrest record 20002\s*Draft$/);
  expect(screen.getByRole('link', { name: 'Citation record 30002' })).toHaveAttribute('href', '/app/citations/c2');
  // Only the first records of a number that very many have; the number of the rest is said.
  expect(first).not.toHaveTextContent('more');
  expect(screen.getByText('and 1,200 more: search for the number to find them')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('asks for the page in the URL and goes to the next one there', async () => {
  mount({ page: 1, size: 25 });
  await userEvent.click(await screen.findByRole('button', { name: 'Next page' }));
  expect(asked).toEqual(['?pageNumber=1&pageSize=25']);
  const [{ search }] = navigate.mock.lastCall as [{ search: (before: object) => object }];
  expect(search({ page: 1, size: 25 })).toEqual({ page: 2, size: 25 });
  expect(duplicateNumbersSearch.parse({ page: 0, size: 7 })).toEqual({});
});

it('says so when no two records share a number, and when the list cannot be read', async () => {
  items = [];
  const { unmount } = mount();
  expect(await screen.findByText('No two records you can open share a number.')).toBeInTheDocument();
  unmount();
  status = 500;
  mount();
  expect(await screen.findByText(/Could not load the duplicate numbers/)).toBeInTheDocument();
});
