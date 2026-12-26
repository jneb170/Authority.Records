// The boundaries on a stub of Google's map: which shapes and codes it is given, that choosing an area leaves the view alone, and what is said when
// the map cannot be loaded.
import { render, screen, waitFor } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import { square } from './testData';

interface Polygon {
  paths: { lat: number; lng: number }[][];
  strokeWeight: number;
}
let polygons: Polygon[] = [];
let labels: string[] = [];
const fits: unknown[] = [];
class Shape<T> {
  constructor(
    private readonly drawn: T[],
    private readonly value: T,
  ) {
    drawn.push(value);
  }
  setMap() {
    this.drawn.splice(this.drawn.indexOf(this.value), 1);
  }
}
const maps = {
  Map: class {
    fitBounds(box: unknown) {
      fits.push(box);
    }
  },
  Polygon: class extends Shape<Polygon> {
    constructor(options: Polygon) {
      super(polygons, options);
    }
  },
  Marker: class extends Shape<string> {
    constructor(options: { label: { text: string } }) {
      super(labels, options.label.text);
    }
  },
  SymbolPath: { CIRCLE: 0 },
};
let load: () => Promise<unknown> = () => Promise.resolve(maps);
vi.mock('../../maps/loadGoogleMaps', () => ({
  loadGoogleMaps: () => load(),
  onMapsAuthFailure: () => () => {},
  MapsKeyChangedError: class extends Error {},
}));
const { StreetMap } = await import('./StreetMap');

beforeEach(() => {
  polygons = [];
  labels = [];
  fits.length = 0;
  load = () => Promise.resolve(maps);
});

const areas = [square('11', 0), square('12', 1)];
const map = (chosen?: string) => <StreetMap apiKey="k" areas={areas} chosen={chosen} label="Map of 2 areas" />;

it('gives each area its shape, latitude and longitude the right way round, and its code', async () => {
  const { rerender } = render(map());
  await waitFor(() => expect(polygons).toHaveLength(2));
  expect(polygons[0]?.paths[0]?.[0]).toEqual({ lat: 33, lng: -96.8 });
  expect(labels).toEqual(['11', '12']);
  expect(fits).toHaveLength(1);
  // Choosing one draws it stronger and leaves the map where the person moved it.
  rerender(map('12'));
  await waitFor(() => expect(polygons.map((p) => p.strokeWeight)).toEqual([2, 4]));
  expect(fits).toHaveLength(1);
});

it('says so when the map cannot be loaded, and that the drawing has the same', async () => {
  load = () => Promise.reject(new Error('blocked'));
  render(map());
  expect(await screen.findByText(/The drawing shows the same boundaries/)).toBeInTheDocument();
});
