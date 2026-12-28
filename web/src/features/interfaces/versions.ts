// What one version of a mapping or a rule says that another does not (roadmap 1G.0 PR 15b), for whoever is about to put one live
// or to bring an earlier one back. The versions are read as they are; nothing here asks the server to compare them.
import type { MappingLine, OurField } from './mappingApi';
import { describeChange, reads, type Lines } from './matching';
import { leftOutNames, upperFirst, type Rule, type SentType } from './rules';

/** One of our fields that two versions make another way; a side with no line does not match it. */
export interface MatchChange {
  field: OurField;
  before: MappingLine | undefined;
  after: MappingLine | undefined;
}

/** In our fields' order. A line for a field this release no longer has makes nothing, so it is no difference. */
export const matchChanges = (fields: readonly OurField[], before: Lines, after: Lines): MatchChange[] =>
  fields
    .map((field) => ({ field, before: before.get(field.key), after: after.get(field.key) }))
    .filter((c) => JSON.stringify(c.before) !== JSON.stringify(c.after));

const lowerFirst = (text: string) => text.charAt(0).toLowerCase() + text.slice(1);

/** "CALL_TYPE: match its codes", or that nothing makes the field. */
export function matchText(field: OurField, line: MappingLine | undefined): string {
  const from = line ? reads(line).filter((name) => name.trim()) : [];
  // A name taken out of its box leaves a line that reads nothing until the box is left.
  if (!line || (line.change !== 'Constant' && from.length === 0)) return 'Not matched';
  const how = describeChange(field, line);
  return from.length ? `${from.join(' and ')}: ${lowerFirst(how)}` : how;
}

/** What a rule says otherwise than `than` does, a short sentence for each slot; none when they say the same. */
export function ruleChanges(rule: Rule, than: Rule, type: SentType | undefined): string[] {
  const [mine, theirs] = [leftOutNames(rule, type), leftOutNames(than, type)];
  const [more, fewer] = [mine.filter((f) => !theirs.includes(f)), theirs.filter((f) => !mine.includes(f))];
  return [
    rule.trigger !== than.trigger && `Sent when ${rule.triggerName}`,
    rule.facilityId !== than.facilityId &&
      (rule.facilityId ? `Only for ${rule.facilityName ?? 'another jail'}` : 'For any jail'),
    more.length > 0 && `Also leaves out ${more.join(', ')}`,
    fewer.length > 0 && `Also sends ${fewer.join(', ')}`,
  ]
    .filter((c) => c !== false)
    .map(upperFirst);
}
