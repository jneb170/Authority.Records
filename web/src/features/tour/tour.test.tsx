// The guided tour: begun from the Start here panel, walked stop by stop on the screens it opens, set aside and picked
// up again, and finished. The screens here are stand-ins at the app's own addresses; the real ones are walked by
// web/e2e/demo-tour.spec.ts.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  Link,
  Outlet,
  RouterProvider,
} from '@tanstack/react-router';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { useFocusOnNavigate } from '../../layout/useFocusOnNavigate';

let user = { userId: 'visitor', isDemoUser: true } as CurrentUser;
let incidentFound = true;
let caseAnswers: Promise<void> = Promise.resolve();
let evidence: { id: string; status: string }[] = [{ id: 'bag', status: 'InStorage' }];

vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => user,
}));
vi.mock('../incidents/api', () => ({
  incidentByNumberQuery: (n: number) => ({
    queryKey: ['incidents', 'by-number', n],
    queryFn: () => (incidentFound ? Promise.resolve({ id: 'incident-1' }) : Promise.reject(new Error('not found'))),
  }),
}));
vi.mock('../cases/api', () => ({
  caseByIncidentQuery: (n: number) => ({
    queryKey: ['cases', 'by-incident', n],
    queryFn: () => caseAnswers.then(() => ({ summary: { id: 'case-1' } })),
  }),
}));
vi.mock('../arrests/api', () => ({
  arrestByNumberQuery: (n: number) => ({
    queryKey: ['arrests', 'by-number', n],
    queryFn: () => Promise.resolve({ id: 'arrest-1' }),
  }),
}));
vi.mock('../evidence/api', () => ({
  reportEvidenceQuery: (ownerType: string, ownerId: string) => ({
    queryKey: ['evidence', 'on-report', ownerType, ownerId],
    queryFn: () => Promise.resolve({ items: evidence }),
  }),
}));

import { TourGuide } from './TourGuide';
import { TourStartPanel } from './TourStartPanel';
import { stops } from './stops';
import { forgetTourProgress } from './tourProgress';

function Frame() {
  useFocusOnNavigate();
  return (
    <main>
      <Outlet />
      <TourGuide user={user} />
    </main>
  );
}

/** A stand-in screen: its heading, the parts the stops name, and a link away. */
function Page({ title, parts = [] }: { title: string; parts?: string[] }) {
  return (
    <>
      <h1 tabIndex={-1} data-page-heading>
        {title}
      </h1>
      {parts.map((id) => (
        <section key={id} aria-labelledby={id}>
          <h2 id={id}>{id}</h2>
        </section>
      ))}
      <Link to="/names">A name on the record</Link>
    </>
  );
}

function setUp(at = '/') {
  const root = createRootRoute({ component: Frame });
  const page = (path: string, title: string, parts?: string[]) =>
    createRoute({ getParentRoute: () => root, path, component: () => <Page title={title} parts={parts} /> });
  const home = createRoute({
    getParentRoute: () => root,
    path: '/',
    component: () => (
      <>
        <h1 tabIndex={-1} data-page-heading>
          Home
        </h1>
        <TourStartPanel />
      </>
    ),
  });
  const router = createRouter({
    routeTree: root.addChildren([
      home,
      page('/incoming', 'Incoming review'),
      page('/incidents/$incidentId', 'Incident', ['incident-review-heading']),
      page('/incidents/by-number/$recordNumber', 'Incident by number'),
      page('/cases/$caseId', 'Case', ['activity-title', 'filing-title']),
      page('/arrests/$arrestId', 'Arrest'),
      page('/evidence/$evidenceId', 'Evidence', ['evidence-chain-title']),
      page('/names', 'Names'),
    ]),
    history: createMemoryHistory({ initialEntries: [at] }),
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router as never} />
    </QueryClientProvider>,
  );
  return { router, ...view };
}

const bar = () => screen.getByRole('region', { name: /^Tour \d of \d/ });
const press = async (name: string | RegExp) => userEvent.click(await screen.findByRole('button', { name }));
const stored = () => JSON.parse(window.localStorage.getItem('authority.demoTour') ?? 'null') as unknown;

/** Begins the tour and presses Next until the bar says `title`. */
async function walkTo(title: string) {
  await press('Start the tour');
  for (const stop of stops) {
    await screen.findByRole('heading', { name: new RegExp(`${stop.title}$`) });
    if (stop.title === title) return;
    await press('Next');
  }
}

