// A connection's set-up as steps (the owner's Flow A: "six steps, always visible"), worked out from what the server says
// of it. The steps a connector has no use for are left out: an agreement where it needs none, the fields and codes where its
// messages are not mapped, a key where its system does not call in, the signing secret where we do not call it, and the rule where
// none of its messages is sent by one. The first step not done is the one to do next.
import { formatDate } from '../admin/dates';
import type { Connection, ConnectionActivity, MappingVersion } from './api';
import { keyStep, type ConnectionKeys } from './connectionKeys';
import { inTestMode } from './labels';
import { ruleStep, sendsByRule, type Rules } from './rules';
import { sendingStep, signs, type Sending } from './sending';

export type StepKey = 'name' | 'agreement' | 'fields' | 'codes' | 'test' | 'key' | 'sending' | 'rules' | 'live';

export interface SetUpStep {
  key: StepKey;
  title: string;
  isDone: boolean;
  /** What says whether it is done has not been read yet, or could not be: it is neither done nor to do. */
  isUnknown?: boolean;
  /** The connection works without it: never the next to do, and counted only once it is done. */
  isOptional?: boolean;
  /** Where it stands, one line each. */
  details: string[];
}

/** One message type's mapping in words: the version live and since when, and a draft still open. */
export function mappingLine(typeName: string, versions: readonly MappingVersion[], dateOf: (utc: string) => string) {
  const live = versions.find((v) => v.status === 'Live');
  const draft = versions.find((v) => v.status === 'Draft');
  const parts = [
    live &&
      `version ${live.number}${live.wentLiveUtc ? `, live since ${formatDate(dateOf(live.wentLiveUtc))}` : ', live'}`,
    draft && `version ${draft.number} is a draft`,
  ].filter(Boolean);
  return `${typeName}: ${parts.join('; ') || 'not matched yet'}`;
}

export function setUpSteps(
  connection: Connection,
  /** Undefined while they load, or where they could not be read. */
  mappings: readonly MappingVersion[] | undefined,
  activity: ConnectionActivity | undefined,
  /** Undefined while they load, where they could not be read, and for a connector whose system does not call in. */
  keys: ConnectionKeys | undefined,
  /** Undefined while it loads, where it could not be read, and for a connector that signs nothing. */
  sending: Sending | undefined,
  /** Undefined while they load, where they could not be read, and for a connector that sends nothing by a rule. */
  rules: Rules | undefined,
  /** The agency's calendar date (`yyyy-MM-dd`) of an instant the API gave. */
  dateOf: (utc: string) => string,
): SetUpStep[] {
  const { connector, agreement, status } = connection;
  const steps: SetUpStep[] = [{ key: 'name', title: 'Name it', isDone: true, details: [connection.name] }];

  if (connector?.needsAgreement) {
    const missing = connection.agreementMissing;
    steps.push({
      key: 'agreement',
      title: 'Record the agreement',
      isDone: missing.length === 0 && !connection.agreementReviewIsDue,
      details: missing.length
        ? [`Still needed: ${missing.join(', ')}`]
        : [`With ${agreement.otherParty}, next review ${formatDate(agreement.reviewDue)}`],
    });
  }

  if (connector?.mapped) {
    const types = connector.messageTypes.filter((t) => t.direction !== 'Outbound');
    // As the server asks before a test: each type it receives has a live mapping (InterfaceMappingRules.OutstandingStepsAsync).
    const isMapped =
      mappings !== undefined && types.every((t) => versionsOf(mappings, t).some((v) => v.status === 'Live'));
    steps.push({
      key: 'fields',
      title: 'Match their fields to ours',
      isDone: isMapped,
      isUnknown: mappings === undefined,
      details: mappings ? types.map((t) => mappingLine(t.name, versionsOf(mappings, t), dateOf)) : [],
    });
    const waiting = activity?.codesToAnswer ?? 0;
    steps.push({
      key: 'codes',
      title: 'Match their codes to ours',
      isDone: isMapped && activity !== undefined && waiting === 0,
      isUnknown: mappings === undefined || activity === undefined,
      details:
        !activity || !mappings
          ? []
          : waiting
            ? [
                `${waiting} ${waiting === 1 ? 'code has' : 'codes have'} no answer: a message that carries one is held for a person`,
              ]
            : [isMapped ? 'No code is waiting for an answer' : 'After the fields'],
    });
  }

  steps.push({
    key: 'test',
    title: 'Put it in test',
    isDone: status !== 'Setup',
    details: [
      status === 'Setup'
        ? !connection.connectorAvailable
          ? 'Its connector is not available to your agency, so it cannot be tested'
          : connection.outstandingSteps.length
            ? `First: ${connection.outstandingSteps.join('; ')}`
            : 'Ready to test. Test messages add nothing to your records.'
        : status === 'Test'
          ? 'Test messages add nothing to your records, and are deleted after 7 days.'
          : 'It was in test before it was turned on',
    ],
  });

  if (connector?.takesKeys)
    steps.push({
      key: 'key',
      title: 'Give the other system its key',
      isUnknown: keys === undefined,
      isOptional: !connector.needsKey,
      ...(keys ? keyStep(connection, keys, dateOf) : { isDone: false, details: [] }),
    });

  if (signs(connection))
    steps.push({
      key: 'sending',
      title: 'Get it ready to send',
      isUnknown: sending === undefined,
      ...(sending ? sendingStep(connection, sending, dateOf) : { isDone: false, details: [] }),
    });

  if (sendsByRule(connection))
    steps.push({
      key: 'rules',
      title: 'Say what is sent, and when',
      isUnknown: rules === undefined,
      ...(rules ? ruleStep(connection, rules, dateOf) : { isDone: false, details: [] }),
    });

  const blocked = inTestMode(status) ? connection.beforeLive : [];
  steps.push({
    key: 'live',
    title: 'Turn it on',
    isDone: !inTestMode(status),
    details: blocked.length
      ? [`First: ${blocked.join('; ')}`]
      : [status === 'Live' ? 'It is on' : status === 'Paused' ? 'It went live, and is paused now' : 'Ready to turn on'],
  });
  return steps;
}

const versionsOf = (mappings: readonly MappingVersion[], type: { key: string; version: number }) =>
  mappings.filter((m) => m.messageTypeKey === type.key && m.messageTypeVersion === type.version);
