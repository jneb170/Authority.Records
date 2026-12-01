// The report chart: one series whose bars are drawn to scale from the largest, each with its figure at the tip, a
// zero or a figure there is none of drawn as no bar (never a sliver), and a bar a link only where a drill-down is given.
import type { ReactNode } from 'react';
import { render, screen, within } from '@testing-library/react';
import { expect, it } from 'vitest';
import { axe } from 'vitest-axe';
import { BarChart, type BarItem } from './BarChart';

const link = ({ className, children }: { className: string; children: ReactNode }) => (
  <a href="/app/reports/standard/x/rows" className={className}>
    {children}
  </a>
);

const items: BarItem[] = [
  { key: 'a', label: 'Violent crime', value: 2, text: '2', link },
  { key: 'b', label: 'Property crime', value: 4, text: '4', link },
  { key: 'c', label: 'Other Group A offenses', value: 0, text: '0' },
  { key: 'd', label: 'Not counted', value: null, text: 'n/a' },
];

it('draws each bar to scale with its figure, and a link only where the rows can be listed', async () => {
  const { container } = render(
    <BarChart title="Offenses by FBI category" subtitle="The table holds every figure." items={items} />,
  );
  expect(screen.getByRole('figure')).toHaveTextContent('Offenses by FBI category');
  const widths = [...container.querySelectorAll<HTMLElement>('[style]')].map((el) => el.style.width);
  // The largest is the whole scale; a zero and an n/a draw no bar at all.
  expect(widths).toEqual(['50%', '100%']);
  const [violent, , other, none] = screen.getAllByRole('listitem') as [
    HTMLElement,
    HTMLElement,
    HTMLElement,
    HTMLElement,
  ];
  expect(within(violent).getByRole('link', { name: 'Violent crime 2, list the records counted' })).toBeInTheDocument();
  expect(within(other).queryByRole('link')).toBeNull();
  expect(within(none).getByText('n/a')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});

it('draws no bar when nothing was counted', () => {
  const { container } = render(
    <BarChart title="Arrests by charge" items={[{ key: 'a', label: 'Theft', value: 0, text: '0' }]} />,
  );
  expect(container.querySelectorAll('[style]')).toHaveLength(0);
});
