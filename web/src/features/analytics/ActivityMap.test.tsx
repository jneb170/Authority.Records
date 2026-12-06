// The activity map with a stub of Google's script: it loads only on "Show map"; it fits the points and draws a
// cluster for records close together at agency zoom; a cluster zooms in when chosen, and a record (or several at one
// place) is handed to the page; a new window's points are fitted again; a load that fails says the list holds them.
import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import type { AnalyticsMapMarker, HotSpotCell } from './api';

interface Drawn {
  options: { title: string; label: string; position: { lat: number; lng: number } };
  click?: () => void;
  removed: boolean;
}
let zoom = 11;
let drawn: Drawn[] = [];
const fits: unknown[] = [];
let idle: (() => void) | undefined;
const stub = {
  Map: class {
    addListener(name: string, fn: () => void) {
      if (name === 'idle') idle = fn;
    }
    getZoom() {
      return zoom;
    }
    fitBounds(box: unknown) {
      fits.push(box);
    }
  },
  Marker: class {
    entry: Drawn;
    constructor(options: Drawn['options']) {
      this.entry = { options, removed: false };
      drawn.push(this.entry);
    }
    addListener(_name: string, fn: () => void) {
      this.entry.click = fn;
    }
    setMap(map: unknown) {
      if (map === null) this.entry.removed = true;
    }
  },
};
interface Square {
  options: {
    bounds: { north: number; south: number; east: number; west: number };
    fillOpacity: number;
    clickable: boolean;
  };
  removed: boolean;
}
let squaresDrawn: Square[] = [];
(stub as Record<string, unknown>).Rectangle = class {
  entry: Square;
  constructor(options: Square['options']) {
    this.entry = { options, removed: false };
    squaresDrawn.push(this.entry);
  }
  setMap(map: unknown) {
    if (map === null) this.entry.removed = true;
  }
};
let loadResult: () => Promise<unknown> = () => Promise.resolve(stub);
const load = vi.fn(() => loadResult());
vi.mock('../../maps/loadGoogleMaps', () => ({
  loadGoogleMaps: () => load(),
  onMapsAuthFailure: () => () => {},
  MapsKeyChangedError: class extends Error {},
}));

const { ActivityMap } = await import('./ActivityMap');

const marker = (id: string, lat: number, lng: number, recordType = 'Incident'): AnalyticsMapMarker => ({
  recordType,
  recordId: id,
  recordNumber: 1,
  label: `L-${id}`,
  lat,
  lng,
  date: '2026-11-30',
  atUtc: null,
  dateEstimated: false,
});
const near = [marker('a', 33.0199, -96.7), marker('b', 33.0203, -96.702, 'Arrest')];
const far = marker('c', 33.2, -96.4, 'Citation');

const shown = () => drawn.filter((d) => !d.removed);

beforeEach(() => {
  zoom = 11;
  drawn = [];
  squaresDrawn = [];
  fits.length = 0;
  idle = undefined;
  loadResult = () => Promise.resolve(stub);
  load.mockClear();
});

async function open(markers: AnalyticsMapMarker[], onSelect = vi.fn(), fitKey = 'Last7Days') {
  const view = render(
    <ActivityMap
      apiKey="k"
      start={{ lat: 33, lng: -96.7 }}
      markers={markers}
      label="Map"
      fitKey={fitKey}
      onSelect={onSelect}
    />,
  );
  expect(load).not.toHaveBeenCalled();
  await userEvent.click(screen.getByRole('button', { name: 'Show map' }));
  await act(async () => {
    await Promise.resolve();
  });
  act(() => idle?.());
  return { ...view, onSelect };
}

it('loads only when asked, fits the points and clusters those close together', async () => {
  await open([...near, far]);
  expect(load).toHaveBeenCalledTimes(1);
  expect(fits).toEqual([{ north: 33.2, south: 33.0199, east: -96.4, west: -96.702 }]);
  expect(shown().map((d) => [d.options.label, d.options.title])).toEqual([
    ['2', '2 records'],
    ['C', 'Citation L-c'],
  ]);
  expect(screen.getByRole('region', { name: 'Map' })).toBeInTheDocument();
});

it('zooms into a cluster, and hands a record chosen to the page', async () => {
  const { onSelect } = await open([...near, far]);
  shown()[0]?.click?.();
  expect(fits).toHaveLength(2);
  expect(onSelect).not.toHaveBeenCalled();
  shown()[1]?.click?.();
  expect(onSelect).toHaveBeenCalledWith([far]);
});

it('hands every record at one place to the page, whatever the zoom', async () => {
  const one = marker('a', 33.0199, -96.7);
  const twin = marker('a2', 33.0199, -96.7, 'Arrest');
  const { onSelect } = await open([one, twin]);
  shown()[0]?.click?.();
  expect(onSelect).toHaveBeenCalledWith([one, twin]);
});

it("fits a new window's points again, but not a layer hidden in the same window", async () => {
  const { rerender, onSelect } = await open([...near, far]);
  const props = { apiKey: 'k', start: { lat: 33, lng: -96.7 }, label: 'Map', onSelect };
  rerender(<ActivityMap {...props} markers={near} fitKey="Last7Days" />);
  expect(fits).toHaveLength(1);
  expect(shown()).toHaveLength(1);
  rerender(<ActivityMap {...props} markers={[far]} fitKey="Last90Days" />);
  expect(fits).toHaveLength(2);
});

it('says the list holds the records when the map cannot load', async () => {
  loadResult = () => Promise.reject(new Error('offline'));
  await open(near);
  expect(screen.getByText(/The map could not be loaded/)).toBeInTheDocument();
});

const cell = (south: number, west: number, count: number): HotSpotCell => ({
  south,
  west,
  north: Math.round((south + 0.0022) * 1e6) / 1e6,
  east: Math.round((west + 0.0026) * 1e6) / 1e6,
  count,
});

it('draws the hot-spot squares, shaded by count, in place of the points, and fits them', async () => {
  const onSelect = vi.fn();
  render(
    <ActivityMap
      apiKey="k"
      start={{ lat: 33, lng: -96.7 }}
      markers={near}
      heat={[cell(33.01, -96.71, 20), cell(33.02, -96.7, 5)]}
      label="Heat map"
      fitKey="heat:1"
      onSelect={onSelect}
    />,
  );
  await userEvent.click(screen.getByRole('button', { name: 'Show map' }));
  await act(async () => {
    await Promise.resolve();
  });
  act(() => idle?.());
  // The points handed in alongside are not drawn: the squares replace them.
  expect(drawn).toEqual([]);
  expect(squaresDrawn.map((s) => s.options.bounds)).toEqual([
    { north: 33.0122, south: 33.01, east: -96.7074, west: -96.71 },
    { north: 33.0222, south: 33.02, east: -96.6974, west: -96.7 },
  ]);
  // The most is the darkest; a smaller count is lighter, and a square is not a button.
  const [darkest, lighter] = squaresDrawn.map((q) => q.options.fillOpacity);
  expect(darkest).toBeCloseTo(0.75);
  expect(lighter).toBeLessThan(darkest ?? 0);
  expect(squaresDrawn.every((s) => s.options.clickable === false)).toBe(true);
  expect(fits).toEqual([{ north: 33.0222, south: 33.01, east: -96.6974, west: -96.71 }]);
});
