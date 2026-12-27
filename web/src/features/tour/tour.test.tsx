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
import { useState } from 'react';
import { vi } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { useFocusOnNavigate } from '../../layout/useFocusOnNavigate';

/** What opens every stop, as the demo's supervisor visitor holds. */
const everyStop = ['interface.review', 'incident.read', 'case.read', 'arrest.read', 'evidence.read'];
const visitor = (userId = 'visitor', permissions = everyStop) =>
  ({ userId, isDemoUser: true, permissions }) as unknown as CurrentUser;
let user = visitor();
let incidentFound = true;
let caseAnswers: Promise<void> = Promise.resolve();
/** What a screen waits for before it is drawn, as a real one waits for its code. */
let caseDrawn: Promise<void> = Promise.resolve();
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

/** A form with typing in it: leaving asks first, as the app's own forms do. */
function Form() {
  const [typed, setTyped] = useState('');
  const { status, proceed, reset } = useUnsavedGuard(typed !== '');
  return (
    <>
      <h1 tabIndex={-1} data-page-heading>
        New name
      </h1>
      <input aria-label="Last name" value={typed} onChange={(event) => setTyped(event.target.value)} />
      {status === 'blocked' && (
        <>
          <button onClick={reset}>Stay</button>
          <button onClick={proceed}>Leave the form</button>
        </>
      )}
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
      createRoute({
        getParentRoute: () => root,
        path: '/cases/$caseId',
        loader: () => caseDrawn,
        component: () => <Page title="Case" parts={['activity-title', 'filing-title']} />,
      }),
      page('/arrests/$arrestId', 'Arrest'),
      page('/evidence/$evidenceId', 'Evidence', ['evidence-chain-title']),
      page('/names', 'Names'),
      createRoute({ getParentRoute: () => root, path: '/names/new', component: Form }),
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
  user = visitor();
  incidentFound = true;
  caseAnswers = Promise.resolve();
  caseDrawn = Promise.resolve();
  evidence = [{ id: 'bag', status: 'InStorage' }];
});

