// The trial's results as text, for the tester to copy and send (roadmap 3.10, PR 4). Nothing is sent from the page.
import type { PageSource } from '../workerRules';
import type { TrialEvent, TrialPasskey } from './trialStore';

export const pageSourceText = (source: PageSource | undefined, byWorker: boolean) =>
  !byWorker
    ? 'the server, with no worker of the app’s'
    : !source
      ? 'the app’s worker does not know any more'
      : source.from === 'server'
        ? 'the server'
        : `this device (${source.because ?? 'no reason given'})`;

export const passkeyText = (passkey: TrialPasskey) =>
  [
    `made as: ${passkey.kind}`,
    `the browser reports attachment ${passkey.attachment ?? 'none'}, transports ${passkey.transports.join(' and ') || 'none'}`,
    passkey.algorithm,
    `passkey secret (PRF) when made: ${passkey.prf}`,
  ].join('; ');

export const event = (text: string): TrialEvent => ({ at: Date.now(), text });

const time = (at: number) =>
  new Date(at).toLocaleString('en-US', {
    month: '2-digit',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
    hourCycle: 'h23',
  });

export interface ResultsInput {
  facts: readonly { label: string; value: string }[];
  /** What the page shows of itself now. */
  page: readonly { label: string; value: string }[];
  isSetUp: boolean;
  /** What happened: as the device keeps it, or, before the set-up, what this page saw since it was opened. */
  events: readonly TrialEvent[];
}

export function resultsText({ facts, page, isSetUp, events }: ResultsInput): string {
  const lines = ['Authority Records offline unlock trial', ''];
  for (const { label, value } of [...page, ...facts]) lines.push(`${label}: ${value}`);
  lines.push('', 'What happened (this device’s own clock)');
  for (const { at, text } of events) lines.push(`${time(at)}  ${text}`);
  if (!isSetUp) lines.push('The trial is not set up on this device.');
  return lines.join('\n');
}
