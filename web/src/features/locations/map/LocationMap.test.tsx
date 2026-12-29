import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import { useState } from 'react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { LocationMapSection, type LocationMapProps } from './LocationMap';
import type { PickedPlace } from './placeFields';

// A stub of the parts of google.maps the map uses; the demo and CI have no Maps key, so no real map loads in tests.
const calls: { maps: unknown[]; geocodes: unknown[]; positions: unknown[]; pans: unknown[] } = {
  maps: [],
  geocodes: [],
  positions: [],
  pans: [],
};
// Listeners the map registers, so a test can click the map as a user would.
const listeners: Record<string, (e: unknown) => void> = {};
let markerAt: { lat: () => number; lng: () => number } | undefined;
const latLng = (lat: number, lng: number) => ({ lat: () => lat, lng: () => lng });
const stub = {
  Map: class {
    constructor(_el: unknown, options: unknown) {
      calls.maps.push(options);
    }
    addListener(name: string, fn: (e: unknown) => void) {
      listeners[`map:${name}`] = fn;
    }
    panTo(p: unknown) {
      calls.pans.push(p);
    }
    setZoom() {}
    getBounds() {
      return undefined;
    }
  },
  Marker: class {
    constructor(options: { position?: unknown }) {
      calls.positions.push(options.position);
    }
    addListener(name: string, fn: (e: unknown) => void) {
      listeners[`marker:${name}`] = fn;
    }
    setPosition(p: { lat: number | (() => number); lng: number | (() => number) } | null) {
      calls.positions.push(p);
      if (!p) {
        markerAt = undefined;
        return;
      }
      const lat = typeof p.lat === 'function' ? p.lat() : p.lat;
      const lng = typeof p.lng === 'function' ? p.lng() : p.lng;
      markerAt = latLng(lat, lng);
    }
    getPosition() {
      return markerAt;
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
            geometry: { location: latLng(33.0191, -96.6983), location_type: 'RANGE_INTERPOLATED' },
            formatted_address: '909 E 14th St, Plano, TX 75074, USA',
          },
        ],
      });
    }
  },
};
let loadResult: () => Promise<unknown> = () => Promise.resolve(stub);
let authFailure: (() => void) | undefined;
const load = vi.fn(() => loadResult());
vi.mock('../../../maps/loadGoogleMaps', () => ({
  loadGoogleMaps: () => load(),
  onMapsAuthFailure: (fn: () => void) => {
    authFailure = fn;
    return () => undefined;
  },
  MapsKeyChangedError: class extends Error {},
}));

function renderMap(props: Partial<LocationMapProps>, key: string | null = 'browser-key') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryData(['map-settings'], {
    mapsApiKey: key,
    startLatitude: 32.7767,
    startLongitude: -96.797,
  });
  const ui = (p: Partial<LocationMapProps>) => (
    <QueryClientProvider client={client}>
      <LocationMapSection formId="loc" isReadOnly point={undefined} fillsAddress title="909 E 14th St" {...p} />
    </QueryClientProvider>
  );
  const result = render(ui(props));
  return { ...result, rerenderWith: (p: Partial<LocationMapProps>) => result.rerender(ui({ ...props, ...p })) };
}

beforeEach(() => {
  calls.maps = [];
  calls.geocodes = [];
  calls.positions = [];
  calls.pans = [];
  markerAt = undefined;
  loadResult = () => Promise.resolve(stub);
  authFailure = undefined;
  load.mockClear();
});