beforeEach(() => {
  window.localStorage.clear();
  forgetTourProgress();
  user = { userId: 'visitor', isDemoUser: true } as CurrentUser;
  incidentFound = true;
  caseAnswers = Promise.resolve();
  evidence = [{ id: 'bag', status: 'InStorage' }];
});

describe('the Start here panel', () => {
  it('is for demo visitors only, and so is the bar', async () => {
    user = { userId: 'officer', isDemoUser: false } as CurrentUser;
    window.localStorage.setItem('authority.demoTour', JSON.stringify({ status: 'on', stop: 'report' }));
    setUp();
    await screen.findByRole('heading', { name: 'Home' });
    expect(screen.queryByRole('heading', { name: 'Start here' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
  });

  it('begins the tour at the first stop, on its screen, with the focus on the bar', async () => {
    const { router, container } = setUp();
    expect(await screen.findByRole('heading', { name: 'Start here' })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    await press('Start the tour');

    await screen.findByRole('heading', { name: 'Incoming review' });
    expect(router.state.location.pathname).toBe('/incoming');
    const heading = within(bar()).getByRole('heading', { name: 'Tour 1 of 8 The call' });
    await waitFor(() => expect(heading).toHaveFocus());
    expect(heading).toHaveAccessibleDescription(stops[0].text);
    expect(within(bar()).getByRole('button', { name: 'Back' })).toBeDisabled();
    expect(stored()).toEqual({ status: 'on', stop: 'call' });
    expect((await axe(container)).violations).toEqual([]);
  });

  it('folds to one line on "Not now", with the way back in', async () => {
    setUp();
    await press('Not now');
    expect(screen.queryByRole('heading', { name: 'Start here' })).not.toBeInTheDocument();
    expect(stored()).toEqual({ status: 'dismissed', stop: 'call' });
    await press('Start the tour');
    await screen.findByRole('heading', { name: 'Incoming review' });
  });
});

describe('walking the tour', () => {
  it('opens each record by its id, and a second stop on the same screen without opening it again', async () => {
    const { router } = setUp();
    await walkTo('The report');
    await screen.findByRole('heading', { name: 'Incident' });
    expect(router.state.location.pathname).toBe('/incidents/incident-1');
    const entries = router.history.length;

    await press('Next');
    const heading = await screen.findByRole('heading', { name: 'Tour 3 of 8 The approval' });
    expect(heading).toHaveFocus();
    expect(router.history.length).toBe(entries);
    // The part the stop is about is outlined, and the outline goes with the stop.
    const review = screen.getByRole('region', { name: 'incident-review-heading' });
    await waitFor(() => expect(review).toHaveAttribute('data-tour-stop'));
    await press('Back');
    await screen.findByRole('heading', { name: 'Tour 2 of 8 The report' });
    expect(review).not.toHaveAttribute('data-tour-stop');
    expect(router.history.length).toBe(entries);
  });

  it('ends on the stop asked for last when Next is pressed again before a record is found', async () => {
    const { router } = setUp();
    await walkTo('The approval');
    let answer = () => {};
    caseAnswers = new Promise<void>((resolve) => (answer = resolve));

    await press('Next');
    await press('Next');
    await screen.findByRole('heading', { name: 'Tour 5 of 8 The arrest' });
    expect(router.state.location.pathname).toBe('/incidents/incident-1');
    // The case, the slower of the two, is found only now: it must not be the screen the visitor is left on.
    await act(async () => answer());

    await screen.findByRole('heading', { name: 'Arrest' });
    expect(router.state.location.pathname).toBe('/arrests/arrest-1');
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Tour 5 of 8 The arrest' })).toHaveFocus());
  });

  it('finds the evidence through the report it was taken in on', async () => {
    const { router } = setUp();
    await walkTo('The evidence');
    await screen.findByRole('heading', { name: 'Evidence' });
    expect(router.state.location.pathname).toBe('/evidence/bag');
    await waitFor(() =>
      expect(screen.getByRole('region', { name: 'evidence-chain-title' })).toHaveAttribute('data-tour-stop'),
    );
  });

  it('opens the report where the evidence is not found', async () => {
    evidence = [];
    const { router } = setUp();
    await walkTo('The evidence');
    await waitFor(() => expect(router.state.location.pathname).toBe('/incidents/incident-1'));
    // It is the evidence stop's screen all the same: nothing offers a way "back" to it.
    expect(within(bar()).queryByRole('button', { name: 'Show this stop' })).not.toBeInTheDocument();
  });

  it('opens a record by its number where the lookup fails, so its screen says why', async () => {
    incidentFound = false;
    const { router } = setUp();
    await walkTo('The report');
    await screen.findByRole('heading', { name: 'Incident by number' });
    expect(router.state.location.pathname).toBe('/incidents/by-number/10000');
  });

  it('offers the way back to a visitor who wandered off, and knows the screen again after Back', async () => {
    const { router } = setUp();
    await walkTo('The report');
    await screen.findByRole('heading', { name: 'Incident' });
    expect(within(bar()).queryByRole('button', { name: 'Show this stop' })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('link', { name: 'A name on the record' }));
    await screen.findByRole('heading', { name: 'Names' });
    expect(within(bar()).getByRole('button', { name: 'Show this stop' })).toBeInTheDocument();

    act(() => router.history.back());
    await screen.findByRole('heading', { name: 'Incident' });
    await waitFor(() =>
      expect(within(bar()).queryByRole('button', { name: 'Show this stop' })).not.toBeInTheDocument(),
    );

    await userEvent.click(screen.getByRole('link', { name: 'A name on the record' }));
    await screen.findByRole('heading', { name: 'Names' });
    await press('Show this stop');
    await screen.findByRole('heading', { name: 'Incident' });
    expect(router.state.location.pathname).toBe('/incidents/incident-1');
  });

  it('puts the words away on "Got it" and when the focus goes into the page, and shows them at the next stop', async () => {
    setUp();
    await walkTo('The report');
    await screen.findByRole('heading', { name: 'Incident' });
    expect(within(bar()).getByText(stops[1].text)).toBeInTheDocument();

    await press('Got it');
    expect(within(bar()).queryByText(stops[1].text)).not.toBeInTheDocument();
    await press('What am I looking at?');
    expect(within(bar()).getByText(stops[1].text)).toBeInTheDocument();

    act(() => screen.getByRole('link', { name: 'A name on the record' }).focus());
    expect(within(bar()).queryByText(stops[1].text)).not.toBeInTheDocument();

    await press('Next');
    expect(await within(bar()).findByText(stops[2].text)).toBeInTheDocument();
  });

  it('says the last stop in words on the screen that is open, and finishes on Home', async () => {
    const { router } = setUp();
    await walkTo('The record of it all');
    // The stop before it opened the case, which stays.
    expect(router.state.location.pathname).toBe('/cases/case-1');
    expect(within(bar()).queryByRole('button', { name: 'Next' })).not.toBeInTheDocument();

    await press('Finish');
    expect(await screen.findByRole('heading', { name: 'You finished the guided tour.' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/');
    expect(screen.queryByRole('region', { name: /^Tour/ })).not.toBeInTheDocument();
    expect(stored()).toEqual({ status: 'done', stop: 'call' });

    await press('Take it again');
    await screen.findByRole('heading', { name: 'Tour 1 of 8 The call' });
  });
});

describe('leaving and coming back', () => {
  it('puts the bar away, gives the focus to the page, and continues from the same stop', async () => {
    const { router } = setUp();
    await walkTo('The approval');
    await press('Leave the tour');
    expect(screen.queryByRole('region', { name: /^Tour/ })).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Incident' })).toHaveFocus();
    expect(stored()).toEqual({ status: 'left', stop: 'approval' });

    await act(() => router.navigate({ to: '/' }));
    expect(await screen.findByText('You are at stop 3 of 8: The approval')).toBeInTheDocument();
    await press('Continue the tour');
    await screen.findByRole('heading', { name: 'Incident' });
    expect(within(bar()).getByRole('heading', { name: 'Tour 3 of 8 The approval' })).toBeInTheDocument();
  });

  it('is where the visitor left it in a browser opened again, as another visitor account', async () => {
    window.localStorage.setItem('authority.demoTour', JSON.stringify({ status: 'left', stop: 'arrest' }));
    user = { userId: 'another-visitor', isDemoUser: true } as CurrentUser;
    setUp();
    expect(await screen.findByText('You are at stop 5 of 8: The arrest')).toBeInTheDocument();
    await press('Start over');
    await screen.findByRole('heading', { name: 'Tour 1 of 8 The call' });
  });

  it('shows the bar at once to a visitor who was walking the tour, with the way to the stop', async () => {
    window.localStorage.setItem('authority.demoTour', JSON.stringify({ status: 'on', stop: 'arrest' }));
    setUp();
    expect(await screen.findByRole('heading', { name: 'Tour 5 of 8 The arrest' })).toBeInTheDocument();
    await press('Show this stop');
    await screen.findByRole('heading', { name: 'Arrest' });
  });
});