describe('the Start here panel', () => {
  it('is for demo visitors only, and so is the bar', async () => {
    user = { ...visitor('officer'), isDemoUser: false };
    window.localStorage.setItem('authority.demoTour', JSON.stringify({ status: 'on', stop: 'report' }));
    setUp();
    await screen.findByRole('heading', { name: 'Home' });
    expect(screen.queryByRole('heading', { name: 'Start here' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
  });

  it.each(everyStop)('is not offered to a visitor whose role lacks %s, which a stop needs', async (lacking) => {
    user = visitor(
      'patrol',
      everyStop.filter((permission) => permission !== lacking),
    );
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

  /** At the approval, with the case, the next stop's screen, still being looked up until the returned function is called. */
  async function nextWithSlowCase() {
    const view = setUp();
    await walkTo('The approval');
    let answer = () => {};
    caseAnswers = new Promise<void>((resolve) => (answer = resolve));
    await press('Next');
    return { ...view, answer: () => act(async () => answer()) };
  }

  it('moves the bar when the next screen is found, one stop however often Next was pressed meanwhile', async () => {
    const { router, answer } = await nextWithSlowCase();
    await press('Next');
    expect(within(bar()).getByRole('heading', { name: 'Tour 3 of 8 The approval' })).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/incidents/incident-1');

    await answer();
    await screen.findByRole('heading', { name: 'Case' });
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Tour 4 of 8 The investigation' })).toHaveFocus());
  });

  it('ends on the stop asked for last: Back overtakes a Next whose record is not found yet', async () => {
    const { router, answer } = await nextWithSlowCase();
    await press('Back');
    await screen.findByRole('heading', { name: 'Tour 2 of 8 The report' });
    await answer();
    expect(router.state.location.pathname).toBe('/incidents/incident-1');
    expect(screen.getByRole('heading', { name: 'Tour 2 of 8 The report' })).toBeInTheDocument();
  });

  it('does not pull back a visitor who went elsewhere, or left, while a record was being looked up', async () => {
    const { router, answer, unmount } = await nextWithSlowCase();
    await userEvent.click(screen.getByRole('link', { name: 'A name on the record' }));
    await screen.findByRole('heading', { name: 'Names' });
    await answer();
    expect(router.state.location.pathname).toBe('/names');
    unmount();

    window.localStorage.clear();
    forgetTourProgress();
    caseAnswers = Promise.resolve();
    const again = await nextWithSlowCase();
    await press('Leave the tour');
    await again.answer();
    expect(again.router.state.location.pathname).toBe('/incidents/incident-1');
    expect(screen.queryByRole('region', { name: /^Tour/ })).not.toBeInTheDocument();
  });

  it('stays at its stop when the visitor keeps the form they were asked about, and goes on when they leave it', async () => {
    const { router } = setUp();
    await walkTo('The approval');
    await act(() => router.navigate({ to: '/names/new' }));
    await userEvent.type(await screen.findByLabelText('Last name'), 'Whit');

    await press('Next');
    await press('Stay');
    expect(router.state.location.pathname).toBe('/names/new');
    expect(within(bar()).getByRole('heading', { name: 'Tour 3 of 8 The approval' })).toBeInTheDocument();
    expect(within(bar()).getByRole('button', { name: 'Show this stop' })).toBeInTheDocument();

    // The refusal is no dead end: pressed again, and left this time.
    await press('Next');
    await press('Leave the form');
    await screen.findByRole('heading', { name: 'Case' });
    const heading = await screen.findByRole('heading', { name: 'Tour 4 of 8 The investigation' });
    await waitFor(() => expect(heading).toHaveFocus());
    await press('Next');
    await screen.findByRole('heading', { name: 'Arrest' });
  });

  it('keeps the tour on when Finish is refused by a form', async () => {
    const { router } = setUp();
    await walkTo('The record of it all');
    await act(() => router.navigate({ to: '/names/new' }));
    await userEvent.type(await screen.findByLabelText('Last name'), 'Whit');
    await press('Finish');
    await press('Stay');
    expect(within(bar()).getByRole('heading', { name: 'Tour 8 of 8 The record of it all' })).toBeInTheDocument();
    await press('Finish');
    await press('Leave the form');
    expect(await screen.findByRole('heading', { name: 'You finished the guided tour.' })).toBeInTheDocument();
  });

  it('gives the focus to the bar only once the page is drawn', async () => {
    setUp();
    await walkTo('The approval');
    let draw = () => {};
    caseDrawn = new Promise<void>((resolve) => (draw = resolve));
    await press('Next');
    const heading = await screen.findByRole('heading', { name: 'Tour 4 of 8 The investigation' });
    // The press left the focus on Next; were the bar to take it now, the page's own heading would take it back.
    expect(heading).not.toHaveFocus();
    await act(async () => draw());
    await screen.findByRole('heading', { name: 'Case' });
    await waitFor(() => expect(heading).toHaveFocus());
  });

  it('forgets a refused press once the visitor goes elsewhere, whatever page they come by later', async () => {
    const { router } = setUp();
    await walkTo('The investigation');
    await screen.findByRole('heading', { name: 'Case' });
    await press('Back');
    await screen.findByRole('heading', { name: 'Tour 3 of 8 The approval' });
    await act(() => router.navigate({ to: '/names/new' }));
    const name = await screen.findByLabelText('Last name');
    await userEvent.type(name, 'Whit');
    await press('Next');
    await press('Stay');
    await userEvent.clear(name);

    // Back past the report, to the case the tour opened before.
    act(() => router.history.go(-1));
    await screen.findByRole('heading', { name: 'Incident' });
    act(() => router.history.go(-1));
    await screen.findByRole('heading', { name: 'Case' });
    expect(within(bar()).getByRole('heading', { name: 'Tour 3 of 8 The approval' })).toBeInTheDocument();
  });

  it('counts a call chosen from the queue as the first stop still', async () => {
    const { router } = setUp();
    await walkTo('The call');
    await screen.findByRole('heading', { name: 'Incoming review' });
    // The queue's own link to a call: the same page, without the tour's mark.
    await act(() => router.navigate({ to: '/incoming', search: { item: 'call-1' } as never }));
    expect(router.state.location.search).toEqual({ item: 'call-1' });
    expect(within(bar()).queryByRole('button', { name: 'Show this stop' })).not.toBeInTheDocument();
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
    // The stop's words are about its own screen, not this one.
    expect(within(bar()).queryByText(stops[1].text)).not.toBeInTheDocument();
    expect(within(bar()).queryByRole('button', { name: 'What am I looking at?' })).not.toBeInTheDocument();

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
    expect(within(bar()).getByText(stops[1].text)).toBeInTheDocument();
  });

  it('puts the words away on "Got it" and when the focus goes into the page, and shows them at the next stop', async () => {
    setUp();
    await walkTo('The report');
    await screen.findByRole('heading', { name: 'Incident' });
    expect(within(bar()).getByText(stops[1].text)).toBeInTheDocument();

    await press('Got it');
    expect(within(bar()).queryByText(stops[1].text)).not.toBeInTheDocument();
    // Each of the two buttons goes when it is pressed: the bar's heading keeps the focus, and reads the words out.
    const heading = within(bar()).getByRole('heading', { name: 'Tour 2 of 8 The report' });
    expect(heading).toHaveFocus();
    await press('What am I looking at?');
    expect(within(bar()).getByText(stops[1].text)).toBeInTheDocument();
    expect(heading).toHaveFocus();
    expect(heading).toHaveAccessibleDescription(stops[1].text);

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
    const pageHeading = screen.getByRole('heading', { name: 'Incident' });
    const focus = vi.spyOn(pageHeading, 'focus');
    await press('Leave the tour');
    expect(screen.queryByRole('region', { name: /^Tour/ })).not.toBeInTheDocument();
    expect(pageHeading).toHaveFocus();
    // The page stays where the visitor was reading.
    expect(focus).toHaveBeenLastCalledWith({ preventScroll: true });
    expect(stored()).toEqual({ status: 'left', stop: 'approval' });

    await act(() => router.navigate({ to: '/' }));
    expect(await screen.findByText('You are at stop 3 of 8: The approval')).toBeInTheDocument();
    await press('Continue the tour');
    await screen.findByRole('heading', { name: 'Incident' });
    expect(within(bar()).getByRole('heading', { name: 'Tour 3 of 8 The approval' })).toBeInTheDocument();
  });

  it('gives the focus to a page still loading when the tour is left', async () => {
    setUp();
    await walkTo('The approval');
    let draw = () => {};
    caseDrawn = new Promise<void>((resolve) => (draw = resolve));
    await press('Next');
    await screen.findByRole('heading', { name: 'Tour 4 of 8 The investigation' });
    await press('Leave the tour');
    await act(async () => draw());
    const heading = await screen.findByRole('heading', { name: 'Case' });
    await waitFor(() => expect(heading).toHaveFocus());
  });

  it('is where the visitor left it in a browser opened again, as another visitor account', async () => {
    window.localStorage.setItem('authority.demoTour', JSON.stringify({ status: 'left', stop: 'arrest' }));
    user = visitor('another-visitor');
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
