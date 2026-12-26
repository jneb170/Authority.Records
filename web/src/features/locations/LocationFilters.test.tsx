// The Locations list's filters: what each one sends, what is refused before it is sent, and which stay in sight.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import type { LocationListParams } from './api';

const sent: { url: string; body: Record<string, unknown> }[] = [];
const json = (body: unknown) => new Response(JSON.stringify(body), { headers: { 'Content-Type': 'application/json' } });
beforeEach(() => {
  sent.length = 0;
  vi.stubGlobal('fetch', async (input: Request | string) => {
    const url = typeof input === 'string' ? input : input.url;
    if (typeof input !== 'string' && input.method === 'POST')
      sent.push({ url, body: (await input.clone().json()) as Record<string, unknown> });
    if (url.endsWith('/area-layers'))
      return json([
        { id: 'beats', kind: 'Beat', name: 'Beats', inForceVersionId: 'v1' },
        { id: 'later', kind: 'Zone', name: 'Zones', inForceVersionId: null },
      ]);
    if (url.includes('/area-layers/beats/versions/v1/areas')) return json([{ code: '11', name: 'Park Blvd west' }]);
    if (url.includes('/picklists/')) return json([]);
    return json({ headerName: 'X-Token', requestToken: 't', items: [], totalCount: 0 });
  });
});

const { Filters } = await import('./LocationFilters');
const { exportLocationList, locationListQuery } = await import('./api');
const { withDefaults } = await import('./listSearch');

const defaults: LocationListParams = { sort: 'num', desc: true, page: 1, size: 50 };
function mount(params: Partial<LocationListParams> = {}) {
  const onApply = vi.fn();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <Filters params={{ ...defaults, ...params }} onApply={onApply} />
    </QueryClientProvider>,
  );
  return { onApply, user: userEvent.setup(), ...view };
}

describe('the location filters', () => {
  it('keeps the common ones in sight and the rest behind a button, and passes axe', async () => {
    const { user, container } = mount();
    expect(screen.getByRole('searchbox', { name: 'Address or place' })).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: /Area/ })).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Cross street' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'More filters' }));
    expect(screen.getByRole('textbox', { name: 'Cross street' })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('stays open while one of the others filters, so that nothing filters unseen', () => {
    mount({ cross: 'K Ave' });
    expect(screen.getByRole('textbox', { name: 'Cross street' })).toHaveValue('K Ave');
    expect(screen.queryByRole('button', { name: /(More|Fewer) filters/ })).not.toBeInTheDocument();
  });

  it('opens the filters again when what is wrong is behind the button', async () => {
    const { user, onApply } = mount();
    await user.click(screen.getByRole('button', { name: 'More filters' }));
    await user.type(screen.getByRole('textbox', { name: 'Near a point' }), '133.0, -96.6');
    await user.click(screen.getByRole('button', { name: 'Fewer filters' }));
    await user.click(screen.getByRole('button', { name: 'Search' }));
    expect(screen.getByText(/Enter latitude and longitude/)).toBeInTheDocument();
    expect(onApply).not.toHaveBeenCalled();
  });

  it('refuses a block that ends below its start, and a point that is not one, before anything is sent', async () => {
    const { user, onApply } = mount({ cross: 'x' });
    await user.type(screen.getByRole('textbox', { name: 'Block from' }), '1400');
    await user.type(screen.getByRole('textbox', { name: 'Block to' }), '14');
    await user.type(screen.getByRole('textbox', { name: 'Near a point' }), '133.0, -96.6{Enter}');
    expect(screen.getByText('Below the lowest number.')).toBeInTheDocument();
    expect(screen.getByText(/Enter latitude and longitude/)).toBeInTheDocument();
    expect(onApply).not.toHaveBeenCalled();
    await user.type(screen.getByRole('textbox', { name: 'Block to' }), '99');
    await user.clear(screen.getByRole('textbox', { name: 'Near a point' }));
    await user.type(screen.getByRole('textbox', { name: 'Near a point' }), '33.01, -96.69{Enter}');
    expect(onApply).toHaveBeenCalledWith(
      expect.objectContaining({ from: 1400, to: 1499, near: '33.01, -96.69', within: 305 }),
    );
  });

  it('sends them in the body as the search names them, and the export the same', async () => {
    const params = withDefaults({
      kind: 'Intersection',
      layer: 'beats',
      area: '11',
      from: 1400,
      to: 1499,
      cross: 'K Ave',
      place: 'Depot',
      near: '33.01, -96.69',
      within: 805,
    });
    const client = new QueryClient();
    await client.fetchQuery(locationListQuery(params));
    await exportLocationList(params)();
    const filters = {
      kind: 'Intersection',
      areaLayerId: 'beats',
      areaCode: '11',
      streetNumberFrom: 1400,
      streetNumberTo: 1499,
      crossStreetContains: 'K Ave',
      placeName: 'Depot',
      nearLatitude: 33.01,
      nearLongitude: -96.69,
      radiusMeters: 805,
      sort: 'distance',
      descending: false,
    };
    expect(sent.map((s) => s.url.replace(/^.*\/locations/, ''))).toEqual(['/search', '/export']);
    expect(sent[0]?.body).toEqual({ ...filters, page: 1, pageSize: 50 });
    expect(sent[1]?.body).toEqual(filters);
  });

  it('sorts by the distance only from a point: a kept sort without one falls back', () => {
    expect(withDefaults({ sort: 'distance', desc: false })).toMatchObject({ sort: 'num' });
    expect(withDefaults({ near: '33.01, -96.69', within: 805, sort: 'city', desc: false })).toMatchObject({
      sort: 'city',
      desc: false,
    });
  });
});
