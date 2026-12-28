// The message monitor over /api/v1/interfaces/messages (Modules.Records.UI/Api/InterfaceMessageApiEndpoints.cs, roadmap 1G.0
// PR 9): what waits or needs a person by cause, the messages, one with its tries, what it carried, "process again", and a
// connection's messages by day. What a message carried is a read of its own, each one recorded, so it is read when asked for
// and never again by itself.
import { keepPreviousData, queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import { interfaceAlertQuery } from '../../api/interfaceAlert';
import type { components } from '../../api/schema.gen';
import { interfaceKeys } from './api';
import { heldBecause, type HeldCause as AnyCause } from './fileImportQueries';
import { custodyStatus } from './labels';

export type MessageGroup = components['schemas']['InterfaceMessageGroupDto'];
export type MessageItem = components['schemas']['InterfaceMessageListItemDto'];
export type Message = components['schemas']['InterfaceMessageDto'];
export type MessageTry = components['schemas']['InterfaceMessageTryDto'];
export type MessageContent = components['schemas']['InterfaceMessageContentDto'];
export type TrafficRow = components['schemas']['InterfaceTrafficRowDto'];
export type NumberingBreaks = components['schemas']['CallNumberingBreaksDto'];
export type MessageView = 'NeedsPerson' | 'Waiting' | 'Done' | 'All';
export type Outcome = MessageItem['outcome'];
export type HeldCause = Exclude<AnyCause, 'None'>;

export const heldCauses = Object.keys(heldBecause) as HeldCause[];

export interface MessageListParams {
  connection: string | undefined;
  view: MessageView;
  outcome: 'Held' | 'Failed' | undefined;
  cause: HeldCause | undefined;
  reason: string | undefined;
  day: string | undefined;
  page: number;
  size: number;
}

/**
 * Said wherever the server left the calls about arrests out (recordCallsLeftOut), whether or not there are any: they are answers to what was
 * sent, so who counts both could tell that a court order hides one.
 */
export const callsLeftOut =
  'What a system says of an arrest it was sent, such as a jail’s booking number, is neither listed nor counted here unless it is held or failed, whether or not there is any: only who carries court orders out and reads the register of them is told.';

export const messageKeys = {
  /** The groups and the lists, read again when a message goes back. */
  all: ['interface-messages'] as const,
  groups: (connection: string | undefined) => ['interface-messages', 'groups', connection ?? ''] as const,
  lists: ['interface-messages', 'list'] as const,
  list: (params: MessageListParams) => ['interface-messages', 'list', params] as const,
  detail: (id: string) => ['interface-messages', 'detail', id] as const,
  traffic: (connection: string, from: string, to: string, byHour: boolean) =>
    ['interface-messages', 'traffic', connection, from, to, byHour] as const,
  /** Not under `all`: reading the list again must not record an opening nobody asked for. */
  content: (id: string) => ['interface-message-content', id] as const,
  /** Each check is recorded too. */
  breaks: (connection: string, from: string, to: string) => ['call-numbering-breaks', connection, from, to] as const,
};

export const messageGroupsQuery = (connection: string | undefined) =>
  queryOptions({
    queryKey: messageKeys.groups(connection),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/messages/groups', {
          signal,
          params: { query: connection ? { connectionId: connection } : {} },
        }),
      ),
    placeholderData: keepPreviousData,
    // The worker changes these by the second, so a page opened again reads them again.
    refetchOnMount: 'always',
  });

export const messageListQuery = (p: MessageListParams) =>
  queryOptions({
    queryKey: messageKeys.list(p),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/messages', {
          signal,
          params: {
            query: {
              view: p.view,
              page: p.page,
              pageSize: p.size,
              ...(p.connection && { connectionId: p.connection }),
              ...(p.outcome && { outcome: p.outcome }),
              ...(p.cause && { heldCause: p.cause }),
              ...(p.reason && { reasonKey: p.reason }),
              ...(p.day && { day: p.day }),
            },
          },
        }),
      ),
    placeholderData: keepPreviousData,
    // The worker changes these by the second, so a page opened again reads them again.
    refetchOnMount: 'always',
  });

