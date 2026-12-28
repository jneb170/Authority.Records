// The review queue with the router and the API replaced: what each view and permission shows, what an answer sends, where
// the queue goes on to, and that nothing is opened, answered or left without being asked for.
import { useEffect, useState, type MouseEvent, type ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Suggestion, SuggestionItem } from './api';
import type { QueueSearch } from './listSearch';
import { aChange, anItem, aNewReport } from './testSuggestion';

let setSearch: (change: (s: QueueSearch) => QueueSearch) => void = () => undefined;
const navigate = vi.fn(({ search }: { search: (s: QueueSearch) => QueueSearch }) => {
  setSearch(search);
  return Promise.resolve();
});
let blocks: () => boolean = () => false;
const followed = vi.fn();
vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({
    children,
    className,
    to,
    search,
    onClick,
    'aria-current': current,
  }: {
    children: ReactNode;
    className?: string;
    to: string;
    search?: QueueSearch;
    onClick?: (e: MouseEvent) => void;
    'aria-current'?: 'true';
  }) => (
    <a
      href={`/app${to}`}
      className={className}
      aria-current={current}
      onClick={(e) => {
        onClick?.(e);
        if (e.defaultPrevented) return;
        e.preventDefault();
        followed(to);
        if (to === '/incoming' && search) setSearch(() => search);
      }}
    >
      {children}
    </a>
  ),
  useNavigate: () => navigate,
  useBlocker: ({ shouldBlockFn }: { shouldBlockFn: () => boolean }) => {
    blocks = shouldBlockFn;
    return { status: 'idle' };
  },
}));

const reviewer = [
  'interface.review',
  'call.read',
  'incident.read',
  'incident.write',
  'incident.delete',
  'location.read',
];
let permissions = reviewer;
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  state: 'TX',
};
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings }) }));

let waiting: SuggestionItem[] = [];
let details: Record<string, Suggestion> = {};
let counts = { open: 0, overdue: 0, withheld: 0 };
/** Holds the list's next reads back, for what happens meanwhile. */
let listWaits = Promise.resolve();
const opened = vi.fn();
const accept = vi.fn();
const reject = vi.fn();
const undo = vi.fn();
vi.mock('../../api/incoming', async (original) => {
  const real = await original<typeof import('../../api/incoming')>();
  return {
    ...real,
    incomingCountsQuery: { queryKey: real.incomingKeys.counts, queryFn: () => Promise.resolve(counts) },
  };
});
vi.mock('./api', async (original) => {
  const real = await original<typeof import('./api')>();
  return {
    ...real,
    queueQuery: (params: import('./api').QueueParams) => ({
      ...real.queueQuery(params),
      queryFn: () =>
        listWaits.then(() => ({
          items: waiting.slice((params.page - 1) * params.size, params.page * params.size),
          totalCount: waiting.length,
          pageNumber: params.page,
          pageSize: params.size,
          withheld: counts.withheld,
        })),
    }),
    suggestionQuery: (id: string) => ({
      ...real.suggestionQuery(id),
      queryFn: () => {
        opened(id);
        return Promise.resolve(details[id]);
      },
    }),
    acceptSuggestion: (...args: unknown[]) => accept(...args) as unknown,
    rejectSuggestion: (...args: unknown[]) => reject(...args) as unknown,
    undoSuggestion: (...args: unknown[]) => undo(...args) as unknown,
  };
});
const linkCall = vi.fn();
vi.mock('../calls/api', async (original) => ({
  ...(await original<typeof import('../calls/api')>()),
  linkCall: (...args: unknown[]) => linkCall(...args) as unknown,
}));

const { QueueScreen } = await import('./QueueScreen');
const { setKeysEnabled } = await import('./keys');
const { ApiProblem } = await import('../../api/problems');

function Host({ start }: { start: QueueSearch }) {
  const [search, set] = useState(start);
  useEffect(() => {
    setSearch = (change) => set((s) => change(s));
  }, []);
  return (
    <main>
      <QueueScreen search={search} />
    </main>
  );
}

function mount(start: QueueSearch = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <Host start={start} />
    </QueryClientProvider>,
  );
}

