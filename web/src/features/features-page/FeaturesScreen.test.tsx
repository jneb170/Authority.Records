// The public features page: what it leads with, what it must not say, and that its pictures and tables can be read
// without seeing them.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import { axe } from 'vitest-axe';
import { signInOptionsQuery, type SignInOptions } from '../../auth/session';
import { FeaturesLink } from './FeaturesLink';
import { FeaturesScreen } from './FeaturesScreen';
import { pictures } from './pictures';

vi.mock('@tanstack/react-router', () => ({
  Link: ({
    to,
    params = {},
    children,
    className,
  }: {
    to: string;
    params?: Record<string, string>;
    children: React.ReactNode;
    className?: string;
  }) => (
    <a href={to.replace(/\$(\w+)/g, (_, name: string) => params[name] ?? '')} className={className} data-in-app>
      {children}
    </a>
  ),
}));

describe('the features page', () => {
  it('leads with one app on a computer and a phone, then the role, and passes axe', async () => {
    const { container } = render(<FeaturesScreen />);

    expect(screen.getByRole('heading', { level: 1, name: 'One app, desk to street' })).toHaveFocus();
    expect(screen.getAllByRole('heading', { level: 2 })[0]).toHaveTextContent('Screens that fit the role');
    expect(screen.getAllByRole('img').slice(0, 2)).toEqual([
      screen.getByAltText(pictures.reportDesk.alt),
      screen.getByAltText(pictures.reportPhone.alt),
    ]);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('has a section on the page for every entry of its contents', () => {
    const { container } = render(<FeaturesScreen />);

    const entries = within(screen.getByRole('navigation', { name: 'On this page' })).getAllByRole('link');
    expect(entries.length).toBeGreaterThan(5);
    for (const entry of entries) {
      const heading = container.querySelector(entry.getAttribute('href') ?? '');
      expect(heading?.tagName).toBe('H2');
    }
  });

  it('shows every picture it has once, at its own size', () => {
    render(<FeaturesScreen />);

    const all = Object.values(pictures);
    expect(screen.getAllByRole('img')).toHaveLength(all.length);
    for (const picture of all) {
      const image = screen.getByAltText(picture.alt);
      expect(image).toHaveAttribute('width', String(picture.width));
      expect(image).toHaveAttribute('height', String(picture.height));
    }
  });

  it("opens the demo at the site's root, outside the app, where the first page has the roles and the button", () => {
    render(<FeaturesScreen />);

    const links = screen.getAllByRole('link', { name: 'Open the demo' });
    expect(links).toHaveLength(2);
    for (const link of links) {
      expect(link).toHaveAttribute('href', '/');
      expect(link).not.toHaveAttribute('data-in-app');
    }
  });

  it('says nothing of what the app cannot do yet', () => {
    const { container } = render(<FeaturesScreen />);

    expect(container).not.toHaveTextContent(/expunction|expunge|seal(ed|ing)|offline/i);
  });
});

describe("Home's link to the features page", () => {
  function renderLink(demoSignIn: boolean) {
    const client = new QueryClient();
    client.setQueryData(signInOptionsQuery.queryKey, { demoSignIn } as SignInOptions);
    return render(
      <QueryClientProvider client={client}>
        <FeaturesLink />
      </QueryClientProvider>,
    );
  }

  it('is there with the demo, and leaves nothing behind without it', () => {
    const { unmount } = renderLink(true);
    expect(screen.getByRole('link', { name: 'See what the app does, with pictures' })).toHaveAttribute(
      'href',
      '/features',
    );
    unmount();

    expect(renderLink(false).container).toBeEmptyDOMElement();
  });
});
