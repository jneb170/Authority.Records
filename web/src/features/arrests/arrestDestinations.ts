// Where the agency's live rules send an arrest (roadmap 1G.0 PR 14; GET /api/v1/arrests/{id}/sending), in words. The answer states
// the rule for the arrest as it stands. It never says whether this arrest was sent, waits or failed: somebody who may not be told of
// a court order would learn of one from that, so no word here may claim it.
import type { components } from '../../api/schema.gen';

export type ArrestSendingAnswer = components['schemas']['ArrestSendingDto'];
export type ArrestDestination = components['schemas']['ArrestDestinationDto'];
export type SendingNeed = ArrestDestination['needs'][number];

/** What an arrest lacks, to follow "once". */
const needWords: Record<SendingNeed, (jail: string | null) => string> = {
  Person: () => 'the arrested person is linked',
  Charge: () => 'it has a charge',
  Custody: (jail) => `the custody record says that the person was taken to ${jail ?? 'jail'}`,
  Jail: (jail) => `the custody record says that the jail is ${jail ?? 'that one'}`,
  Approval: () => 'its report is approved',
  Opening: () => 'the arrest is opened',
};

export const joined = (parts: readonly string[]) =>
  parts.length < 2 ? (parts[0] ?? '') : `${parts.slice(0, -1).join(', ')} and ${parts.at(-1)}`;

export const needsText = (d: Pick<ArrestDestination, 'needs' | 'jail'>, leaveOut?: SendingNeed) =>
  joined(d.needs.filter((n) => n !== leaveOut).map((n) => needWords[n](d.jail)));

/** The destinations an approval sends the arrest to, or brings it a step nearer to. */
export const onApproval = (sending: ArrestSendingAnswer | undefined) =>
  sending?.destinations.filter((d) => d.needs.includes('Approval')) ?? [];

/** The systems that an approval alone sends the arrest to, by name: not where something else is missing or sending is stopped. */
export const sentByApproval = (sending: ArrestSendingAnswer | undefined) =>
  onApproval(sending)
    .filter((d) => d.needs.length === 1 && !d.stopped)
    .map((d) => d.party);
