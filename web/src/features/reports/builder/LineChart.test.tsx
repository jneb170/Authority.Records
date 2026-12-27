// The line chart: one series named by its title, a marker for each figure there is, a gap (never a zero) where there is
// none, each marker with a figure to list a control named by its period and figure, and a tooltip on hover or focus.
import type { ReactNode } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { LineChart } from './LineChart';

const button =
  (onPress: () => void) =>
  ({ className, children, label }: { className: string; children: ReactNode; label: string }) => (
    <button type="button" className={className} aria-label={label} onClick={onPress}>
      {children}
    </button>
  );

it('draws a marker per figure, breaks at n/a, and lists a figure on its marker', async () => {
  const opened = vi.fn();
  const user = userEvent.setup();
  const { container } = render(
    <LineChart
      title="Incidents by period"
      points={[
        { key: '1', label: 'January 2026', value: 4, text: '4', link: button(() => opened('1')) },
        { key: '2', label: 'February 2026', value: null, text: 'n/a' },
        { key: '3', label: 'March 2026', value: 0, text: '0' },
        { key: '4', label: 'April 2026', value: 8, text: '8', link: button(() => opened('4')) },
      ]}
    />,
  );
  expect(screen.getByText('Incidents by period')).toBeInTheDocument();
  // n/a is a gap: two segments, and no marker for it.
  expect(container.querySelectorAll('polyline')).toHaveLength(2);
  expect(screen.queryByText(/February 2026/)).toBeNull();
  expect(screen.getByText('March 2026: 0')).toBeInTheDocument();
  await user.click(screen.getByRole('button', { name: 'April 2026: 8, list the records counted' }));
  expect(opened).toHaveBeenCalledWith('4');
  // Focus shows the tooltip; the scale reads from 0 to the largest figure.
  await user.click(screen.getByRole('button', { name: /January 2026/ }));
  expect(container.querySelector('[aria-hidden="true"] strong')?.textContent).toBe('4');
  expect(screen.getAllByText('8').length).toBeGreaterThan(0);
  expect((await axe(container)).violations).toEqual([]);
});

it('shares a scale given by small multiples', () => {
  render(<LineChart small title="Open" max={20} points={[{ key: '1', label: 'Jan', value: 2, text: '2' }]} />);
  expect(screen.getByText('20')).toBeInTheDocument();
});

it('makes the markers marks only past 40 points, leaving the records to the table', () => {
  const points = Array.from({ length: 41 }, (_, i) => ({
    key: String(i),
    label: `Day ${i + 1}`,
    value: i,
    text: String(i),
    link: button(() => undefined),
  }));
  const { container } = render(<LineChart title="Incidents by day" points={points} />);
  expect(screen.queryAllByRole('button')).toHaveLength(0);
  expect(container.querySelector('ol')).toHaveAttribute('aria-hidden', 'true');
});

it('draws the same figures a period earlier behind the series, each named in a legend, and passes axe', async () => {
  const user = userEvent.setup();
  const { container } = render(
    <LineChart
      title="Offenses by month"
      name="Last 12 months"
      points={[
        { key: '1', label: 'Oct 2026', value: 4, text: '4' },
        { key: '2', label: 'Nov 2026', value: 6, text: '6' },
        { key: '3', label: 'Dec 2026', value: 2, text: '2' },
      ]}
      earlier={{
        name: 'The 12 months before',
        points: [
          { value: null, text: 'n/a' },
          { value: 9, text: '9' },
          { value: 3, text: '3' },
        ],
      }}
    />,
  );
  // Each series is named beside a sample of its mark: neither is told by colour alone.
  expect(screen.getAllByRole('listitem').map((li) => li.textContent)).toEqual(
    expect.arrayContaining(['Last 12 months', 'The 12 months before']),
  );
  // One line each; the earlier one starts where it has a figure and has no markers of its own.
  expect(container.querySelectorAll('polyline')).toHaveLength(2);
  expect(screen.getByText('Nov 2026: 6, the 12 months before 9')).toBeInTheDocument();
  expect(screen.getByText('Oct 2026: 4, the 12 months before n/a')).toBeInTheDocument();
  // The scale reaches the larger of the two series.
  expect(screen.getAllByText('9').length).toBeGreaterThan(0);
  await user.hover(screen.getByText('Nov 2026: 6, the 12 months before 9'));
  expect(screen.getByText('The 12 months before: 9')).toBeInTheDocument();
  expect((await axe(container)).violations).toEqual([]);
});
