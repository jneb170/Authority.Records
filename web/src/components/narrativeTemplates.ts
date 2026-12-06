// Putting a narrative template's text into the narrative being written (roadmap 2.4). Pure, so it is tested without a
// screen. A template never replaces what the writer typed: into an empty narrative it becomes the text; otherwise it is
// inserted at the cursor (after the selection, which stays), on a line of its own.
export interface Insertion {
  content: string;
  /** Where the cursor goes: the end of the inserted text. */
  caret: number;
}

export function insertTemplate(content: string, templateText: string, selectionStart: number, selectionEnd: number): Insertion {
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
