// The frame's navigation (roadmap 1.23 D12): the sidebar above 52 rem; at 52 rem and below a modal drawer behind the
// Menu button, which focuses its first control, closes on Escape, its Close button or a followed link, gives the focus back
// to the Menu button, and makes the page behind inert.
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { axe } from 'vitest-axe';
import { afterEach, vi } from 'vitest';
import { AppFrame, DRAWER_QUERY, useCloseNavDrawer } from './AppFrame';

/** A media query list for `matchMedia`, whose answer a test can change. */
function stubMatchMedia(narrow: boolean) {
  const listeners = new Set<() => void>();
  let matches = narrow;
  vi.stubGlobal(
    'matchMedia',
    vi.fn((query: string) => ({
      get matches() {
        return query === DRAWER_QUERY && matches;
      },
      media: query,
      addEventListener: (_: string, l: () => void) => listeners.add(l),
      removeEventListener: (_: string, l: () => void) => listeners.delete(l),
    })),
  );
  return (next: boolean) => {
    matches = next;
    act(() => listeners.forEach((l) => l()));
  };
}

afterEach(() => vi.unstubAllGlobals());

/** A link that closes the drawer when followed, as AppShell's AppNavLink does, and "follows" it by changing the path. */
function NavLink({ to, onFollow }: { to: string; onFollow: (to: string) => void }) {
  const close = useCloseNavDrawer();
  return (
    <a
      href={to}
      onClick={(e) => {
        e.preventDefault();
        close();
        onFollow(to);
      }}
    >
      {to === '/incidents' ? 'Incidents' : 'Names'}
    </a>
  );
}

function Frame() {
  const [path, setPath] = useState('/');
  return (
    <AppFrame
      currentPath={path}
      header={<span>Demo PD</span>}
      nav={
        <ul>
          <li>
            <NavLink to="/incidents" onFollow={setPath} />
          </li>
          <li>
            <NavLink to="/names" onFollow={setPath} />
          </li>
        </ul>
      }
    >
      <h1>Page {path}</h1>
      <button type="button">On the page</button>
    </AppFrame>
  );
}

