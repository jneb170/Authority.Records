// The activity map on the agency's own boundaries: records near each other are one mark with their count, a mark of one
// record carries its type's letter, choosing a mark hands over its records, and the hot-spot squares are drawn in the
// records' place with their counts.
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Area } from '../geofile/api';
import type { AnalyticsMapMarker } from './api';
import { BeatMap, markName, marksOf } from './BeatMap';

const square = (code: string, west: number, east: number): Area => ({
  code,
  name: `Beat ${code}`,
  parentCode: null,
  addressRanges: 0,
  box: { south: 33, north: 33.1, west, east },
  geometry: {
    type: 'MultiPolygon',
    coordinates: [
      [
        [
          [west, 33],
          [east, 33],
          [east, 33.1],
          [west, 33.1],
          [west, 33],
        ],
      ],
    ],
  },
});
const areas = [square('11', -96.8, -96.7), square('12', -96.7, -96.6)];

const marker = (recordType: string, n: number, lat: number, lng: number): AnalyticsMapMarker => ({
  recordType,
  recordId: `${recordType}-${n}`,
  recordNumber: n,
  label: `${recordType === 'Incident' ? '26-00000' : 'AR-2026-00000'}${n}`,
  lat,
  lng,
  date: '2026-12-01',
  atUtc: null,
  dateEstimated: false,
});

it('makes one mark of records in a cell, and joins two marks that stand either side of a grid line', () => {
  const flat = (lng: number, lat: number): [number, number] => [lng, lat];
  const at = (x: number, y: number, n: number) => marker('Incident', n, y, x);
  // Cells of 100: the first two share one; the third is in the next cell but 20 away from them; the fourth is far.
  const marks = marksOf([at(80, 50, 1), at(90, 50, 2), at(105, 50, 3), at(450, 450, 4)], flat, 100);
  expect(marks.map((m) => m.points.map((p) => p.recordNumber))).toEqual([[1, 2, 3], [4]]);
  expect(marks[0]?.x).toBeCloseTo((80 + 90 + 105) / 3);
});

it('leaves no two marks whose targets meet, however the records lie', () => {
  const flat = (lng: number, lat: number): [number, number] => [lng, lat];
  // A fixed sequence (a linear congruential generator), so a failure repeats.
  let seed = 7;
  const next = () => (seed = (seed * 1103515245 + 12345) % 2147483648) / 2147483648;
  for (let layout = 0; layout < 200; layout++) {
    const records = Array.from({ length: 40 }, (_, i) => marker('Incident', i, next() * 750, next() * 1000));
    const marks = marksOf(records, flat, 75);
    expect(marks.flatMap((m) => m.points)).toHaveLength(40);
    const met = marks.flatMap((a, i) =>
      marks.slice(i + 1).filter((b) => Math.abs(a.x - b.x) < 75 && Math.abs(a.y - b.y) < 75),
    );
    expect(met).toEqual([]);
  }
});

it('keeps the beats in view when a record lies far away, and counts it under the drawing', () => {
  const label = 'Drawing of 2 records over Patrol beats';
  const near = marker('Incident', 1, 33.05, -96.75);
  const width = () => {
    const path =
      screen
        .getByRole('img', { name: new RegExp(`^${label}`) })
        .querySelector('path')
        ?.getAttribute('d') ?? '';
    const xs = [...path.matchAll(/[ML]([\d.]+) /g)].map((m) => Number(m[1]));
    return Math.max(...xs) - Math.min(...xs);
  };
  const { rerender } = render(<BeatMap areas={areas} markers={[near]} label={label} onSelect={() => {}} />);
  const alone = width();
  // An arrest in Houston.
  rerender(
    <BeatMap areas={areas} markers={[near, marker('Arrest', 2, 29.76, -95.37)]} label={label} onSelect={() => {}} />,
  );
  expect(width()).toBe(alone);
  expect(screen.getByRole('img', { name: `${label}, 1 of them too far away to draw` })).toBeInTheDocument();
  expect(screen.getAllByRole('button')).toHaveLength(1);
  expect(
    screen.getByText('1 record lies too far from the boundaries to draw; the list below has it.'),
  ).toBeInTheDocument();
});

it('names a mark by its record, or by how many of each type it holds', () => {
  expect(markName([marker('Incident', 1, 33, -96.7)])).toBe('Incident 26-000001');
  expect(
    markName([marker('Incident', 1, 33, -96.7), marker('Incident', 2, 33, -96.7), marker('Arrest', 3, 33, -96.7)]),
  ).toBe('3 records: 2 incidents, 1 arrest');
});

it('draws the records over the beats and hands over the records of the mark chosen', async () => {
  const user = userEvent.setup();
  const onSelect = vi.fn();
  const near = [marker('Incident', 1, 33.05, -96.75), marker('Arrest', 2, 33.0501, -96.7501)];
  const far = marker('Incident', 3, 33.05, -96.62);
  const { container } = render(
    <BeatMap
      areas={areas}
      markers={[...near, far]}
      label="Drawing of 3 records over Patrol beats"
      onSelect={onSelect}
    />,
  );
  expect(screen.getByRole('img', { name: 'Drawing of 3 records over Patrol beats' })).toBeInTheDocument();
  const one = screen.getByRole('button', { name: 'Incident 26-000003' });
  expect(one).toHaveTextContent('I');
  const two = screen.getByRole('button', { name: '2 records: 1 incident, 1 arrest' });
  expect(two).toHaveTextContent('2');
  await user.click(two);
  expect(onSelect).toHaveBeenCalledWith(near);
  expect(two).toHaveAttribute('aria-pressed', 'true');
  expect(one).toHaveAttribute('aria-pressed', 'false');
  expect((await axe(container)).violations).toEqual([]);
});

it('draws the hot-spot squares in place of the records, each with its count, and hands over the one chosen', async () => {
  const onSelectCell = vi.fn();
  const { container } = render(
    <BeatMap
      areas={areas}
      markers={[]}
      heat={[
        { south: 33.02, west: -96.78, north: 33.06, east: -96.74, count: 12 },
        { south: 33.02, west: -96.68, north: 33.06, east: -96.64, count: 5 },
      ]}
      label="Drawing of 2 hot-spot squares over Patrol beats"
      onSelect={() => {}}
      chosenCell={{ south: 33.02, west: -96.68, north: 33.06, east: -96.64, count: 5 }}
      onSelectCell={onSelectCell}
    />,
  );
  const twelve = screen.getByRole('button', { name: '12 records in this square: press to list them' });
  const five = screen.getByRole('button', { name: '5 records in this square: press to list them' });
  expect(screen.getAllByRole('button')).toEqual([twelve, five]);
  expect(twelve).toHaveTextContent('12');
  expect(five).toHaveAttribute('aria-pressed', 'true');
  await userEvent.click(twelve);
  expect(onSelectCell).toHaveBeenCalledWith(expect.objectContaining({ count: 12 }));
  expect((await axe(container)).violations).toEqual([]);
});