describe('the location map', () => {
  it('is not there when the jurisdiction has no Maps key, or when a record without coordinates is read', () => {
    renderMap({ point: { lat: 33.0191, lng: -96.6983 } }, null);
    expect(screen.queryByRole('heading', { name: 'Map' })).not.toBeInTheDocument();
    renderMap({ point: undefined });
    expect(screen.queryByRole('heading', { name: 'Map' })).not.toBeInTheDocument();
  });

  it('loads only when asked, then shows the coordinates in a labelled region', async () => {
    const { container } = renderMap({ point: { lat: 33.0191, lng: -96.6983 } });
    // Nothing is fetched from Google (the key, the user's address) until the map is opened.
    expect(load).not.toHaveBeenCalled();
    expect(calls.maps).toHaveLength(0);
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(screen.getByRole('button', { name: 'Show map' }));
    expect(await screen.findByRole('region', { name: 'Map of 909 E 14th St' })).toBeInTheDocument();
    await waitFor(() =>
      expect(calls.maps).toEqual([
        // One finger scrolls the page past the map; two move it (roadmap 1.23 D19).
        expect.objectContaining({ center: { lat: 33.0191, lng: -96.6983 }, gestureHandling: 'cooperative' }),
      ]),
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
      source: 'Geocoder',
      quality: 'Interpolated',
      formattedAddress: '909 E 14th St, Plano, TX 75074, USA',
    });
    expect(screen.getByText(/Address filled from the map: 909 E 14th St/)).toBeInTheDocument();
  });

  it('says that only the coordinates were filled for a kind that has no address', async () => {
    renderMap({ isReadOnly: false, fillsAddress: false, onPlace: () => undefined });
    await userEvent.click(screen.getByRole('button', { name: 'Pick from map' }));
    await waitFor(() => expect(calls.maps).toHaveLength(1));
    await userEvent.type(screen.getByRole('searchbox', { name: 'Search for an address' }), '909 e 14th{Enter}');
    expect(await screen.findByText(/^Coordinates filled from the map/)).toBeInTheDocument();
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

  it('lets Escape elsewhere in the map section reach the record shortcuts', async () => {
    const onWindowKey = vi.fn();
    window.addEventListener('keydown', onWindowKey);
    renderMap({ isReadOnly: false, onPlace: () => undefined });
    const toggle = screen.getByRole('button', { name: 'Pick from map' });
    toggle.focus();
    await userEvent.keyboard('{Escape}');
    await userEvent.click(toggle);
    screen.getByRole('button', { name: 'Find' }).focus();
    await userEvent.keyboard('{Escape}');
    expect(onWindowKey.mock.calls.filter(([e]) => (e as KeyboardEvent).key === 'Escape')).toHaveLength(2);
    window.removeEventListener('keydown', onWindowKey);
  });

  it('moves the pin to typed coordinates once the typing pauses, and takes it off when they are cleared', async () => {
    const { rerenderWith } = renderMap({ isReadOnly: false, onPlace: () => undefined });
    await userEvent.click(screen.getByRole('button', { name: 'Pick from map' }));
    await waitFor(() => expect(calls.maps).toHaveLength(1));
    // Each keystroke that parses is a new point; only the last is sent to the map.
    rerenderWith({ point: { lat: 33.0191, lng: -9 } });
    rerenderWith({ point: { lat: 33.0191, lng: -96 } });
    rerenderWith({ point: { lat: 33.0191, lng: -96.6983 } });
    await waitFor(() => expect(calls.pans).toHaveLength(1));
    expect(calls.pans).toEqual([{ lat: 33.0191, lng: -96.6983 }]);
    rerenderWith({ point: undefined });
    await waitFor(() => expect(calls.positions.at(-1)).toBeNull());
  });

  it('opens at coordinates typed while the map was still loading', async () => {
    let arrive: (g: unknown) => void = () => undefined;
    loadResult = () => new Promise((resolve) => (arrive = resolve));
    const { rerenderWith } = renderMap({ isReadOnly: false, onPlace: () => undefined });
    await userEvent.click(screen.getByRole('button', { name: 'Pick from map' }));
    rerenderWith({ point: { lat: 33.0191, lng: -96.6983 } });
    await act(async () => arrive(stub));
    await waitFor(() =>
      expect(calls.maps).toEqual([expect.objectContaining({ center: { lat: 33.0191, lng: -96.6983 }, zoom: 17 })]),
    );
    expect(calls.positions[0]).toEqual({ lat: 33.0191, lng: -96.6983 });
  });

  it('a click on the map moves the pin and fills the form, without panning the map under the click', async () => {
    const picked: PickedPlace[] = [];
    function Host() {
      // The form writes the picked point back rounded to six decimals, as LocationFields does.
      const [point, setPoint] = useState<{ lat: number; lng: number }>();
      return (
        <LocationMapSection
          formId="loc"
          isReadOnly={false}
          point={point}
          fillsAddress
          title="the new location"
          onPlace={(p) => {
            picked.push(p);
            if (p.lat !== undefined && p.lng !== undefined)
              setPoint({ lat: Number(p.lat.toFixed(6)), lng: Number(p.lng.toFixed(6)) });
          }}
        />
      );
    }
    const client = new QueryClient();
    client.setQueryData(['map-settings'], { mapsApiKey: 'k', startLatitude: 32.7, startLongitude: -96.7 });
    render(
      <QueryClientProvider client={client}>
        <Host />
      </QueryClientProvider>,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Pick from map' }));
    await waitFor(() => expect(listeners['map:click']).toBeDefined());
    act(() => listeners['map:click']?.({ latLng: latLng(33.01914567, -96.69831234) }));
    await waitFor(() => expect(picked).toHaveLength(1));
    // Where somebody pointed, not what the geocoder made of it.
    expect(picked[0]).toMatchObject({ lat: 33.01914567, lng: -96.69831234, source: 'MapPin', quality: undefined });
    // The rounded coordinates coming back must not pan the map away from where the user clicked.
    await waitFor(() => expect(screen.getByText(/Address filled from the map/)).toBeInTheDocument());
    expect(calls.pans).toEqual([]);
  });

  it('says why the map failed under its button, which keeps focus, and Try again loads it afresh', async () => {
    loadResult = () => Promise.reject(new Error('blocked'));
    renderMap({ point: { lat: 33.0191, lng: -96.6983 } });
    const toggle = screen.getByRole('button', { name: 'Show map' });
    await userEvent.click(toggle);
    expect(await screen.findByRole('alert')).toHaveTextContent('The map could not be loaded');
    expect(toggle).toHaveFocus();

    loadResult = () => Promise.resolve(stub);
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('region', { name: 'Map of 909 E 14th St' })).toBeInTheDocument();
    await waitFor(() => expect(calls.maps).toHaveLength(1));
    expect(screen.getByRole('button', { name: 'Close map' })).toHaveFocus();
  });

  it('after Try again, Enter in the search box searches and does not submit the location form', async () => {
    loadResult = () => Promise.reject(new Error('blocked'));
    const submitted = vi.fn((e: React.FormEvent) => e.preventDefault());
    const client = new QueryClient();
    client.setQueryData(['map-settings'], { mapsApiKey: 'k', startLatitude: 32.7, startLongitude: -96.7 });
    render(
      <QueryClientProvider client={client}>
        <form onSubmit={submitted}>
          <LocationMapSection
            formId="loc"
            isReadOnly={false}
            point={undefined}
            fillsAddress
            title="x"
            onPlace={() => undefined}
          />
          <button type="submit">Save</button>
        </form>
      </QueryClientProvider>,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Pick from map' }));
    await screen.findByRole('alert');
    loadResult = () => Promise.resolve(stub);
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() => expect(calls.maps).toHaveLength(1));
    await userEvent.type(screen.getByRole('searchbox', { name: 'Search for an address' }), '909 e 14th{Enter}');
    await waitFor(() => expect(calls.geocodes).toHaveLength(1));
    expect(submitted).not.toHaveBeenCalled();
  });

  it('closing the map after a failure and opening it again tries afresh', async () => {
    loadResult = () => Promise.reject(new Error('blocked'));
    renderMap({ point: { lat: 33.0191, lng: -96.6983 } });
    await userEvent.click(screen.getByRole('button', { name: 'Show map' }));
    await screen.findByRole('alert');
    loadResult = () => Promise.resolve(stub);
    await userEvent.click(screen.getByRole('button', { name: 'Close map' }));
    await userEvent.click(screen.getByRole('button', { name: 'Show map' }));
    expect(await screen.findByRole('region', { name: 'Map of 909 E 14th St' })).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it("says so when Google refuses the jurisdiction's key after loading", async () => {
    renderMap({ point: { lat: 33.0191, lng: -96.6983 } });
    await userEvent.click(screen.getByRole('button', { name: 'Show map' }));
    await waitFor(() => expect(authFailure).toBeDefined());
    act(() => authFailure?.());
    expect(await screen.findByRole('alert')).toHaveTextContent("Google refused this jurisdiction's Maps key");
    // Loading again would reuse the refused key, so only a reload is offered.
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Reload the page' })).toBeInTheDocument();
  });
});
