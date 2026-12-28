// Putting a narrative template's text into the narrative being written (roadmap 2.4), and what the writer's list calls a
// template (roadmap 3.11, D32). Pure, so it is tested without a screen. A template never replaces what the writer typed: into an empty narrative it becomes the text; otherwise it is
// inserted at the cursor (after the selection, which stays), on a line of its own.
import type { NarrativeTemplateChoice } from '../api/narrativeTemplates';

export interface Insertion {
  content: string;
  /** Where the cursor goes: the end of the inserted text. */
  caret: number;
}

export function insertTemplate(
  content: string,
  templateText: string,
  selectionStart: number,
  selectionEnd: number,
): Insertion {
  if (content.trim() === '') return { content: templateText, caret: templateText.length };
  // After the selection, so selected text is kept; a position outside the text (a box never focused) is the end.
  const at = Math.min(Math.max(selectionEnd >= selectionStart ? selectionEnd : selectionStart, 0), content.length);
  const before = content.slice(0, at);
  const after = content.slice(at);
  const lead = before === '' || before.endsWith('\n') ? '' : '\n\n';
  const trail = after === '' || after.startsWith('\n') ? '' : '\n\n';
  const inserted = lead + templateText + trail;
  return { content: before + inserted + after, caret: before.length + lead.length + templateText.length };
}

/**
 * The template's name in the writer's list, with whose it is after it. An agency's own says nothing, being the usual case, so a
 * list of only those reads as it always did; two of one name from different layers are told apart.
 */
export function templateLabel({
  name,
  from,
  roleName,
}: Pick<NarrativeTemplateChoice, 'name' | 'from' | 'roleName'>): string {
  switch (from) {
    case 'User':
      return `${name} (my own)`;
    case 'Role':
      return roleName ? `${name} (${roleName})` : `${name} (my role)`;
    case 'Region':
      return `${name} (from the region)`;
    default:
      return name;
  }
}
