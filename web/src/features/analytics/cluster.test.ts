// Clustering at agency zoom: nearby points are one marker at the zoom of a city, apart at street zoom, and records at
// one address stay together however far the map zooms.
import { describe, expect, it } from 'vitest';
import { bounds, clusterPoints, worldPixels } from './cluster';

const a = { id: 'a', lat: 33.0199, lng: -96.7 };
const b = { id: 'b', lat: 33.0203, lng: -96.702 };
const c = { id: 'c', lat: 33.1, lng: -96.6 };
const sameAsA = { id: 'a2', lat: 33.0199, lng: -96.7 };

describe('clusterPoints', () => {
  it('groups points close on screen at agency zoom, and keeps distant ones apart', () => {
    const clusters = clusterPoints([a, b, c], 11);
    expect(clusters).toHaveLength(2);
    expect(clusters.find((x) => x.points.length === 2)?.points.map((p) => p.id)).toEqual(['a', 'b']);
  });

  it('separates them at street zoom, but keeps records at one place together', () => {
    const clusters = clusterPoints([a, b, sameAsA], 18);
    expect(clusters.map((x) => x.points.map((p) => p.id))).toEqual([['a', 'a2'], ['b']]);
  });

  it('places a cluster at the mean of its points', () => {
    const [only] = clusterPoints([a, b], 5);
    expect(only?.lat).toBeCloseTo((a.lat + b.lat) / 2, 6);
    expect(only?.lng).toBeCloseTo((a.lng + b.lng) / 2, 6);
  });

  it('returns nothing for no points', () => expect(clusterPoints([], 12)).toEqual([]));
});

it('projects to Web Mercator', () => {
  expect(worldPixels({ lat: 0, lng: 0 }, 0)).toEqual({ x: 128, y: 128 });
  expect(worldPixels({ lat: 0, lng: 180 }, 1).x).toBe(512);
});

it('bounds every point', () => {
  expect(bounds([a, c])).toEqual({ north: 33.1, south: 33.0199, east: -96.6, west: -96.7 });
  expect(bounds([])).toBeUndefined();
});
