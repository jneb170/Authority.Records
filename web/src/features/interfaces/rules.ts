// The rules that say what a connection is sent, over /api/v1/interfaces/connections/{id}/rules (roadmap 1G.0 PR 12b, D26, D35;
// Modules.Records.UI/Api/InterfaceRuleApiEndpoints.cs), and the dry run that tries one on past arrests (GET …/would-send, PR 12a).
// Reading takes interface.read, a draft and the dry run interface.configure, putting one live and turning one off
// interface.activate. A change names the revision it was made on and answers every rule as they now stand.
import { queryOptions, type QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { formatDate } from '../admin/dates';
import { interfaceKeys, type Connection } from './api';
import { deliveriesChanged } from './deliveries';
import { inTestMode } from './labels';

export type Rules = components['schemas']['InterfaceRulesDto'];
export type Rule = components['schemas']['InterfaceRuleDto'];
export type RuleStatus = Rule['status'];
export type SentType = components['schemas']['InterfaceSentTypeDto'];
export type WouldBeSent = components['schemas']['WouldBeSentDto'];

/** What a rule says: when, only if, and which of the message's fields are left out. */
export interface Terms {
  trigger: string;
  /** Only a person taken to this jail; null for any. */
  facilityId: string | null;
  heldBack: readonly string[];
}

/** GetWouldBeSentValidator.MaxDays. */
export const dryRunMostDays = 31;

export const rulesKey = (connectionId: string) => [...interfaceKeys.detail(connectionId), 'rules'] as const;

export const rulesQuery = (connectionId: string) =>
  queryOptions({
    queryKey: rulesKey(connectionId),
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/rules', { params: { path: { id: connectionId } }, signal }),
      ),
  });

/** `draft` is the one being changed; none makes one. */
export const saveDraft = (
  connectionId: string,
  type: SentType,
  terms: Terms,
  draft: Pick<Rule, 'revision'> | undefined,
) =>
  unwrap(() =>
    api.PUT('/api/v1/interfaces/connections/{id}/rules/draft', {
      params: { path: { id: connectionId } },
      body: {
        messageTypeKey: type.key,
        messageTypeVersion: type.version,
        trigger: terms.trigger,
        facilityId: terms.facilityId,
        heldBackFields: [...terms.heldBack],
        expectedRevision: draft?.revision ?? null,
      },
    }),
  );

export type RuleChange = 'put-live' | 'turn-off' | 'discard';

export function changeRule(
  connectionId: string,
  rule: Pick<Rule, 'id' | 'revision'>,
  change: RuleChange,
): Promise<Rules> {
  const init = { params: { path: { id: connectionId, ruleId: rule.id } }, body: { expectedRevision: rule.revision } };
  switch (change) {
    case 'put-live':
      return unwrap(() => api.POST('/api/v1/interfaces/connections/{id}/rules/{ruleId}/put-live', init));
    case 'turn-off':
      return unwrap(() => api.POST('/api/v1/interfaces/connections/{id}/rules/{ruleId}/turn-off', init));
    case 'discard':
      return unwrap(() => api.POST('/api/v1/interfaces/connections/{id}/rules/{ruleId}/discard', init));
  }
}

/** After a change: the rules as they were answered, and how sending stands, which follows whether one is live. */
export async function rulesChanged(queryClient: QueryClient, connectionId: string, rules: Rules): Promise<void> {
  // A read already on its way may hold them as they were: it must not land on top of the answer.
  await queryClient.cancelQueries({ queryKey: rulesKey(connectionId) });
  queryClient.setQueryData(rulesKey(connectionId), rules);
  await deliveriesChanged(queryClient);
}

export interface DryRun {
  type: string;
  trigger: string;
  facilityId: string | null;
  from: string;
  to: string;
}

/** Asked for by a person, and read once: each is recorded. `attempt` counts the times they asked, so that asking the same again reads again. */
export const dryRunQuery = (connectionId: string, run: DryRun, attempt: number) =>
  queryOptions({
    queryKey: ['interface-dry-run', connectionId, run, attempt] as const,
    queryFn: ({ signal }) =>
      unwrap(() =>
        api.GET('/api/v1/interfaces/connections/{id}/would-send', {
          signal,
          params: {
            path: { id: connectionId },
            query: {
              messageType: run.type,
              from: run.from,
              to: run.to,
              trigger: run.trigger as 'Recorded' | 'Approved',
              ...(run.facilityId ? { facilityId: run.facilityId } : {}),
            },
          },
        }),
      ),
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
    refetchOnWindowFocus: false,
  });

/** Whether any record is sent on the connection by a rule (InterfaceMessageType.SentByRule). */
export const sendsByRule = (connection: Pick<Connection, 'connector'>) =>
  connection.connector?.messageTypes.some((t) => t.sentByRule) === true;

export const termsOf = (rule: Rule): Terms => ({
  trigger: rule.trigger,
  facilityId: rule.facilityId,
  heldBack: rule.heldBackFields,
});

/** What a first rule starts from: the usual trigger, any jail, and every field. */
export const firstTerms = (type: SentType): Terms => ({
  trigger: type.triggers[0]?.key ?? '',
  facilityId: null,
  heldBack: [],
});

export const sameTerms = (a: Terms, b: Terms) =>
  a.trigger === b.trigger &&
  a.facilityId === b.facilityId &&
  a.heldBack.length === b.heldBack.length &&
  a.heldBack.every((f) => b.heldBack.includes(f));

/** The names of the fields a rule leaves out, in the message's order; a key this release does not know is shown as it is. */
export const leftOutNames = (rule: Rule, type: SentType | undefined): string[] => {
  const known = type?.fields.filter((f) => rule.heldBackFields.includes(f.key)) ?? [];
  return [...known.map((f) => f.name), ...rule.heldBackFields.filter((key) => !known.some((f) => f.key === key))];
};

export const upperFirst = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

/** A version in one line, for the list: "When an arrest is recorded …, if the person is taken to County Jail; without 2 fields". */
export function ruleLine(rule: Rule): string {
  const left = rule.heldBackFields.length;
  return (
    `When ${rule.triggerName}` +
    (rule.facilityName ? `, if the person is taken to ${rule.facilityName}` : '') +
    (left ? `; without ${left} ${left === 1 ? 'field' : 'fields'}` : '')
  );
}

/** Where the connection stands with what it is sent, for its set-up step. */
export function ruleStep(
  connection: Connection,
  rules: Rules,
  dateOf: (utc: string) => string,
): { isDone: boolean; details: string[] } {
  const types = rules.messageTypes;
  const live = rules.rules.filter((r) => r.status === 'Live');
  const drafts = rules.rules.filter((r) => r.status === 'Draft');
  return {
    isDone: types.length > 0 && types.every((t) => live.some((r) => r.messageTypeKey === t.key)),
    details: [
      ...live.map(
        (r) =>
          `${r.messageTypeName}: version ${r.number}, live${r.wentLiveUtc ? ` since ${formatDate(dateOf(r.wentLiveUtc))}` : ''}`,
      ),
      ...drafts.map((r) => `${r.messageTypeName}: version ${r.number} is a draft`),
      ...(live.length
        ? inTestMode(connection.status)
          ? ['Nothing is sent by it until the connection is turned on']
          : []
        : ['Nothing is sent until a rule is live']),
    ],
  };
}
