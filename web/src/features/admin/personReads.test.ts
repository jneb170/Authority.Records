// Which address each read about a person or a role is sent to (roadmap 1.3R, PR 7, R23): whoever manages them asks one route and whoever
// reviews access another, which needs audit.read alone, so a mixed-up pair is a refusal for one of the two readers. The screens' own
// tests replace these reads.
import { QueryClient } from '@tanstack/react-query';
import { vi } from 'vitest';
import {
  personAccessQuery,
  personRolesQuery,
  reviewPeopleQuery,
  reviewRolesQuery,
  roleHoldersQuery,
  type ReviewPerson,
} from './api';

const sent: string[] = [];
let answer: (url: URL) => unknown = () => ({});

beforeEach(() => {
  sent.length = 0;
  answer = () => ({});
  vi.stubGlobal(
    'fetch',
    vi.fn((input: RequestInfo | URL) => {
      const url = new URL(input instanceof Request ? input.url : String(input), 'http://localhost');
      sent.push(url.pathname + url.search);
      return Promise.resolve(
        new Response(JSON.stringify(answer(url)), { status: 200, headers: { 'Content-Type': 'application/json' } }),
      );
    }),
  );
});
afterEach(() => vi.unstubAllGlobals());

const client = () => new QueryClient({ defaultOptions: { queries: { retry: false } } });

it('asks for a person’s roles as whoever manages them, or from the access review', async () => {
  await client().fetchQuery(personRolesQuery('zoe', 'manager'));
  await client().fetchQuery(personRolesQuery('zoe', 'reviewer'));
  expect(sent).toEqual(['/api/v1/personnel/zoe/roles', '/api/v1/access-review/people/zoe/roles']);
});

it('asks what a person may do as whoever edits roles, or from the access review', async () => {
  await client().fetchQuery(personAccessQuery('zoe', 'manager'));
  await client().fetchQuery(personAccessQuery('zoe', 'reviewer'));
  expect(sent).toEqual(['/api/v1/users/zoe/access', '/api/v1/access-review/people/zoe/access']);
});

it('asks who holds a role as whoever edits roles, or from the access review, on the day asked about', async () => {
  await client().fetchQuery(roleHoldersQuery('Officer', null, 'manager'));
  await client().fetchQuery(roleHoldersQuery('Officer', '2026-12-20', 'reviewer'));
  expect(sent).toEqual(['/api/v1/roles/Officer/holders', '/api/v1/access-review/roles/Officer/holders?on=2026-12-20']);
});

it('reads the roles under review with the retired ones', async () => {
  answer = () => [];
  await client().fetchQuery(reviewRolesQuery);
  expect(sent).toEqual(['/api/v1/access-review/roles?includeRetired=true']);
});

describe('the people under review', () => {
  const people = Array.from(
    { length: 401 },
    (_, i) => ({ userId: `u${i}`, displayName: `Person ${i}` }) as ReviewPerson,
  );
  const page = (url: URL) => {
    const size = Number(url.searchParams.get('PageSize'));
    // As ListPaging answers: a page past the last one is the last.
    const pageNumber = Math.min(Number(url.searchParams.get('Page')), Math.ceil(people.length / size));
    const items = people.slice((pageNumber - 1) * size, pageNumber * size);
    return { items, pageNumber, pageSize: size, totalCount: people.length };
  };

  it('are read to the last page, each person once', async () => {
    answer = page;
    const read = await client().fetchQuery(reviewPeopleQuery);
    expect(sent).toEqual([1, 2, 3].map((n) => `/api/v1/access-review/people?Page=${n}&PageSize=200`));
    expect(read.map((p) => p.userId)).toEqual(people.map((p) => p.userId));
  });

  it('keep somebody once whom a new account moved onto the next page', async () => {
    answer = (url) => {
      const read = page(url);
      return read.pageNumber === 2 ? { ...read, items: [people[199], ...read.items.slice(0, 199)] } : read;
    };
    const read = await client().fetchQuery(reviewPeopleQuery);
    expect(read.filter((p) => p.userId === 'u199')).toHaveLength(1);
  });

  it('stop where a page answers with an earlier one, as when people were removed meanwhile', async () => {
    answer = (url) => {
      const asked = Number(url.searchParams.get('Page'));
      return { ...page(url), pageNumber: Math.min(asked, 2), totalCount: 401 };
    };
    await client().fetchQuery(reviewPeopleQuery);
    expect(sent).toHaveLength(3);
  });
});
