// The guided tour's stops (demo only): one burglary of the demo's seeded records, 26-004512, followed from a dispatch
// call to the prosecutor's filing packet. Each stop opens a real screen and says in a sentence or two what the visitor
// is looking at. The records are the demo seed's (Modules.Records.UI/Demo: DemoDataset, DemoCases, DemoEvidence,
// DemoBurglary), addressed by record number, never by an id or a number the seed makes from the clock.
import type { QueryClient } from '@tanstack/react-query';
import type { RegisteredRouter } from '@tanstack/react-router';
import { arrestByNumberQuery } from '../arrests/api';
import { caseByIncidentQuery } from '../cases/api';
import { reportEvidenceQuery } from '../evidence/api';
import { incidentByNumberQuery } from '../incidents/api';

/** The burglary's record number: incident, case and arrest alike are the demo's first. */
const burglary = 10000;

export interface OpenWith {
  router: RegisteredRouter;
  queryClient: QueryClient;
  /** Goes on the history entry the stop opens: which stop's screen it is. */
  state: { tourScreen: string };
}

export interface TourStop {
  id: string;
  /** A few words, shown as "Stop 3 of 8: The approval". */
  title: string;
  /** What the visitor is looking at. Short: on a phone it shares the screen with the page it describes. */
  text: string;
  /**
   * The screen the stop is on. Two stops on one screen (the report and its approval) move between them without opening
   * it again. None: the stop is said in words on whatever screen is open (the audit log, which no visitor may open).
   */
  screen?: string;
  /** Opens the stop's screen, marking the history entry with `state` (tourPlace.ts). */
  open?: (to: OpenWith) => Promise<void>;
  /** The id of the heading on that screen the stop is about: scrolled to and outlined once it is on the page. */
  section?: string;
}

type Open = NonNullable<TourStop['open']>;

// A record is opened by its id, looked up from its number as the by-number address looks it up. That address would do,
// but its screen replaces itself with the id's once the record is read: a second navigation, which takes the focus and
// the scroll position back from the stop. Where the lookup fails, the by-number address is opened after all, and its
// screen says what went wrong in the app's own words.
const openReport: Open = async ({ router, queryClient, state }) => {
  try {
    const { id } = await queryClient.fetchQuery(incidentByNumberQuery(burglary));
    await router.navigate({ to: '/incidents/$incidentId', params: { incidentId: id }, state });
  } catch {
    await router.navigate({ to: '/incidents/by-number/$recordNumber', params: { recordNumber: String(burglary) }, state });
  }
};

const openCase: Open = async ({ router, queryClient, state }) => {
  try {
    const { summary } = await queryClient.fetchQuery(caseByIncidentQuery(burglary));
    await router.navigate({ to: '/cases/$caseId', params: { caseId: summary.id }, state });
  } catch {
    await router.navigate({ to: '/cases/by-incident/$recordNumber', params: { recordNumber: String(burglary) }, state });
  }
};

const openArrest: Open = async ({ router, queryClient, state }) => {
  try {
    const { id } = await queryClient.fetchQuery(arrestByNumberQuery(burglary));
    await router.navigate({ to: '/arrests/$arrestId', params: { arrestId: id }, state });
  } catch {
    await router.navigate({ to: '/arrests/by-number/$recordNumber', params: { recordNumber: String(burglary) }, state });
  }
};

/**
 * The duffel bag's page. An evidence tag carries the year the demo was seeded in, so the item is found through the
 * report it was taken in on, as the report's own page finds it. Where it can't be found, the report is opened instead:
 * its property names the tag.
 */
const openEvidence: Open = async (to) => {
  try {
    const incident = await to.queryClient.fetchQuery(incidentByNumberQuery(burglary));
    const { items } = await to.queryClient.fetchQuery(reportEvidenceQuery('Incident', incident.id));
    const held = items.find((item) => item.status !== 'Disposed') ?? items[0];
    if (held) {
      await to.router.navigate({ to: '/evidence/$evidenceId', params: { evidenceId: held.id }, state: to.state });
      return;
    }
  } catch {
    // The report's page says what went wrong.
  }
  await openReport(to);
};

export const stops = [
  {
    id: 'call',
    title: 'The call',
    text: 'A report can begin as a call from dispatch. These just came in from the dispatch system: choose one to compare it with your records, then accept it as a new report.',
    screen: 'incoming',
    open: ({ router, state }) => router.navigate({ to: '/incoming', state }),
  },
  {
    id: 'report',
    title: 'The report',
    text: 'Burglary 26-004512, a pharmacy broken into overnight. Who, what, when and where are at the top. The officer’s narrative, the property and the people follow.',
    screen: 'report',
    open: openReport,
  },
  {
    id: 'approval',
    title: 'The approval',
    text: 'The sergeant approved the report the same morning. From then on, changing it asks for a reason, and the change is kept as an amendment.',
    screen: 'report',
    open: openReport,
    section: 'incident-review-heading',
  },
  {
    id: 'investigation',
    title: 'The investigation',
    text: 'Approval opened a case, assigned to an investigator, whose log tells the work: the store video, the lab’s match of the prints, the arrest warrant.',
    screen: 'case',
    open: openCase,
    section: 'activity-title',
  },
  {
    id: 'arrest',
    title: 'The arrest',
    text: 'Marcus Carter was arrested on that warrant. One page holds the warrant it served, the charge, the booking and the appearance before a magistrate.',
    screen: 'arrest',
    open: openArrest,
  },
  {
    id: 'evidence',
    title: 'The evidence',
    text: 'The duffel bag seized at the arrest. Its chain of custody lists every hand and shelf it passed, and the prosecutor’s hold keeps it until the trial.',
    screen: 'evidence',
    open: openEvidence,
    section: 'evidence-chain-title',
  },
  {
    id: 'filing',
    title: 'The filing packet',
    text: 'The case went to the district attorney as one packet: the report, the arrest and the evidence list. What is written afterwards shows as not yet disclosed.',
    screen: 'case',
    open: openCase,
    section: 'filing-title',
  },
  {
    id: 'audit',
    title: 'The record of it all',
    text: 'Every screen you just opened was logged: who looked, at which record, and when, beside every change. An agency’s administrators read that log. Demo visitors can’t open it.',
  },
] as const satisfies readonly TourStop[];

export type StopId = (typeof stops)[number]['id'];

export const firstStop: StopId = stops[0].id;

export function isStop(value: unknown): value is StopId {
  return stops.some((stop) => stop.id === value);
}

/** The stop's place in the tour, from 0. */
export function indexOfStop(id: StopId): number {
  return stops.findIndex((stop) => stop.id === id);
}
