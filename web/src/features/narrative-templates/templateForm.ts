// What an administrator types for a narrative template, checked as the server checks it (SaveNarrativeTemplateCommandValidator,
// NarrativeTemplates in the domain). The server stays the authority: a refusal is shown on its field.
export const templateLimits = { name: 100, text: 20_000, codes: 20 } as const;

/** Offense codes typed with commas, spaces or one to a line: each upper-cased, each once. */
export function parseCodes(typed: string): string[] {
  return [
    ...new Set(
      typed
        .split(/[\s,;]+/)
        .map((c) => c.trim().toUpperCase())
        .filter(Boolean),
    ),
  ];
}

export interface TemplateValues {
  name: string;
  codes: string;
  text: string;
}

export function checkTemplate(v: TemplateValues): Partial<Record<keyof TemplateValues, string>> {
  const errors: Partial<Record<keyof TemplateValues, string>> = {};
  if (!v.name.trim()) errors.name = 'Enter a name.';
  else if (v.name.trim().length > templateLimits.name)
    errors.name = `Must be ${templateLimits.name} characters or fewer.`;
  if (!v.text.trim()) errors.text = 'Enter the text of the template.';
  else if (v.text.length > templateLimits.text)
    errors.text = `Must be ${templateLimits.text.toLocaleString('en-US')} characters or fewer.`;
  if (parseCodes(v.codes).length > templateLimits.codes)
    errors.codes = `List at most ${templateLimits.codes} offense codes.`;
  return errors;
}

/** The start of a template's text for the list: its first lines, cut at a length. */
export function preview(text: string, max = 160): string {
  const flat = text.replace(/\s*\n\s*/g, ' / ').trim();
  return flat.length > max ? `${flat.slice(0, max).trimEnd()}…` : flat;
}
