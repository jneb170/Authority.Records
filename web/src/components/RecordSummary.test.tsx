// The cells of a record's header (roadmap 4.13): what a warning and a picture say to somebody who sees neither.
import { render, screen } from '@testing-library/react';
import { axe } from 'vitest-axe';
import { RecordSummary } from './RecordSummary';

it('says a warning in words, not only by its mark and color, and names the picture', async () => {
  const { container } = render(
    <RecordSummary
      cells={[
        { label: 'Who', lines: ['Doe, John'], image: { src: '/m/1', alt: 'Mugshot of Doe, John' } },
        {
          label: 'What',
          lines: ['1 charge'],
          notes: ['Taken to jail', { flag: 'Past the limit', text: 'Magistrate: 2 h ago', tone: 'past' }],
        },
        { label: 'Where', loading: true },
      ]}
    />,
  );
  expect(screen.getAllByRole('term').map((t) => t.textContent)).toEqual(['Who', 'What', 'Where']);
  expect(screen.getByRole('img', { name: 'Mugshot of Doe, John' })).toBeInTheDocument();
  expect(screen.getByText('Past the limit:').closest('dd')).toHaveTextContent('Past the limit: Magistrate: 2 h ago');
  expect(screen.getByText('Loading…')).toHaveAttribute('aria-busy', 'true');
  expect((await axe(container)).violations).toEqual([]);
});