/** The queue holds these, each openable. */
function holds(...all: Suggestion[]) {
  waiting = all.map((s) => s.suggestion);
  details = Object.fromEntries(all.map((s) => [s.suggestion.id, s]));
  counts = { ...counts, open: all.length };
}
/** What was answered no longer waits. */
const answers = (id: string, answer: unknown) => () => {
  waiting = waiting.filter((s) => s.id !== id);
  return Promise.resolve(answer);
};
const accepted = (id: string, kind = 'NewReport') => ({ suggestionId: id, kind, incidentId: 'i9', recordNumber: 90 });

const second = () => aNewReport({}, { id: 's3', callNumber: '26-1003', callType: 'ALARM' });
const panel = (name: string) => screen.findByRole('heading', { level: 2, name });

beforeEach(() => {
  permissions = reviewer;
  counts = { open: 0, overdue: 0, withheld: 0 };
  waiting = [];
  listWaits = Promise.resolve();
  details = {};
  setKeysEnabled(true);
  vi.clearAllMocks();
});

describe('the list', () => {
  it('shows what waits and for how long, and opens nothing by itself', async () => {
    holds(aNewReport(), aChange({}, { overdue: true, callNumber: '26-1002' }));
    counts = { open: 2, overdue: 1, withheld: 3 };
    const { container } = mount();
    const first = await screen.findByRole('link', { name: /THEFT, call 26-1001.*100 Main St/ });
    expect(first).not.toHaveAttribute('aria-current');
    expect(
      screen.getByRole('link', { name: /Change to a report.*too long.*Time received, address, incident 2026-00041/ }),
    ).toBeInTheDocument();
    expect(await screen.findByRole('tab', { name: /Waiting ?2 ?\(1 waited too long\)/ })).toBeInTheDocument();
    expect(screen.getByText('3 more wait that your role may not see.')).toBeInTheDocument();
    expect(opened).not.toHaveBeenCalled();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says when nothing waits', async () => {
    mount();
    expect(await screen.findByText('Nothing waits for you.')).toBeInTheDocument();
  });
});

describe('the keys', () => {
  it('open, move on and back, and say when that was the last one', async () => {
    holds(aNewReport(), second());
    mount();
    const user = userEvent.setup();
    const first = await screen.findByRole('link', { name: /26-1001/ });
    first.focus();
    await user.keyboard('j');
    expect(await panel('THEFT, call 26-1001')).toHaveFocus();
    await user.keyboard('s');
    expect(await panel('ALARM, call 26-1003')).toHaveFocus();
    await user.keyboard('j');
    expect(await screen.findByText('That was the last one.')).toBeInTheDocument();
    await user.keyboard('k');
    expect(await panel('THEFT, call 26-1001')).toBeInTheDocument();
    expect(screen.queryByText('That was the last one.')).toBeNull();
    expect(accept).not.toHaveBeenCalled();
  });

  it('work from the heading, which has the focus on arrival', async () => {
    holds(aNewReport());
    mount();
    await screen.findByRole('link', { name: /26-1001/ });
    screen.getByRole('heading', { level: 1 }).focus();
    await userEvent.keyboard('j');
    expect(await panel('THEFT, call 26-1001')).toBeInTheDocument();
  });

  it('go on to the first of the next page', async () => {
    holds(...Array.from({ length: 26 }, (_, i) => aNewReport({}, { id: `n${i}`, callNumber: `26-${2000 + i}` })));
    mount({ item: 'n24' });
    const user = userEvent.setup();
    expect(await panel('THEFT, call 26-2024')).toHaveFocus();
    await user.keyboard('j');
    expect(await panel('THEFT, call 26-2025')).toBeInTheDocument();
  });

  it('open nothing on a page turned to later, once leaving was thought better of', async () => {
    holds(...Array.from({ length: 26 }, (_, i) => aNewReport({}, { id: `n${i}`, callNumber: `26-${2000 + i}` })));
    mount({ item: 'n24' });
    const user = userEvent.setup();
    await panel('THEFT, call 26-2024');
    // "Leave this one without saving your choices?" answered with Cancel: the router stays where it was.
    navigate.mockImplementationOnce(() => Promise.resolve());
    await user.keyboard('j');
    await user.click(screen.getByRole('button', { name: 'Next page' }));
    expect(await screen.findByRole('link', { name: /26-2025/ })).toBeInTheDocument();
    expect(await screen.findByText(/Choose one to compare it/)).toBeInTheDocument();
    expect(opened).not.toHaveBeenCalledWith('n25');
  });

  it('do not leave one that is still being accepted, so its answer is not lost', async () => {
    holds(aNewReport(), second());
    let refuse: (e: unknown) => void = () => undefined;
    accept.mockImplementation(() => new Promise((_, reject) => (refuse = reject)));
    mount({ item: 's1' });
    const user = userEvent.setup();
    await panel('THEFT, call 26-1001');
    await user.keyboard('aj');
    await user.click(screen.getByRole('link', { name: /26-1003/ }));
    expect(opened).not.toHaveBeenCalledWith('s3');
    refuse(new ApiProblem(422, { code: 'x', detail: 'The demo allows 10 reports.' }));
    expect(await screen.findByText('The demo allows 10 reports.')).toBeInTheDocument();
    await user.keyboard('j');
    expect(await panel('ALARM, call 26-1003')).toBeInTheDocument();
  });

  it('keep the reviewer from the last answer’s links too while the next is on its way', async () => {
    holds(aNewReport(), second());
    accept.mockImplementation(answers('s1', accepted('s1')));
    mount({ item: 's1' });
    const user = userEvent.setup();
    await panel('THEFT, call 26-1001');
    await user.keyboard('a');
    await panel('ALARM, call 26-1003');
    accept.mockImplementation(() => new Promise(() => undefined));
    await user.keyboard('a');
    followed.mockClear();
    for (const name of ['Open incident ID 90', 'Look at it again or undo it', 'Import a file'])
      await user.click(screen.getByRole('link', { name }));
    expect(followed).not.toHaveBeenCalled();
    expect(screen.getByRole('heading', { name: 'ALARM, call 26-1003' })).toBeInTheDocument();
  });

  it('do nothing once turned off', async () => {
    holds(aNewReport());
    mount({ item: 's1' });
    const user = userEvent.setup();
    await panel('THEFT, call 26-1001');
    await user.click(screen.getByRole('checkbox', { name: 'Single-letter keys' }));
    await user.keyboard('a');
    expect(accept).not.toHaveBeenCalled();
  });
});

