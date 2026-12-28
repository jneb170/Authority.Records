// The guided tour's stops (demo only): one burglary of the demo's seeded records, 26-004512, followed from a dispatch
// call to the prosecutor's filing packet. Each stop opens a real screen and says in a sentence or two what the visitor
// is looking at. The records are the demo seed's (Modules.Records.UI/Demo: DemoDataset, DemoCases, DemoEvidence,
// DemoBurglary), addressed by record number, never by an id or a number the seed makes from the clock.
import type { QueryClient } from '@tanstack/react-query';
import type { RegisteredRouter } from '@tanstack/react-router';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { arrestByNumberQuery } from '../arrests/api';
import { caseByIncidentQuery } from '../cases/api';
import { reportEvidenceQuery } from '../evidence/api';
import { incidentByNumberQuery } from '../incidents/api';

/** The burglary's record number: incident, case and arrest alike are the demo's first. */
const burglary = 10000;

/** Opens a screen found for a stop, marking the history entry it opens with `state` (tourPlace.ts). */
export type OpenScreen = (router: RegisteredRouter, state: { tourScreen: string }) => Promise<void>;

/**
 * Finds a stop's screen, and says how to open it. Apart, so that a visitor who went elsewhere while the record was being
 * looked up is not pulled back to it. Never fails: see `findReport`.
 */
type FindScreen = (queryClient: QueryClient) => Promise<OpenScreen>;

export interface TourStop {
  id: string;
  /** A few words, shown as "Tour 3 of 8 The approval". */
  title: string;
  /** What the visitor is looking at. Short: on a phone it shares the screen with the page it describes. */
  text: string;
  /**
   * The screen the stop is on. Two stops on one screen (the report and its approval) move between them without opening
   * it again. None: the stop is said in words on whatever screen is open (the audit log, which no visitor may open).
   */
  screen?: string;
  find?: FindScreen;
  /** The address the stop's screen is at however the visitor got there, for a screen that is no single record. */
  path?: string;
  /** The id of the heading on that screen the stop is about: scrolled to and outlined once it is on the page. */
  section?: string;
}

// What the stops' own screens ask for (their routes' `requireRead`). A visitor is offered the tour only with all of it,
// whatever role they entered the demo in, so no stop ends on a page they are refused.
const needed = [
  Permissions.interfaceReview,
  Permissions.incidentRead,
  Permissions.caseRead,
  Permissions.arrestRead,
  Permissions.evidenceRead,
];

/** Who the tour is for: a demo visitor who may open every stop. It follows records only the demo's seed holds. */
export function mayTakeTour(user: CurrentUser): boolean {
  return user.isDemoUser && needed.every((permission) => hasPermission(user, permission));
}

// A record is opened by its id, looked up from its number as the by-number address looks it up. That address would do,
// but its screen replaces itself with the id's once the record is read: a second navigation, which takes the focus and
// the scroll position back from the stop. Where the lookup fails, the by-number address is opened after all, and its
// screen says what went wrong in the app's own words.
const findReport: FindScreen = async (queryClient) => {
  try {
    const { id } = await queryClient.fetchQuery(incidentByNumberQuery(burglary));
    return (router, state) => router.navigate({ to: '/incidents/$incidentId', params: { incidentId: id }, state });
  } catch {
    const params = { recordNumber: String(burglary) };
    return (router, state) => router.navigate({ to: '/incidents/by-number/$recordNumber', params, state });
  }
};

const findCase: FindScreen = async (queryClient) => {
  try {
    const { summary } = await queryClient.fetchQuery(caseByIncidentQuery(burglary));
    return (router, state) => router.navigate({ to: '/cases/$caseId', params: { caseId: summary.id }, state });
  } catch {
    const params = { recordNumber: String(burglary) };
    return (router, state) => router.navigate({ to: '/cases/by-incident/$recordNumber', params, state });
  }
};

const findArrest: FindScreen = async (queryClient) => {
  try {
    const { id } = await queryClient.fetchQuery(arrestByNumberQuery(burglary));
    return (router, state) => router.navigate({ to: '/arrests/$arrestId', params: { arrestId: id }, state });
  } catch {
    const params = { recordNumber: String(burglary) };
    return (router, state) => router.navigate({ to: '/arrests/by-number/$recordNumber', params, state });
  }
};

/**
 * The duffel bag's page. An evidence tag carries the year the demo was seeded in, so the item is found through the
 * report it was taken in on, as the report's own page finds it. Where it can't be found, the report is opened instead:
 * its property names the tag.
 */
const findEvidence: FindScreen = async (queryClient) => {
  try {
    const incident = await queryClient.fetchQuery(incidentByNumberQuery(burglary));
    const { items } = await queryClient.fetchQuery(reportEvidenceQuery('Incident', incident.id));
    const held = items.find((item) => item.status !== 'Disposed') ?? items[0];
    if (held)
      return (router, state) =>
        router.navigate({ to: '/evidence/$evidenceId', params: { evidenceId: held.id }, state });
  } catch {
    // The report's page says what went wrong.
  }
  return findReport(queryClient);
};

export const stops = [
  {
    id: 'call',
    title: 'The call',
    text: 'A report can begin as a call from dispatch. The burglary’s call is already a report. These came in since: choose one to compare it with your records, then accept it.',
    screen: 'incoming',
    path: '/incoming',
    find: () => Promise.resolve((router, state) => router.navigate({ to: '/incoming', state })),
  },
  {
    id: 'report',
    title: 'The report',
    text: 'Burglary 26-004512, a pharmacy broken into overnight. Who, what, when and where are at the top; the officer’s narrative comes next, then the property. Its call number is there too.',
    screen: 'report',
    find: findReport,
  },
  {
    id: 'approval',
    title: 'The approval',
    text: 'The sergeant approved the report the same morning. From then on, changing it asks for a reason, and the change is kept as an amendment.',
    screen: 'report',
    find: findReport,
    section: 'incident-review-heading',
  },
  {
    id: 'investigation',
    title: 'The investigation',
    text: 'Approval opened a case, assigned to an investigator, whose log tells the work: the store video, the lab’s match of the prints, the arrest warrant.',
    screen: 'case',
    find: findCase,
    section: 'activity-title',
  },
  {
    id: 'arrest',
    title: 'The arrest',
    text: 'Marcus Carter was arrested on that warrant. One page holds the warrant it served, the charge, the booking and the appearance before a magistrate.',
    screen: 'arrest',
    find: findArrest,
  },
  {
    id: 'evidence',
    title: 'The evidence',
    text: 'The duffel bag seized at the arrest. Its chain of custody lists every hand and shelf it passed, and the prosecutor’s hold keeps it until the trial.',
    screen: 'evidence',
    find: findEvidence,
    section: 'evidence-chain-title',
  },
  {
    id: 'filing',
    title: 'The filing packet',
    text: 'The case went to the district attorney as one packet: the report, the arrest and the evidence list. What is written afterwards shows as not yet disclosed.',
    screen: 'case',
    find: findCase,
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
