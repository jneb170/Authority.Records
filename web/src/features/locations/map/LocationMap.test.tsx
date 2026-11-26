import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { LocationMapSection, type LocationMapProps } from './LocationMap';
import type { PickedPlace } from './placeFields';

// A stub of the parts of google.maps the map uses; the demo and CI have no Maps key, so no real map loads in tests.
const calls: { maps: unknown[]; geocodes: unknown[]; positions: unknown[] } = { maps: [], geocodes: [], positions: [] };
const latLng = (lat: number, lng: number) => ({ lat: () => lat, lng: () => lng });
const stub = {
  Map: class {
    constructor(_el: unknown, options: unknown) {
      calls.maps.push(options);
    }
    addListener() {}
    panTo() {}
    setZoom() {}
    getBounds() {
      return undefined;
    }
  },
  Marker: class {
    constructor(options: { position?: unknown }) {
      calls.positions.push(options.position);
    }
    addListener() {}
    setPosition(p: unknown) {
      calls.positions.push(p);
    }
    getPosition() {
      return undefined;
    }
    setMap() {}
  },
  Geocoder: class {
    geocode(request: unknown) {
      calls.geocodes.push(request);
      return Promise.resolve({
        results: [
          {
            address_components: [
              { types: ['street_number'], long_name: '909', short_name: '909' },
              { types: ['route'], long_name: 'East 14th Street', short_name: 'E 14th St' },
            ],
            geometry: { location: latLng(33.0191, -96.6983) },
            formatted_address: '909 E 14th St, Plano, TX 75074, USA',
          },
        ],
      });
    }
  },
};
vi.mock('./loadGoogleMaps', () => ({ loadGoogleMaps: () => Promise.resolve(stub) }));

function renderMap(props: Partial<LocationMapProps>, key: string | null = 'browser-key') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryData(['locations', 'map-settings'], {
    mapsApiKey: key,
    startLatitude: 32.7767,
    startLongitude: -96.797,
  });
  return render(
    <QueryClientProvider client={client}>
      <LocationMapSection formId="loc" isReadOnly coordinates="" title="909 E 14th St" {...props} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  calls.maps = [];
  calls.geocodes = [];
  calls.positions = [];
});

describe('the location map', () => {
  it('is not there when the jurisdiction has no Maps key, or when a record without coordinates is read', () => {
    renderMap({ coordinates: '33.0191, -96.6983' }, null);
    expect(screen.queryByRole('heading', { name: 'Map' })).not.toBeInTheDocument();
    renderMap({ coordinates: '' });
    expect(screen.queryByRole('heading', { name: 'Map' })).not.toBeInTheDocument();
  });

  it('loads only when asked, then shows the coordinates in a labelled region', async () => {
    const { container } = renderMap({ coordinates: '33.0191, -96.6983' });
    expect(calls.maps).toHaveLength(0);
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(screen.getByRole('button', { name: 'Show map' }));
    expect(await screen.findByRole('region', { name: 'Map of 909 E 14th St' })).toBeInTheDocument();
    await waitFor(() =>
      expect(calls.maps).toEqual([expect.objectContaining({ center: { lat: 33.0191, lng: -96.6983 } })]),
    );
    expect(screen.getByRole('button', { name: 'Close map' })).toHaveAttribute('aria-expanded', 'true');
  });

  it('starts at the agency start point for a new location, and a search fills the form and says so', async () => {
    const picked: PickedPlace[] = [];
    renderMap({ isReadOnly: false, title: 'the new location', onPlace: (p) => picked.push(p) });
    await userEvent.click(screen.getByRole('button', { name: 'Pick from map' }));
    await waitFor(() =>
      expect(calls.maps).toEqual([expect.objectContaining({ center: { lat: 32.7767, lng: -96.797 } })]),
    );

    const search = screen.getByRole('searchbox', { name: 'Search for an address' });
    await userEvent.type(search, '909 east 14th plano{Enter}');
    await waitFor(() => expect(picked).toHaveLength(1));
    expect(calls.geocodes).toEqual([expect.objectContaining({ address: '909 east 14th plano' })]);
    expect(picked[0]).toMatchObject({
      lat: 33.0191,
      lng: -96.6983,
      formattedAddress: '909 E 14th St, Plano, TX 75074, USA',
    });
    expect(screen.getByText(/Address filled from the map: 909 E 14th St/)).toBeInTheDocument();
  });

  it('keeps Escape in its search box, away from the record shortcuts on window', async () => {
    const onWindowKey = vi.fn();
    window.addEventListener('keydown', onWindowKey);
    renderMap({ isReadOnly: false, onPlace: () => undefined });
    await userEvent.click(screen.getByRole('button', { name: 'Pick from map' }));
    await userEvent.type(screen.getByRole('searchbox', { name: 'Search for an address' }), 'x{Escape}');
    expect(onWindowKey.mock.calls.some(([e]) => (e as KeyboardEvent).key === 'Escape')).toBe(false);
    window.removeEventListener('keydown', onWindowKey);
  });
});
