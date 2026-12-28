// The public About page: the fictional-data notice, the way into the demo and who built it, with no accessibility violations.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { axe } from 'vitest-axe';
import { signInOptionsQuery, type SignInOptions } from '../../auth/session';
import { AboutDemoScreen } from './AboutDemoScreen';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ to, children, className }: { to: string; children: React.ReactNode; className?: string }) => (
    <a href={to} className={className}>
      {children}
    </a>
  ),
}));

function renderAbout(builtBy?: SignInOptions['builtBy'], demoRoles: SignInOptions['demoRoles'] = []) {
  const client = new QueryClient();
  client.setQueryData(signInOptionsQuery.queryKey, {
    demoSignIn: true,
    demoRoles,
    notice: 'Notice',
    noticeVersion: '1',
    noticeAcknowledgement: 'sign-in',
    builtBy,
  } as SignInOptions);
  return render(
    <QueryClientProvider client={client}>
      <AboutDemoScreen />
    </QueryClientProvider>,
  );
}

describe('the About this demo page', () => {
  it('says the data is fictional, links to the first page, and passes axe', async () => {
    const { container } = renderAbout();

    expect(screen.getByRole('heading', { level: 1, name: 'About this demo' })).toHaveFocus();
    expect(screen.getByRole('note')).toHaveTextContent('Everything here is fictional');
    expect(screen.getByRole('link', { name: 'Go to the first page' })).toHaveAttribute('href', '/account/login');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('does not promise a nightly reset, and links nowhere outside when nobody is named', () => {
    const { container } = renderAbout();

    expect(container).not.toHaveTextContent(/night/i);
    expect(screen.queryByText(/Built by/)).not.toBeInTheDocument();
    expect(screen.getAllByRole('link').map((l) => l.getAttribute('href'))).toEqual(['/features', '/account/login']);
  });

  it('tells of the choice of role only where the server offers one', () => {
    const { container, unmount } = renderAbout();
    expect(container).toHaveTextContent('Press Explore the live demo on the first page.');
    expect(container).not.toHaveTextContent('Switch role');
    unmount();

    renderAbout(undefined, [{ key: 'patrol', name: 'Patrol officer', description: 'Writes reports.' }]);
    expect(document.body).toHaveTextContent('Choose your role on the first page and press Explore the live demo.');
    expect(document.body).toHaveTextContent('Switch role');
  });

  it('names who built it, with their links, where the server does', async () => {
    const { container } = renderAbout({
      authorName: 'Jane Doe',
      linkedInUrl: 'https://www.linkedin.com/in/jane',
      websiteUrl: null,
    });

    expect(screen.getByText('Built by Jane Doe')).toBeVisible();
    expect(screen.getByRole('link', { name: 'LinkedIn' })).toHaveAttribute('href', 'https://www.linkedin.com/in/jane');
    expect(screen.queryByRole('link', { name: 'Website' })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });
});
