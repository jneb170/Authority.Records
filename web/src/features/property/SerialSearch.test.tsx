import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { forgetAntiforgeryToken } from '../../api/client';
import { ApiProblem } from '../../api/problems';
import { propertyDuplicateProblem } from './PropertyMatches';
import { SerialSearch } from './SerialSearch';

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('the search by number', () => {
  const sent: Request[] = [];
  beforeEach(() => {
    sent.length = 0;
    forgetAntiforgeryToken();
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL) => {
        const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
        if (new URL(request.url).pathname === '/api/v1/auth/antiforgery')
          return json(200, { headerName: 'X-CSRF', requestToken: 't' });
        sent.push(request);
        return json(200, {
          items: [
            {
              id: 'p1',
              recordNumber: 30001,
              propertyDescriptionCode: '07',
              propertyDescriptionLabel: 'Computer hardware/software',
              isIdentifiable: true,
              articleTypeCode: null,
              make: 'Dell',
              model: 'Latitude 5440',
              serialNumberState: 'Known',
              serialNumber: '7HXQ2T3',
              color: null,
              isLocked: false,
            },
          ],
          totalCount: 1,
          pageNumber: 1,
          pageSize: 25,
        });
      }),
    );
  });
  afterEach(() => vi.unstubAllGlobals());

  it('sends the number in a POST body only, and keeps it out of the address', async () => {
    const before = window.location.href;
    const { container } = render(<SerialSearch />);
    await userEvent.type(
      screen.getByRole('searchbox', { name: /Serial or owner-applied number contains/ }),
      '7hxq{Enter}',
    );
    expect(await screen.findByText('1 item found, newest first.')).toBeInTheDocument();
    expect(sent).toHaveLength(1);
    const request = sent[0];
    if (!request) throw new Error('Nothing was sent.');
    expect(request.method).toBe('POST');
    expect(new URL(request.url).pathname).toBe('/api/v1/property/serial-search');
    expect(new URL(request.url).search).toBe('');
    expect(await request.json()).toEqual({ fragment: '7hxq', page: 1, pageSize: 25 });
    expect(window.location.href).toBe(before);
    expect(screen.getByRole('rowheader', { name: /Dell Latitude 5440/ })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks for four letters and digits before it sends anything', async () => {
    render(<SerialSearch />);
    const box = screen.getByRole('searchbox', { name: /Serial or owner-applied number contains/ });
    await userEvent.type(box, '7-h-x{Enter}');
    expect(box).toHaveAccessibleDescription(/Enter at least 4 letters and digits/);
    expect(sent).toHaveLength(0);
  });
});

describe('the duplicate check’s refusal', () => {
  it('is read from the 409 property.possible-duplicate, candidates and all', () => {
    const problem = new ApiProblem(409, {
      status: 409,
      code: 'property.possible-duplicate',
      detail: 'Possible duplicate.',
      ...({ matches: [{ propertyItemId: 'p1', recordNumber: 1 }, { nope: true }], reasonRequired: true } as object),
    });
    expect(propertyDuplicateProblem(problem)).toMatchObject({
      matches: [{ propertyItemId: 'p1' }],
      reasonRequired: true,
      reasonMissing: false,
    });
    expect(propertyDuplicateProblem(new ApiProblem(409, { status: 409, code: 'record.locked' }))).toBeUndefined();
    expect(propertyDuplicateProblem(new Error('x'))).toBeUndefined();
  });
});
