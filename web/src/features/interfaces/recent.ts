// What a run of a mapping on the messages that came says in words (RecentMessagesScreen.tsx, roadmap 1G.0 PR 15b).
import type { OnRecent, RecentMessage } from './mappingApi';
import { count } from './messages';

const messages = (n: number) => `${count(n)} recent ${n === 1 ? 'message' : 'messages'}`;

/** What the run found, in one line: what would newly need a person comes before what only comes out another way. */
export function recentHeadline(r: OnRecent): { kind: 'success' | 'warning' | 'info'; title: string } {
  const read = r.messages - r.notRead;
  if (r.messages === 0)
    return {
      kind: 'info',
      title: r.leftOut > 0 ? 'There is no recent message you may try it on' : 'There is no recent message to try it on',
    };
  if (read === 0) return { kind: 'warning', title: `None of the ${messages(r.messages)} could be read` };
  if (r.comparedWith === null)
    return r.held > 0
      ? { kind: 'warning', title: `${count(r.held)} of ${messages(read)} would be held for a person` }
      : { kind: 'success', title: read === 1 ? 'The recent message is taken' : `All ${messages(read)} are taken` };
  if (r.heldOnlyNow > 0)
    return {
      kind: 'warning',
      title: `${count(r.heldOnlyNow)} of ${messages(read)} would be held that version ${r.comparedWith} takes`,
    };
  if (r.same === read)
    return {
      kind: 'success',
      title:
        read === 1
          ? `The recent message comes out as with version ${r.comparedWith}, live now`
          : `All ${messages(read)} come out as with version ${r.comparedWith}, live now`,
    };
  const changed = read - r.same;
  return {
    kind: 'info',
    title: `${count(changed)} of ${messages(read)} ${changed === 1 ? 'comes' : 'come'} out another way than with version ${r.comparedWith}`,
  };
}

/** The counts worth showing: those of the comparison, or of the version alone where nothing was compared; none that is zero but the first. */
export function recentTotals(r: OnRecent): [label: string, messages: number][] {
  const all: [string, number][] =
    r.comparedWith === null
      ? [
          ['Taken', r.mapped],
          ['Held for a person', r.held],
          ['Skipped', r.skipped],
        ]
      : [
          ['The same', r.same],
          ['Another way', r.different],
          [`Held only by version ${r.number}`, r.heldOnlyNow],
          [`Held only by version ${r.comparedWith}`, r.heldOnlyLive],
        ];
  return [...all, ['Could not be read', r.notRead] as [string, number]].filter(([, n], i) => i === 0 || n > 0);
}

const outcomes: Record<string, string> = { Held: 'held', Skipped: 'skipped', Mapped: 'taken' };
const outcomeWord = (outcome: string) => outcomes[outcome] ?? outcome.toLowerCase();

/** "held now, taken by the live version", or in how many fields a message differs. */
export function comesOut(m: RecentMessage): string {
  if (m.liveOutcome !== null && m.liveOutcome !== m.nowOutcome)
    return `${outcomeWord(m.nowOutcome)} by this version, ${outcomeWord(m.liveOutcome)} by the live one`;
  if (m.nowOutcome === 'Held') return m.liveOutcome === null ? 'would be held' : 'held by both';
  const fields = new Set(m.changes.map((c) => c.field)).size;
  return `${fields} ${fields === 1 ? 'field' : 'fields'} another way`;
}
