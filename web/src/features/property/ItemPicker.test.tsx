import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { forgetAntiforgeryToken } from '../../api/client';
import { ItemPicker, listSearchTerm } from './ItemPicker';

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const emptyPage = { items: [], totalCount: 0, pageNumber: 1, pageSize: 25 };
const serial = '7HXQ2T3';
// Long enough for both debounces (250 ms) and the number search's request to be sent.
const settle = () => new Promise((resolve) => setTimeout(resolve, 600));

describe('the item picker on an incident', () => {
  const sent: Request[] = [];
  let failNumberSearch = 0;
  let client: QueryClient;

  beforeEach(() => {
    sent.length = 0;
    failNumberSearch = 0;
    forgetAntiforgeryToken();
    client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
        const path = new URL(request.url).pathname;
        if (path === '/api/v1/auth/antiforgery') return json(200, { headerName: 'X-CSRF', requestToken: 't' });
        sent.push(request);
        if (path === '/api/v1/property/serial-search' && failNumberSearch-- > 0)
          return json(500, { status: 500, code: 'server-error', title: 'Something went wrong' });
        return json(200, emptyPage);
      }),
    );
  });
  afterEach(() => vi.unstubAllGlobals());

  const show = () =>
    render(
      <QueryClientProvider client={client}>
        <ItemPicker id="item" onChoose={() => undefined} />
      </QueryClientProvider>,
    );
  const gets = () => sent.filter((r) => r.method === 'GET').map((r) => r.url);
  const cacheKeys = () =>
    JSON.stringify(
      client
        .getQueryCache()
        .getAll()
        .map((q) => q.queryKey),
    );

  it('never sends a number to the list search, not even across a switch from the number search', async () => {
    const user = userEvent.setup();
    show();
    // A serial typed in the number search, then a pause: sent as a POST body.
    await user.type(screen.getByRole('combobox', { name: /Item in the property index/ }), serial);
    await waitFor(() => expect(sent.some((r) => r.method === 'POST')).toBe(true));

    // Then a switch to the make search, which is a GET: the serial typed a moment before is not sent.
    await user.keyboard('{Escape}');
    await user.click(screen.getByRole('button', { name: /Find the item by/ }));
    await user.click(screen.getByRole('option', { name: 'Make or brand' }));
    await settle();
    // Typed in the make search, a number is held back too.
    await user.type(screen.getByRole('combobox', { name: /Item in the property index/ }), serial);
    await settle();
    expect(screen.getByRole('combobox', { name: /Item in the property index/ })).toHaveAccessibleDescription(
      /looks like a number/,
    );
    expect(gets().filter((url) => url.toUpperCase().includes(serial))).toEqual([]);
    expect(cacheKeys().toUpperCase()).not.toContain(serial);

    // A make is searched as usual.
    await user.clear(screen.getByRole('combobox', { name: /Item in the property index/ }));
    await user.type(screen.getByRole('combobox', { name: /Item in the property index/ }), 'Dell');
    await waitFor(() => expect(gets().some((url) => new URL(url).searchParams.get('Make') === 'Dell')).toBe(true));
    expect(gets().filter((url) => url.toUpperCase().includes(serial))).toEqual([]);
  });

  it('asks the on-screen keyboard for capitals for a number, one on each word of a make, and none for a description', async () => {
    const user = userEvent.setup();
    show();
    const box = () => screen.getByRole('combobox', { name: /Item in the property index/ });
    expect(box()).toHaveAttribute('autocapitalize', 'characters');
    await user.click(screen.getByRole('button', { name: /Find the item by/ }));
    await user.click(screen.getByRole('option', { name: 'Make or brand' }));
    expect(box()).toHaveAttribute('autocapitalize', 'words');
    await user.click(screen.getByRole('button', { name: /Find the item by/ }));
    await user.click(screen.getByRole('option', { name: 'Description' }));
    expect(box()).not.toHaveAttribute('autocapitalize');
  });

  it('recovers from a failed number search: the error goes with the next search, and the wait ends', async () => {
    failNumberSearch = 1;
    const user = userEvent.setup();
    show();
    const box = screen.getByRole('combobox', { name: /Item in the property index/ });
    await user.type(box, '1FTE');
    // A server error: its message, with the trace for support.
    expect(await screen.findByText('Something went wrong')).toBeInTheDocument();
    await user.type(box, 'W');
    await waitFor(() => expect(screen.queryByText('Something went wrong')).toBeNull());
    await waitFor(() => expect(sent.filter((r) => r.method === 'POST')).toHaveLength(2));
  });

  it('says which field found nothing and offers the others, carrying plain text over', async () => {
    const user = userEvent.setup();
    show();
    await user.type(screen.getByRole('combobox', { name: /Item in the property index/ }), 'laptop');
    // The list's own empty state names the other searches for screen readers.
    expect(
      await screen.findByText(/No item with that serial or owner-applied number\. Try make or description\./),
    ).toBeInTheDocument();
    await user.keyboard('{Escape}');
    expect(screen.getByText(/^Searched by serial or owner-applied number\./)).toHaveTextContent(
      'Searched by serial or owner-applied number. Search by make or by description instead?',
    );
    await user.click(screen.getByRole('button', { name: 'Search by description' }));
    // Now searched by description with the same words; it finds nothing too, and offers the other fields.
    await waitFor(() =>
      expect(gets().some((url) => new URL(url).searchParams.get('DescriptionContains') === 'laptop')).toBe(true),
    );
    await user.keyboard('{Escape}');
    expect(await screen.findByText(/^Searched by description\./)).toHaveTextContent(
      'Searched by description. Search by serial or owner-applied number or by make instead?',
    );
    expect(screen.getByRole('combobox', { name: /Item in the property index/ })).toHaveValue('laptop');
  });

  it.each([serial, '7K2Q9', 'AB12'])(
    'does not carry %s, which may be part of a number, into a list search',
    async (typed) => {
      const user = userEvent.setup();
      show();
      await user.type(screen.getByRole('combobox', { name: /Item in the property index/ }), typed);
      await screen.findByText(/^Searched by serial/);
      await user.keyboard('{Escape}');
      await user.click(screen.getByRole('button', { name: 'Search by make' }));
      expect(screen.getByRole('combobox', { name: /Item in the property index/ })).toHaveValue('');
      await settle();
      expect(gets().filter((url) => url.toUpperCase().includes(typed))).toEqual([]);
    },
  );

  it('works out the list search’s term from what is safe to send', () => {
    expect(listSearchTerm(true, 'Dell')).toBe('');
    expect(listSearchTerm(false, ` ${serial} `)).toBe('');
    expect(listSearchTerm(false, ' Dell ')).toBe('Dell');
  });
});
