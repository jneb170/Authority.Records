// The public About page: the fictional-data notice and the way into the demo, with no accessibility violations.
import { render, screen } from '@testing-library/react';
import { axe } from 'vitest-axe';
import { AboutDemoScreen } from './AboutDemoScreen';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ to, children, className }: { to: string; children: React.ReactNode; className?: string }) => (
    <a href={to} className={className}>
      {children}
    </a>
  ),
}));

describe('the About this demo page', () => {
  it('says the data is fictional, links to sign-in, and passes axe', async () => {
    const { container } = render(<AboutDemoScreen />);

    expect(screen.getByRole('heading', { level: 1, name: 'About this demo' })).toHaveFocus();
    expect(screen.getByRole('note')).toHaveTextContent('Everything here is fictional');
    expect(screen.getByRole('link', { name: 'Go to sign-in' })).toHaveAttribute('href', '/sign-in');
    expect((await axe(container)).violations).toEqual([]);
  });
});