describe('a new report', () => {
  it('is accepted with A, and the next one opens with what was done said', async () => {
    holds(aNewReport(), second());
    accept.mockImplementation(answers('s1', accepted('s1')));
    const { container } = mount({ item: 's1' });
    const user = userEvent.setup();
    expect(await panel('THEFT, call 26-1001')).toHaveFocus();
    expect(screen.getByText(/Accepting starts a draft report with these values/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    await user.keyboard('a');
    expect(await panel('ALARM, call 26-1003')).toHaveFocus();
    expect(accept).toHaveBeenCalledExactlyOnceWith('s1', { revision: 1 });
    expect(screen.getByText('THEFT, call 26-1001: a draft report was started')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open incident ID 90' })).toBeInTheDocument();
  });

  it('does not take the reviewer from what they opened while the queue was read again', async () => {
    holds(aNewReport(), second(), aNewReport({}, { id: 's4', callNumber: '26-1004' }));
    accept.mockImplementation(answers('s1', accepted('s1')));
    mount({ item: 's1' });
    const user = userEvent.setup();
    await panel('THEFT, call 26-1001');
    let land: () => void = () => undefined;
    listWaits = new Promise((resolve) => (land = resolve));
    await user.keyboard('a');
    await screen.findByText('THEFT, call 26-1001: a draft report was started');
    await user.click(screen.getByRole('link', { name: /26-1004/ }));
    expect(await panel('THEFT, call 26-1004')).toBeInTheDocument();
    navigate.mockClear();
    land();
    await waitFor(() => expect(screen.queryByRole('link', { name: /26-1001/ })).toBeNull());
    expect(navigate).not.toHaveBeenCalled();
    expect(await panel('THEFT, call 26-1004')).toBeInTheDocument();
  });

  it('puts the focus on what was done when it was the last one', async () => {
    holds(aNewReport());
    accept.mockImplementation(answers('s1', accepted('s1')));
    mount({ item: 's1' });
    await userEvent.click(await screen.findByRole('button', { name: /Accept and next/ }));
    expect(await screen.findByText('Nothing waits for you.')).toBeInTheDocument();
    const done = screen.getByText('THEFT, call 26-1001: a draft report was started');
    await waitFor(() => expect(document.activeElement).toContainElement(done));
  });

  it('asks first when a report may cover the call already, and can link that one instead', async () => {
    const existing = {
      incidentId: 'i5',
      incidentNum: '2026-00005',
      recordNumber: 5,
      status: 'Open',
      cfsNumber: '26-1001',
      location: null,
      minutesApart: null,
      occurredOnUtc: null,
      sameCfsNumber: true,
      sameLocationNearTime: false,
    };
    holds(aNewReport({ possibleReports: [existing] }));
    linkCall.mockImplementation(answers('s1', undefined));
    mount({ item: 's1' });
    const user = userEvent.setup();
    await panel('THEFT, call 26-1001');
    await user.keyboard('a');
    const question = await screen.findByRole('alertdialog', { name: 'Start a new report anyway?' });
    expect(question).toHaveTextContent('2026-00005');
    await user.click(within(question).getByRole('button', { name: 'Cancel' }));
    expect(accept).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'This is its report: 2026-00005' }));
    const link = await screen.findByRole('alertdialog', { name: 'Link call 26-1001 to incident 2026-00005?' });
    await user.click(within(link).getByRole('button', { name: 'Link them' }));
    expect(await screen.findByText('THEFT, call 26-1001: linked to incident 2026-00005')).toBeInTheDocument();
    expect(linkCall).toHaveBeenCalledExactlyOnceWith('call1', 'i5');
  });

  it('does not leave one a report is being linked to, and says when it could not be', async () => {
    const report = {
      incidentId: 'i5',
      incidentNum: '2026-00005',
      recordNumber: 5,
      status: 'Open',
      cfsNumber: '26-1001',
      location: null,
      minutesApart: null,
      occurredOnUtc: null,
      sameCfsNumber: true,
      sameLocationNearTime: false,
    };
    holds(aNewReport({ possibleReports: [report] }), second());
    let refuse: (e: unknown) => void = () => undefined;
    linkCall.mockImplementation(() => new Promise((_, reject) => (refuse = reject)));
    mount({ item: 's1' });
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: 'This is its report: 2026-00005' }));
    await user.click(await screen.findByRole('button', { name: 'Link them' }));
    await waitFor(() => expect(linkCall).toHaveBeenCalled());
    expect(screen.getByRole('button', { name: /Accept and next/ })).toBeDisabled();
    await user.click(screen.getByRole('link', { name: /26-1003/ }));
    await user.click(screen.getByRole('tab', { name: /Accepted/ }));
    await user.click(screen.getByRole('link', { name: 'Back to the queue' }));
    expect(opened).not.toHaveBeenCalledWith('s3');
    refuse(new ApiProblem(422, { code: 'x', detail: 'That report was voided.' }));
    expect(await screen.findByText('That report was voided.')).toBeInTheDocument();
  });

  it('puts the focus in the box a problem is about, not on the choice above it', async () => {
    holds(aNewReport());
    mount({ item: 's1' });
    const user = userEvent.setup();
    await panel('THEFT, call 26-1001');
    await user.click(screen.getByRole('radio', { name: /Another number/ }));
    const box = screen.getByRole('textbox', { name: /number/i });
    await user.clear(box);
    await user.click(screen.getByRole('button', { name: /Accept and next/ }));
    expect(await screen.findByText('Enter the call number.')).toBeInTheDocument();
    await waitFor(() => expect(box).toHaveFocus());
  });

  it('is an audited look each time it is opened, and never one nobody asked for', async () => {
    holds(aNewReport(), second());
    mount({ item: 's1' });
    const user = userEvent.setup();
    expect(await panel('THEFT, call 26-1001')).toHaveFocus();
    act(() => void window.dispatchEvent(new Event('visibilitychange')));
    await user.keyboard('j');
    await panel('ALARM, call 26-1003');
    expect(opened.mock.calls).toEqual([['s1'], ['s3']]);
    await user.keyboard('k');
    await panel('THEFT, call 26-1001');
    expect(opened.mock.calls).toEqual([['s1'], ['s3'], ['s1']]);
  });

  it('is refused in the server’s words, and stays', async () => {
    holds(aNewReport());
    accept.mockRejectedValue(new ApiProblem(422, { code: 'x', detail: 'The demo allows 10 reports.' }));
    mount({ item: 's1' });
    await userEvent.click(await screen.findByRole('button', { name: /Accept and next/ }));
    expect(await screen.findByText('The demo allows 10 reports.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Accept and next/ })).toBeEnabled();
  });

  it('is read again when dispatch changed it meanwhile', async () => {
    holds(aNewReport());
    accept.mockRejectedValue(new ApiProblem(409, { code: 'concurrency', detail: 'It has changed.' }));
    mount({ item: 's1' });
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: /Accept and next/ }));
    details = { s1: aNewReport({}, { revision: 2, callType: 'ROBBERY' }) };
    await user.click(await screen.findByRole('button', { name: 'Show it as it is now' }));
    expect(await panel('ROBBERY, call 26-1001')).toBeInTheDocument();
  });

  it('can be rejected but not accepted by a role that writes no reports', async () => {
    permissions = ['interface.review'];
    holds(aNewReport(), second());
    reject.mockImplementation(answers('s1', undefined));
    mount({ item: 's1' });
    const user = userEvent.setup();
    expect(await panel('THEFT, call 26-1001')).toHaveFocus();
    expect(screen.queryByRole('button', { name: /Accept/ })).toBeNull();
    expect(screen.queryByRole('link', { name: /See the call/ })).toBeNull();
    await user.keyboard('a');
    expect(accept).not.toHaveBeenCalled();
    await user.keyboard('r');
    const dialog = await screen.findByRole('dialog', { name: 'Reject THEFT, call 26-1001?' });
    await user.click(within(dialog).getByRole('button', { name: 'Reject it' }));
    expect(within(dialog).getByRole('alert')).toHaveTextContent('Choose why.');
    await user.click(within(dialog).getByRole('radio', { name: 'No report is needed' }));
    await user.click(within(dialog).getByRole('button', { name: 'Reject it' }));
    expect(await screen.findByText('THEFT, call 26-1001: rejected')).toBeInTheDocument();
    expect(reject).toHaveBeenCalledExactlyOnceWith('s1', 1, 'NoReportNeeded');
  });
});

