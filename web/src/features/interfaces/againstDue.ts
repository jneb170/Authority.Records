// What a comparison of what was sent with what is due says in words (SentAgainstDueScreen.tsx, roadmap 1G.0 PR 15b).
import { formatDate } from '../admin/dates';
import type { DifferenceKind, SentAgainstDue, SentDifference } from './ledger';
import { count } from './messages';

export const arrests = (n: number) => `${count(n)} ${n === 1 ? 'arrest' : 'arrests'}`;

/** What the reader is told to do where sending again helps, which takes a permission of its own. */
const again = (maySend: boolean) =>
  maySend ? 'Send it again.' : 'Sending it again takes the permission interface.replay.';

/** Each difference: its heading, and what a person does about it. `other` is the connection's name. */
export const differenceText: Record<
  DifferenceKind,
  { title: (other: string) => string; next: (other: string, maySend: boolean) => string }
> = {
  HeldBackNow: {
    title: (other) => `${other} has it, and it may not leave now`,
    next: (other) => `Nothing tells ${other} by itself. Decide whether somebody has to.`,
  },
  OutOfDate: {
    title: (other) => `${other} has it as it was before`,
    next: (_, maySend) => `What would go now is not what was sent. ${again(maySend)}`,
  },
  NeverSent: {
    title: (other) => `${other} never got it`,
    next: (_, maySend) => `The rule sends it, and it has not arrived. ${again(maySend)}`,
  },
  NoLongerSent: {
    title: (other) => `${other} has it, and the rule is no longer for it`,
    next: () =>
      'The arrest was sent back or has no charge any more, the person was released, or is taken to another jail. Nothing is left to send.',
  },
  NameRecordDiffers: {
    title: () => 'The person’s name record says something else',
    next: (other) =>
      `${other} has what the arrest says. If the name record is right, correct the arrest, and it goes by itself.`,
  },
};

export const isSendable = (kind: DifferenceKind) => kind === 'OutOfDate' || kind === 'NeverSent';

/** Sending again helps where they lack it or have it as it was. Of a voided arrest, what goes is that it is off. */
export const canHelp = (d: Pick<SentDifference, 'difference' | 'standing'>) =>
  isSendable(d.difference) && d.standing !== 'Waiting';

const howMany = (r: SentAgainstDue) => r.differences.reduce((sum, d) => sum + d.records, 0);

export const daysText = (from: string, to: string) =>
  from === to ? formatDate(from) : `${formatDate(from)} to ${formatDate(to)}`;

export function headline(r: SentAgainstDue, other: string): { kind: 'success' | 'warning' | 'info'; title: string } {
  if (r.ruleNumber === null) return { kind: 'info', title: `No rule is live, so nothing is due to go to ${other}` };
  if (r.compared === 0) return { kind: 'info', title: 'No arrest was made or sent on these days' };
  const wrong = howMany(r);
  if (wrong === 0) return { kind: 'success', title: `${other} has what it should` };
  return {
    kind: 'warning',
    title: `${count(wrong)} of ${arrests(r.compared)} ${wrong === 1 ? 'is' : 'are'} not as ${wrong === 1 ? 'it' : 'they'} should be at ${other}`,
  };
}

/** "Compared with version 2 of the rule: 36 as they would go now, 3 held back and not there, 2 not for the rule." */
export function restText(r: SentAgainstDue): string {
  const parts = [
    r.asSent > 0 && `${count(r.asSent)} there as ${r.asSent === 1 ? 'it' : 'they'} would go now`,
    r.heldBack > 0 && `${count(r.heldBack)} held back, and not there`,
    r.notForIt > 0 && `${count(r.notForIt)} not for the rule, and not there`,
  ].filter((p) => p !== false);
  const with_ = `Compared with version ${r.ruleNumber ?? ''} of the rule, by the arrests as they are now`;
  return parts.length ? `${with_}. ${howMany(r) > 0 ? 'The others: ' : ''}${parts.join('; ')}.` : `${with_}.`;
}

/** What is under way about it. */
export const standingText = (d: SentDifference): string =>
  d.standing === 'Waiting'
    ? 'Waits to go by itself'
    : d.standing === 'Failed'
      ? `Failed. ${d.failedBecause ?? ''}`.trim()
      : 'Nothing';

/**
 * Which fields differ from the message that arrived. None where they do not, and a later message may have arrived that says something else. Of a voided
 * arrest no field does: they were not told yet that it is off.
 */
export const fieldsText = ({ fields, recordVoided }: Pick<SentDifference, 'fields' | 'recordVoided'>) =>
  recordVoided
    ? 'It was voided'
    : fields === null
      ? 'Not known: what was sent is no longer kept'
      : fields.join(', ') || 'Nothing, unless the later message arrived after all';
