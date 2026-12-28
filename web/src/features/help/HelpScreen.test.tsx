import type { ReactNode } from 'react';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { Permissions } from '../../auth/permissions';
import { visibleNavigation } from '../../layout/navigation';
import { forgetScreen, noteScreen } from './cameFrom';
import { helpTasks } from './guides';
import { HelpScreen } from './HelpScreen';
import { HelpTaskScreen } from './HelpTaskScreen';

let permissions: string[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params, ...rest }: { children: ReactNode; to: string; params?: Record<string, string> }) => (
    <a {...rest} href={`/app${to.replace(/\$(\w+)/g, (_, key: string) => params?.[key] ?? '')}`}>
      {children}
    </a>
  ),
}));
vi.mock('../../auth/session', () => ({ useCurrentUser: () => ({ userId: 'me', permissions }) }));
vi.mock('../../layout/menuSections', () => ({ useMenuSections: () => visibleNavigation(permissions, false) }));

const officer = [
  Permissions.recordsRead,
  Permissions.incidentRead,
  Permissions.incidentWrite,
  Permissions.citationRead,
  Permissions.citationWrite,
];
const everything = Object.values(Permissions);

afterEach(forgetScreen);

describe('HelpScreen', () => {
  it('lists an officer’s tasks by topic, each a link to its page, and keeps the rest behind one line', async () => {
    permissions = officer;
    const { container } = render(<HelpScreen />);
    expect(screen.getByRole('heading', { level: 1, name: 'Help' })).toBeInTheDocument();
    const work = screen.getByRole('region', { name: 'Your work' });
    expect(
      within(work)
        .getAllByRole('heading', { level: 3 })
        .map((h) => h.textContent),
    ).toEqual(['The basics', 'Incident reports', 'Citations, arrests and field contacts']);
    expect(within(work).getByRole('link', { name: 'Write a citation' })).toHaveAttribute(
      'href',
      '/app/help/officer-write-a-citation',
    );
    expect(within(work).queryByRole('link', { name: 'Record an arrest' })).not.toBeInTheDocument();
    expect(within(work).queryByRole('link', { name: 'Add a user' })).not.toBeInTheDocument();

    const others = screen.getByText('Other help', { selector: 'summary' }).closest('details');
    expect(others).not.toHaveAttribute('open');
    expect(within(others as HTMLElement).getByText('Add a user')).toBeInTheDocument();
    // Every task is on the page once, whoever reads it.
    expect(screen.getAllByRole('link', { hidden: true })).toHaveLength(helpTasks.length);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('keeps behind "Other help" only what the menu does not show the person', () => {
    permissions = everything;
    render(<HelpScreen />);
    // Two entries wait for the demo or for a setting of the agency, which this menu has neither of.
    expect(screen.getByText('Other help', { selector: 'summary' })).toHaveTextContent('2 tasks');
    expect(
      within(screen.getByRole('region', { name: 'Your work' })).getByRole('link', { name: 'Add a user' }),
    ).toBeVisible();
  });

  it('offers first the tasks of the screen the person came from', () => {
    permissions = officer;
    noteScreen('/citations/new', {});
    render(<HelpScreen />);
    const from = screen.getByRole('region', { name: /^On Citations/ });
    expect(
      within(from)
        .getAllByRole('link')
        .map((a) => a.textContent),
    ).toEqual(['Write a citation']);
  });

  it('finds a task by a word, among every task, and says how many', () => {
    permissions = officer;
    render(<HelpScreen />);
    // On the page before the search: a screen reader says what changes in it.
    const status = screen.getByRole('status');
    expect(status).toBeEmptyDOMElement();
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search help' }), { target: { value: 'merge' } });
    expect(status).toHaveTextContent('1 task');
    const results = screen.getByRole('region', { name: 'Search results' });
    expect(within(results).getByRole('link', { name: 'Merge duplicate names' })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Your work' })).not.toBeInTheDocument();

    fireEvent.change(screen.getByRole('searchbox', { name: 'Search help' }), { target: { value: 'zebra' } });
    expect(status).toHaveTextContent('Nothing in Help has those words');
    expect(screen.queryByRole('region', { name: 'Search results' })).not.toBeInTheDocument();
  });
});

describe('HelpTaskScreen', () => {
  it('shows one task: its steps with screen labels in bold, what else to know, and the way to its screen', async () => {
    permissions = officer;
    const { container } = render(<HelpTaskScreen address="officer-submit-for-review" />);
    expect(screen.getByRole('heading', { level: 1, name: 'Submit a report for review' })).toBeInTheDocument();
    expect(
      within(screen.getByRole('navigation', { name: 'Breadcrumb' })).getByRole('link', { name: 'Help' }),
    ).toHaveAttribute('href', '/app/help');
    expect(screen.getAllByRole('listitem').length).toBeGreaterThan(2);
    expect(screen.getAllByText('Submit for review', { selector: 'strong' }).length).toBeGreaterThan(0);
    expect(container.textContent).not.toContain('**');
    expect(screen.getByRole('heading', { level: 2, name: 'Good to know' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open Incidents' })).toHaveAttribute('href', '/app/incidents');

    // Beside it, the officer's other tasks on incident reports, this one marked as the page.
    const beside = screen.getByRole('navigation', { name: 'Incident reports' });
    expect(within(beside).getByRole('link', { name: 'Submit a report for review' })).toHaveAttribute(
      'aria-current',
      'page',
    );
    expect(within(beside).getByRole('link', { name: 'Write the narrative' })).toBeInTheDocument();
    expect(within(beside).queryByRole('link', { name: 'Correct an incident number' })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('opens a page the host still serves by its own address', () => {
    permissions = everything;
    render(<HelpTaskScreen address="administrator-change-agency-settings" />);
    expect(screen.getByRole('link', { name: 'Open Agency Settings' })).toHaveAttribute('href', '/admin/configurations');
  });

  it('shows a task that is not the reader’s work, with no way to a screen the menu does not show them', () => {
    permissions = officer;
    render(<HelpTaskScreen address="administrator-add-a-user" />);
    expect(screen.getByRole('heading', { level: 1, name: 'Add a user' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /^Open / })).not.toBeInTheDocument();
    expect(screen.getByText('Administration', { selector: 'strong' })).toBeInTheDocument();
    expect(
      within(screen.getByRole('navigation', { name: 'Users and roles' })).getAllByRole('link').length,
    ).toBeGreaterThan(3);
  });

  it('says so when no task has the address', () => {
    render(<HelpTaskScreen address="officer-nothing" />);
    expect(screen.getByRole('heading', { level: 1, name: 'No such Help page' })).toBeInTheDocument();
  });
});