describe('the navigation above 52 rem', () => {
  it('is the sidebar, always shown, with no drawer', async () => {
    stubMatchMedia(false);
    render(<Frame />);
    const nav = screen.getByRole('navigation', { name: 'Primary' });
    expect(within(nav).getByRole('link', { name: 'Incidents' })).toBeVisible();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});

describe('the drawer at 52 rem and below', () => {
  it('is closed at first: no navigation until Menu opens it', () => {
    stubMatchMedia(true);
    render(<Frame />);
    expect(screen.queryByRole('navigation', { name: 'Primary' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Menu' })).toHaveAttribute('aria-expanded', 'false');
  });

  it('opens as a modal dialog and puts the focus on its first control', async () => {
    stubMatchMedia(true);
    const user = userEvent.setup();
    render(<Frame />);
    await user.click(screen.getByRole('button', { name: 'Menu' }));
    const drawer = await screen.findByRole('dialog', { name: 'Menu' });
    const nav = within(drawer).getByRole('navigation', { name: 'Primary' });
    await waitFor(() => expect(within(nav).getByRole('link', { name: 'Incidents' })).toHaveFocus());
    expect(within(drawer).getByRole('button', { name: 'Close menu' })).toBeInTheDocument();
  });

  it('makes the page behind inert while open, and not after', async () => {
    stubMatchMedia(true);
    const user = userEvent.setup();
    const { container } = render(<Frame />);
    await user.click(screen.getByRole('button', { name: 'Menu' }));
    await screen.findByRole('dialog', { name: 'Menu' });
    const hidden = (el: Element) => (el as HTMLElement).inert || el.closest('[aria-hidden="true"]') !== null;
    expect(hidden(container)).toBe(true);
    // The page's own controls are out of reach: neither a role query nor the keyboard finds them.
    expect(screen.queryByRole('button', { name: 'On the page' })).not.toBeInTheDocument();
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(hidden(container)).toBe(false);
  });

  it('closes on Escape and gives the focus back to Menu', async () => {
    stubMatchMedia(true);
    const user = userEvent.setup();
    render(<Frame />);
    const menu = screen.getByRole('button', { name: 'Menu' });
    await user.click(menu);
    await screen.findByRole('dialog', { name: 'Menu' });
    await user.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(menu).toHaveFocus());
    expect(menu).toHaveAttribute('aria-expanded', 'false');
  });

  it('closes on its Close button and gives the focus back to Menu', async () => {
    stubMatchMedia(true);
    const user = userEvent.setup();
    render(<Frame />);
    const menu = screen.getByRole('button', { name: 'Menu' });
    await user.click(menu);
    await user.click(await screen.findByRole('button', { name: 'Close menu' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    await waitFor(() => expect(menu).toHaveFocus());
  });

  it.each(['Escape', 'Close', 'the scrim'])(
    'puts the focus on Menu after %s even where opening it did not focus Menu (a tap in Safari)',
    async (how) => {
      stubMatchMedia(true);
      const user = userEvent.setup();
      render(<Frame />);
      const menu = screen.getByRole('button', { name: 'Menu' });
      // A click event with no focus move, so React Aria would give the focus back to the page itself.
      fireEvent.click(menu);
      const drawer = await screen.findByRole('dialog', { name: 'Menu' });
      expect(menu).not.toHaveFocus();
      if (how === 'Escape') await user.keyboard('{Escape}');
      else if (how === 'Close') await user.click(within(drawer).getByRole('button', { name: 'Close menu' }));
      else await user.click(drawer.parentElement?.parentElement ?? document.body);
      await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
      await waitFor(() => expect(menu).toHaveFocus());
    },
  );

  it('closes on a press outside it, which does not open it again', async () => {
    stubMatchMedia(true);
    const user = userEvent.setup();
    render(<Frame />);
    await user.click(screen.getByRole('button', { name: 'Menu' }));
    const drawer = await screen.findByRole('dialog', { name: 'Menu' });
    // The scrim beside the panel (the overlay, the panel's parent's parent): a press outside the dialog dismisses it.
    const overlay = drawer.parentElement?.parentElement;
    if (!overlay) throw new Error('the drawer has no overlay');
    await user.click(overlay);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    // Nothing reopened it.
    await new Promise((r) => setTimeout(r, 50));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Menu' })).toHaveAttribute('aria-expanded', 'false');
  });

  it('closes when a link is followed', async () => {
    stubMatchMedia(true);
    const user = userEvent.setup();
    render(<Frame />);
    await user.click(screen.getByRole('button', { name: 'Menu' }));
    const drawer = await screen.findByRole('dialog', { name: 'Menu' });
    await user.click(within(drawer).getByRole('link', { name: 'Names' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('heading', { name: 'Page /names' })).toBeInTheDocument();
  });

  it('gives way to the sidebar when the window widens while it is open', async () => {
    const widen = stubMatchMedia(true);
    const user = userEvent.setup();
    render(<Frame />);
    await user.click(screen.getByRole('button', { name: 'Menu' }));
    await screen.findByRole('dialog', { name: 'Menu' });
    widen(false);
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(screen.getByRole('navigation', { name: 'Primary' })).toBeVisible();
    expect(screen.getByRole('button', { name: 'Menu' })).toHaveAttribute('aria-expanded', 'false');
  });

  it('has no axe violations, closed or open', async () => {
    stubMatchMedia(true);
    const user = userEvent.setup();
    const { container } = render(<Frame />);
    expect((await axe(container)).violations).toEqual([]);
    await user.click(screen.getByRole('button', { name: 'Menu' }));
    const drawer = await screen.findByRole('dialog', { name: 'Menu' });
    expect((await axe(drawer)).violations).toEqual([]);
  });
});