export const messageQuery = (id: string) =>
  queryOptions({
    queryKey: messageKeys.detail(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/interfaces/messages/{id}', { signal, params: { path: { id } } })),
  });

/** What a message carried. Dropped as soon as it is hidden: another look is another opening, recorded again. */
export const messageContentQuery = (id: string) =>
  queryOptions({
    queryKey: messageKeys.content(id),
    queryFn: ({ signal }) =>
      unwrap(() => api.GET('/api/v1/interfaces/messages/{id}/content', { signal, params: { path: { id } } })),
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
    refetchOnWindowFocus: false,
  });

export const trafficQuery = (connection: string, from: string, to: string, byHour: boolean) =>
  queryOptions({
    queryKey: messageKeys.traffic(connection, from, to, byHour),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/traffic', {
          signal,
          params: { path: { id: connection }, query: { from, to, byHour } },
        }),
      ),
  });

/** The gaps in a connection's call numbers over some days (PR 5a). Asked for by a button, and read once. */
export const numberingBreaksQuery = (connection: string, from: string, to: string) =>
  queryOptions({
    queryKey: messageKeys.breaks(connection, from, to),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/numbering-breaks', {
          signal,
          params: { path: { id: connection }, query: { from, to } },
        }),
      ),
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
    refetchOnWindowFocus: false,
  });

export const processMessageAgain = (id: string) =>
  unwrap(() => api.POST('/api/v1/interfaces/messages/{id}/process-again', { params: { path: { id } } }));

export const processGroupAgain = (group: MessageGroup) =>
  unwrap(() =>
    api.POST('/api/v1/interfaces/messages/process-again', {
      body: {
        connectionId: group.connectionId,
        outcome: group.outcome,
        heldCause: group.heldCause,
        reasonKey: group.reasonKey,
      },
    }),
  );

/** After messages went back, or were worked through: what counts them is read again. */
export async function messagesChanged(queryClient: QueryClient): Promise<void> {
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: messageKeys.all }),
    queryClient.invalidateQueries({ queryKey: interfaceKeys.activity }),
    queryClient.invalidateQueries({ queryKey: interfaceAlertQuery.queryKey }),
  ]);
}

/** One cause: the groups are told apart by it, and it can be come back to after they are read again. */
export const groupKey = (g: Pick<MessageGroup, 'connectionId' | 'outcome' | 'heldCause' | 'reasonKey' | 'testMode'>) =>
  [g.connectionId, g.testMode, g.outcome, g.heldCause ?? '', g.reasonKey ?? ''].join(' ');

export const count = (n: number) => n.toLocaleString('en-US');
export const messageCount = (n: number) => `${count(n)} ${n === 1 ? 'message' : 'messages'}`;

/** What the group is, in one line: "12 messages held: a code nobody has matched". */
export function groupTitle(g: MessageGroup): string {
  if (g.outcome === 'Failed') return `${messageCount(g.messages)} failed because of a problem on our side`;
  if (g.outcome === 'Waiting') return `${messageCount(g.messages)} waiting`;
  return `${messageCount(g.messages)} held: ${causeText(g.heldCause)}`;
}

const causeText = (cause: AnyCause | null) => (cause && cause !== 'None' ? heldBecause[cause] : 'a person must look');

/** What a person does about a cause, before the messages are processed again: "them" is the messages, everywhere. */
const nextSteps: Record<HeldCause, string> = {
  UnmatchedCode: 'Match the codes, then process them again.',
  NoMapping: 'Match the fields and put the matching live, then process them again.',
  RequiredFieldMissing:
    'If another field holds the value, match that one, then process them again. If not, it has to be corrected and sent again by the other system.',
  ValueNotRead:
    'Correct how the field is matched, then process them again. If the value itself is wrong, it has to be corrected and sent again by the other system.',
  Unreadable: 'Ask the other system to send them again in a form the connector reads.',
  ConnectorCannotRead: 'This release does not read them. Tell your administrator.',
  ConnectionRetired: 'Nothing more is done with them.',
  ContentGone: 'Ask the other system to send them again.',
  NotApplied: 'This release does nothing with this kind of message, so there is nothing to put right.',
};

/**
 * What a person does next. Where what the messages carried is not kept (a jail's custody status never is), nothing can be
 * processed again and no matching page puts it right: the other system sends it again.
 */
