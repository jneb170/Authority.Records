// The words the interface screens show for the engine's values. Every kind the server knows has an entry (the generated
// types make a missing one a type error), so a new connector kind cannot reach a screen without its words. The other
// system is always named and "Authority Records" is always us: an arrow alone never says which way data goes.
import { utcInstant } from '../../time/zonedTime';
import type {
  Agreement,
  Connection,
  ConnectionActivity,
  ConnectionStatus,
  Connector,
  DestinationKind,
  Direction,
  SystemKind,
} from './api';

/** The status in words, as InterfaceKindLabels has them; "Test" reads as what is going on. */
export const statusLabels: Record<ConnectionStatus, string> = {
  Setup: 'In set-up',
  Test: 'Testing',
  Live: 'Live',
  Paused: 'Paused',
  Retired: 'Retired',
};

/** In set-up or test: nothing on the connection reaches live records (D4), and its pages say so. */
export const inTestMode = (status: ConnectionStatus) => status === 'Setup' || status === 'Test';

/** Its calls come as a file a person uploads (the import screen, or a test file while it is in test). */
export const takesFiles = (connection: Pick<Connection, 'connector'>) =>
  connection.connector?.transport === 'FileUpload';

export const directionLabels: Record<Direction, string> = {
  Unspecified: 'Not stated',
  Inbound: 'In',
  Outbound: 'Out',
  Both: 'Both ways',
  Asks: 'Asks',
};

/** Which way data goes, and with whom: "from Northline CAD into Authority Records". */
export function directionText(direction: Direction, otherSystem: string): string {
  switch (direction) {
    case 'Inbound':
      return `from ${otherSystem} into Authority Records`;
    case 'Outbound':
      return `from Authority Records to ${otherSystem}`;
    case 'Both':
      return `between ${otherSystem} and Authority Records`;
    case 'Asks':
      return `questions from Authority Records to ${otherSystem}, one person at a time`;
    case 'Unspecified':
      return `with ${otherSystem}`;
  }
}

/** Who is on the other side: the party its agreement names, else what the agency calls the connection. */
export const otherSystem = (connection: Pick<Connection, 'agreement' | 'name'>) =>
  connection.agreement.otherParty || connection.name;

interface KindText {
  title: string;
  /** What an agency gets connected, in its own words. */
  about: string;
}

/** The catalog's groups, by the job the agency needs done, not by vendor. */
export const systemKinds: Record<Exclude<SystemKind, 'Unspecified'>, KindText> = {
  Dispatch: { title: 'Dispatch (CAD)', about: 'Calls for service, units, times and addresses' },
  Jail: { title: 'Jail', about: 'Arrests and charges to the jail, and the booking number back' },
  Prosecutor: { title: 'Prosecutor', about: 'Case filings to the district or county attorney' },
  Court: { title: 'Courts', about: 'Citations and cases to the court, and what the court decided' },
  StateCrimeReporting: { title: 'State crime reporting', about: 'The monthly crime report to the State' },
  StateSwitch: { title: 'State message switch', about: 'Wanted, stolen and license checks through the State' },
  CriminalHistory: { title: 'Criminal history', about: 'Arrests to the State’s criminal history records' },
  Crash: { title: 'Crash reporting', about: 'The State’s crash report number on an incident' },
  TestBench: {
    title: 'Practice',
    about: 'To try out setting a connection up: nothing leaves this server and no record changes',
  },
};

/** The groups' order: what an agency connects first, and the practice connectors last. */
export const kindOrder = Object.keys(systemKinds) as (keyof typeof systemKinds)[];

/** A kind of system with no connector type in the engine yet, which the catalog shows as planned too (spec, "Out of scope"). */
export const cameras: KindText = {
  title: 'Body cameras and digital evidence',
  about: 'Links from a report to its video and other files',
};

export const destinationLabels: Record<DestinationKind, string> = {
  Unspecified: 'Not recorded',
  ReceivesNothing: 'Receives nothing from us',
  OwnSystem: 'The agency’s own system',
  Jail: 'Jail',
  Prosecutor: 'Prosecutor',
  StateCrimeReporting: 'State crime reporting',
  StateRepository: 'State criminal history repository',
  Magistrate: 'Magistrate',
  MunicipalOrJusticeCourt: 'Municipal or justice court',
  CriminalCourt: 'Criminal court',
  JuvenileJustice: 'Juvenile court or juvenile justice agency',
  OtherCriminalJusticeAgency: 'Another criminal justice agency',
  StateSwitch: 'State message switch (asked, and sent no records)',
  ChildProtectiveServices: 'Child protective services',
  StateRegistry: 'State registry or crash system',
  SharedIndex: 'Shared index',
  VictimNotification: 'Victim notification service',
};

export const exchanges = (connector: Connector) => [...new Set(connector.messageTypes.map((t) => t.name))].join(', ');

const count = (n: number, one: string, many: string) => `${n.toLocaleString('en-US')} ${n === 1 ? one : many}`;

/**
 * What on a connection needs a person, each in a few words; empty when nothing does. A retired connection's messages are
 * never applied, so they wait for nobody; its codes still count, since who sees its calls follows their answers.
 */
export function needsAPerson(
  activity: ConnectionActivity | undefined,
  reviewIsDue: boolean,
  status: ConnectionStatus,
): string[] {
  const retired = status === 'Retired';
  const needs: string[] = [];
  if (reviewIsDue) needs.push('Agreement review overdue');
  if (activity?.failed && !retired) needs.push(`${count(activity.failed, 'message', 'messages')} failed`);
  if (activity?.held && !retired) needs.push(`${count(activity.held, 'message', 'messages')} held`);
  if (activity?.keyEndsUtc) needs.push(hasEnded(activity.keyEndsUtc) ? 'Its key has stopped' : 'Its key stops soon');
  if (activity?.secretEndsUtc)
    needs.push(hasEnded(activity.secretEndsUtc) ? 'Its signing secret has expired' : 'Its signing secret expires soon');
  if (activity?.codesToAnswer) needs.push(`${count(activity.codesToAnswer, 'code', 'codes')} to answer`);
  return needs;
}

/**
 * Whether the end of a live key (`ConnectionActivity.keyEndsUtc`) or of a signing secret (`secretEndsUtc`) has passed: from then on
 * nothing its system sends is let in, or nothing is sent to it.
 */
export const hasEnded = (endsUtc: string, now: number = Date.now()) => utcInstant(endsUtc) <= now;

/** From this many days before the review date the overview says it is coming (D3). */
export const reviewNoticeDays = 60;

/** Days from one calendar date to another (`yyyy-MM-dd`), whatever the browser's zone. */
export function daysBetween(from: string, to: string): number {
  return Math.round((Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000);
}

/** Whether the agreement's review date is near but not passed, on the agency's date. */
export function reviewIsComing(agreement: Agreement, today: string): boolean {
  if (!agreement.reviewDue) return false;
  const days = daysBetween(today, agreement.reviewDue);
  return days >= 0 && days <= reviewNoticeDays;
}

/** The message type whose code answers say who sees a record it brought (CallForServiceMessage.Key), also after retiring. */
export const callForService = 'call-for-service';

/** What a jail says of an arrest it was sent (PR 13b). */
export const custodyStatus = 'custody-status';
