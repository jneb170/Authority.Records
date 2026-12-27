// The drawing with a figure for each area: the figure under the code where there is room for both, and the codes alone
// for a layer of more areas, so a shaded area can still be found among the figures beside the drawing.
import { render, screen } from '@testing-library/react';
import { expect, it } from 'vitest';
import type { Area } from './api';
import { BoundaryDrawing, mostFigures } from './BoundaryDrawing';

const areasOf = (n: number): Area[] =>
  Array.from({ length: n }, (_, i) => {
    const west = -97 + i * 0.01;
    const east = west + 0.01;
    return {
      code: `B${i}`,
      name: `B${i}`,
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
    };
  });

it.each([
  [mostFigures, true],
  [mostFigures + 1, false],
])('writes the codes of %i areas, and their figures: %s', (n, written) => {
  const areas = areasOf(n);
  const figures = new Map(areas.map((a, i) => [a.code, { text: `${i + 100}`, share: 0.5 }]));
  render(<BoundaryDrawing areas={areas} chosen={undefined} figures={figures} label="Counts" />);
  expect(screen.getByText('B0', { selector: 'span' })).toBeInTheDocument();
  expect(screen.queryByText('100', { selector: 'span' }) !== null).toBe(written);
  // Named with its figure on the shape itself either way.
  expect(screen.getByText('B0: 100', { selector: 'title' })).toBeInTheDocument();
});