export function nextStep(
  outcome: Outcome,
  cause: AnyCause | null,
  { isOne = false, isKept = true } = {},
): string | undefined {
  const about = (text: string) => (isOne ? text.replaceAll(/\bthem\b/g, 'it') : text);
  if (!isKept && (outcome === 'Failed' || fixPage(outcome, cause)))
    return about(`Ask the other system to ${outcome === 'Failed' ? '' : 'correct them and '}send them again.`);
  if (outcome === 'Failed')
    return isOne
      ? 'Process it again. If it fails again, tell your administrator: its tries say why.'
      : 'Process them again. If they fail again, tell your administrator: each message’s tries say why.';
  if (outcome !== 'Held' || !cause || cause === 'None') return undefined;
  return about(nextSteps[cause]);
}

/** The page where the cause is put right, when there is one. */
export function fixPage(outcome: Outcome, cause: AnyCause | null): 'codes' | 'fields' | undefined {
  if (outcome !== 'Held') return undefined;
  if (cause === 'UnmatchedCode') return 'codes';
  return cause === 'NoMapping' || cause === 'RequiredFieldMissing' || cause === 'ValueNotRead' ? 'fields' : undefined;
}

export const viewLabels: Record<MessageView, string> = {
  NeedsPerson: 'Needs a person',
  Waiting: 'Waiting',
  Done: 'Done',
  All: 'All',
};

/** The most messages of one cause the server sends back at once (`MostAtOnce`); its answer says how many are left. */
export const mostAtOnce = 5_000;

/** What became of one message, in a word or two for the list. */
const outcomeLabels: Record<Outcome, string> = {
  Waiting: 'Waiting',
  Duplicate: 'Repeat',
  Stored: 'Added or updated',
  Suggested: 'Sent to review',
  Superseded: 'Older than ours',
  Held: 'Held',
  Failed: 'Failed',
  Skipped: 'Left out',
  Tested: 'Tested',
};

/**
 * The same for a message of its type. A custody status is only ever "Read": whether an arrest took it is told
 * nowhere, since that would tell of a court order.
 */
export const outcomeLabel = (outcome: Outcome, messageTypeKey: string): string =>
  outcome === 'Stored' && messageTypeKey === custodyStatus ? 'Read' : outcomeLabels[outcome];

/** What became of one message, in a sentence; the server's own reason follows it where there is one. */
export function whatHappened(
  m: Pick<MessageItem, 'messageTypeKey' | 'outcome' | 'heldCause' | 'retrying' | 'nextAttemptUtc'>,
): string {
  const ofCustody = m.messageTypeKey === custodyStatus;
  switch (m.outcome) {
    case 'Held':
      return `It is held: ${causeText(m.heldCause)}.`;
    case 'Failed':
      return 'It failed because of a problem on our side.';
    case 'Waiting':
      if (m.retrying) return 'A problem on our side stopped the last try. It is tried again by itself.';
      return m.nextAttemptUtc
        ? 'It waits for an earlier message that carries the same.'
        : 'It waits to be worked through.';
    case 'Stored':
      return ofCustody
        ? 'It was read. Anything new in it that could be used is on the page of the arrest it names.'
        : 'It added a call, or brought one up to date.';
    case 'Suggested':
      return 'It was stored, and something in it was sent to the review queue.';
    case 'Superseded':
      return 'It is older than what the other system has sent since, so it changed nothing.';
    case 'Duplicate':
      return ofCustody
        ? 'It repeats a message received before.'
        : 'It repeats a message received before, so it changed nothing.';
    case 'Skipped':
      return 'It was left out, as the code matching says.';
    case 'Tested':
      return 'It was read and matched. Nothing was added: this is a test.';
  }
}

const tryLabels: Record<MessageTry['result'], string> = {
  Error: 'A problem on our side',
  Abandoned: 'Cut off before it ended',
  Duplicate: 'A repeat',
  Stored: 'Added or updated',
  Suggested: 'Stored, with something to review',
  Superseded: 'Older than ours',
  Held: 'Held',
  Skipped: 'Left out',
  Tested: 'Tested',
};

/** What one try at a message of its type came to, as {@link outcomeLabel} says it of the message. */
export const tryLabel = (result: MessageTry['result'], messageTypeKey: string): string =>
  result === 'Stored' && messageTypeKey === custodyStatus ? 'Read' : tryLabels[result];