describe('a change to a report', () => {
  it('is compared field by field, asks for the place, and sends what was chosen', async () => {
    holds(aChange());
    accept.mockImplementation(answers('s2', accepted('s2', 'ReportChange')));
    const { container } = mount({ item: 's2' });
    const user = userEvent.setup();
    await panel('THEFT, call 26-1001');
    const time = screen.getByRole('radiogroup', { name: 'Reported on' });
    expect(within(time).getByRole('radio', { name: /When dispatch received it.*14:15.*before.*14:05/ })).toBeChecked();
    expect((await axe(container)).violations).toEqual([]);

    await user.keyboard('a');
    expect(await screen.findByText('Choose the place, or keep the report’s.')).toBeInTheDocument();
    const place = screen.getByRole('radiogroup', { name: 'Place' });
    await waitFor(() => expect(place).toContainElement(document.activeElement as HTMLElement));
    expect(accept).not.toHaveBeenCalled();
    expect(blocks()).toBe(false);

    await user.click(within(place).getByRole('radio', { name: /at that address.*200 Oak Dr/ }));
    await user.click(within(time).getByRole('radio', { name: /In the report now.*14:05/ }));
    expect(blocks()).toBe(true);
    await user.click(screen.getByRole('button', { name: /Accept and next/ }));
    expect(await screen.findByText('THEFT, call 26-1001: the report was changed')).toBeInTheDocument();
    expect(blocks()).toBe(false);
    expect(accept).toHaveBeenCalledExactlyOnceWith('s2', {
      revision: 1,
      expectedVersion: 'v7',
      values: { reportedOn: '2026-12-20T20:05:00Z', locationId: 'place2' },
    });
  });

  it('says why it needs no answer any more', async () => {
    holds(aChange({}, { canAnswer: false }));
    mount({ view: 'Settled', item: 's2' });
    expect(await screen.findByText('The report it would change was deleted or voided.')).toBeInTheDocument();
    cleanup();
    holds(aChange({}, { canAnswer: false, status: 'Withdrawn' }));
    mount({ view: 'Settled', item: 's2' });
    expect(await screen.findByText(/^Dispatch took it back, the report already says so, or/)).toBeInTheDocument();
  });

  it('cannot be accepted by who may not read the report', async () => {
    holds(aChange({ report: null }));
    mount({ item: 's2' });
    expect(await screen.findByText('You cannot read the report this would change')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Accept/ })).toBeNull();
    expect(screen.getByRole('button', { name: /Reject/ })).toBeInTheDocument();
  });
});

