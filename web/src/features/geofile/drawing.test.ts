import { boxOf, labelPoint, pathOf, projection, sheet } from './drawing';
import { square } from './testData';

const whole = { south: 33, west: -96.8, north: 33.1, east: -96.7 };

it('draws north up and west left, inside the sheet', () => {
  const box = boxOf([square('1', 0).box, null, square('2', 1).box]);
  expect(box).toEqual({ south: 33, west: -96.8, north: 33.1, east: expect.closeTo(-96.6, 6) as number });
  const project = projection(box ?? whole);
  const [left, top] = project(-96.8, 33.1);
  const [right, bottom] = project(-96.6, 33);
  expect(left).toBeLessThan(right);
  expect(top).toBeLessThan(bottom);
  for (const [value, most] of [
    [left, sheet.width],
    [right, sheet.width],
    [top, sheet.height],
    [bottom, sheet.height],
  ] as const) {
    expect(value).toBeGreaterThanOrEqual(0);
    expect(value).toBeLessThanOrEqual(most);
  }
  expect(boxOf([null, undefined])).toBeUndefined();
});

it('one path holds every ring of an area; an area of address ranges has none', () => {
  const project = projection(whole);
  expect(pathOf(square('1', 0), project)?.match(/M/g)).toHaveLength(1);
  expect(pathOf({ geometry: null }, project)).toBeUndefined();
});

it('the code stands inside an area that bends round another, where the middle of its box is outside', () => {
  // A U: two arms and a floor. The middle of the box lies in the gap.
  const u = [
    [0, 0],
    [10, 0],
    [10, 10],
    [8, 10],
    [8, 2],
    [2, 2],
    [2, 10],
    [0, 10],
    [0, 0],
  ];
  const at = labelPoint({
    geometry: { type: 'MultiPolygon', coordinates: [[u]] },
    box: { south: 0, west: 0, north: 10, east: 10 },
  });
  expect(at && (at.lat < 2 || at.lng < 2 || at.lng > 8)).toBe(true);
});