describe('one accepted already', () => {
  it('says who accepted it, and can be undone after asking', async () => {
    holds(
      aNewReport(
        {},
        {
          status: 'Accepted',
          canAnswer: false,
          answeredBy: 'Sam Ruiz',
          answeredUtc: '2026-12-20T21:00:00Z',
          incidentId: 'i9',
          recordNumber: 90,
        },
      ),
    );
    undo.mockResolvedValue(undefined);
    mount({ view: 'Accepted', item: 's1' });
    const user = userEvent.setup();
    expect(await screen.findByText(/By Sam Ruiz, .*15:00/)).toBeInTheDocument();
    await user.keyboard('a');
    expect(accept).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Undo the accept…' }));
    const question = await screen.findByRole('alertdialog', { name: 'Undo the accept?' });
    await user.click(within(question).getByRole('button', { name: 'Undo it' }));
    expect(await screen.findByText(/undone\. The draft it started is deleted\./)).toBeInTheDocument();
    expect(undo).toHaveBeenCalledExactlyOnceWith('s1');
  });

  it('says why no draft was started by itself, in the list and with what to do on the open one', async () => {
    holds(aNewReport({}, { noDraft: 'OfficerNotMatched' }));
    mount({ item: 's1' });
    expect(await screen.findByText('No draft started: no officer we know')).toBeInTheDocument();
    expect(await screen.findByText('No draft was started automatically')).toBeInTheDocument();
    expect(screen.getByText(/^Dispatch names no officer who is matched to a person here\./)).toBeInTheDocument();
  });

  it('says a draft was started by itself, for whom, and that it can be undone', async () => {
    holds(
      aNewReport(
        {},
        {
          status: 'Accepted',
          canAnswer: false,
          answeredUtc: '2026-12-20T21:00:00Z',
          draftedFor: 'Olive Ortiz',
          incidentId: 'i9',
          recordNumber: 90,
        },
      ),
    );
    mount({ view: 'Accepted', item: 's1' });
    expect(
      await screen.findByText(
        /^The draft was started automatically for Olive Ortiz, .*15:00 CST\. Nobody accepted it\.$/,
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('Draft started automatically for Olive Ortiz')).toBeInTheDocument();
    await userEvent.setup().click(screen.getByRole('button', { name: 'Undo the draft…' }));
    expect(await screen.findByRole('alertdialog', { name: 'Undo the draft?' })).toHaveTextContent('is deleted');
  });

  it('says why a report was not changed by itself, and that one was', async () => {
    holds(aChange({}, { noDraft: 'PlaceToChoose' }));
    const view = mount({ item: 's2' });
    expect(await screen.findByText('Not changed: choose the place')).toBeInTheDocument();
    expect(await screen.findByText('The report was not changed automatically')).toBeInTheDocument();
    expect(screen.getByText(/^Dispatch corrected the address, and a person always chooses the place\./)).toBeInTheDocument();
    view.unmount();

    holds(aChange({}, { status: 'Accepted', canAnswer: false, answeredUtc: '2026-12-20T21:00:00Z' }));
    mount({ view: 'Accepted', item: 's2' });
    expect(
      await screen.findByText(/^The report was changed automatically, .*15:00 CST\. Nobody accepted it\.$/),
    ).toBeInTheDocument();
    expect(screen.getByText('Changed automatically')).toBeInTheDocument();
    await userEvent.setup().click(screen.getByRole('button', { name: 'Undo the change…' }));
    expect(await screen.findByRole('alertdialog', { name: 'Undo the change?' })).toHaveTextContent(
      'gets back what it held before',
    );
  });

  it('offers no undo to a role that may not delete the report it made', async () => {
    permissions = reviewer.filter((p) => p !== 'incident.delete');
    details = { s1: { ...aNewReport(), suggestion: anItem({ status: 'Accepted', canAnswer: false }) } };
    mount({ view: 'Accepted', item: 's1' });
    await panel('THEFT, call 26-1001');
    expect(screen.queryByRole('button', { name: /Undo/ })).toBeNull();
  });
});
