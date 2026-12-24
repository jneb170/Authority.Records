import { describe, expect, it } from 'vitest';
import type { ReleaseCopyElement } from './api';
import { applySpans, composePreview, findOccurrences, mergeSpans, pieces, spansOf, type TextSpan } from './copyText';
import cases from './spanMergeCases.json';
import { description, element, testCopy } from './testRelease';

/** The item at `i`, or a failed test. */
function at<T>(items: readonly T[], i: number): T {
  const item = items[i];
  if (item === undefined) throw new Error(`No item ${i}`);
  return item;
}

const span = (over: Partial<TextSpan> & Pick<TextSpan, 'start' | 'length'>): TextSpan => ({
  reasonCode: 'X',
  replacement: null,
  citation: 'Cite X',
  mandatory: false,
  ...over,
});

describe('mergeSpans (ReleaseSpanFinder.Merge)', () => {
  // The cases the server's own test reads too (ReleaseSpanMergeSharedCasesTests), so these are its output, not a copy.
  it.each(cases)('shared case: $name', ({ input, expected }) => {
    const withCitation = (s: Omit<TextSpan, 'citation'>): TextSpan => ({ ...s, citation: 'Cite' });
    const merged = mergeSpans(input.map(withCitation)).map((s) => ({
      start: s.start,
      length: s.length,
      reasonCode: s.reasonCode,
      replacement: s.replacement,
      mandatory: s.mandatory,
    }));
    expect(merged).toEqual(expected);
  });

  it('joins overlapping and touching spans, keeping the mandatory reason', () => {
    const merged = mergeSpans([
      span({ start: 5, length: 3, reasonCode: 'CLERK', citation: 'Clerk cite' }),
      span({ start: 0, length: 5, reasonCode: 'SYS', citation: 'Sys cite', mandatory: true }),
      span({ start: 20, length: 2 }),
    ]);
    expect(merged).toEqual([
      { start: 0, length: 8, reasonCode: 'SYS', citation: 'Sys cite', replacement: null, mandatory: true },
      span({ start: 20, length: 2 }),
    ]);
  });

  it('takes a later mandatory reason over an earlier clerk one', () => {
    const [run] = mergeSpans([
      span({ start: 0, length: 6, reasonCode: 'CLERK' }),
      span({ start: 2, length: 2, reasonCode: 'SYS', citation: 'Sys', mandatory: true }),
    ]);
    expect(run).toMatchObject({ start: 0, length: 6, reasonCode: 'SYS', citation: 'Sys', mandatory: true });
  });

  it('keeps a pseudonym only when every part shares it', () => {
    expect(
      mergeSpans([
        span({ start: 0, length: 4, replacement: 'A.B.' }),
        span({ start: 2, length: 4, replacement: 'A.B.' }),
      ]),
    ).toMatchObject([{ start: 0, length: 6, replacement: 'A.B.' }]);
    expect(
      mergeSpans([span({ start: 0, length: 4, replacement: 'A.B.' }), span({ start: 3, length: 4 })]),
    ).toMatchObject([{ start: 0, length: 7, replacement: null }]);
  });

  it('drops empty spans', () => {
    expect(mergeSpans([span({ start: 1, length: 0 })])).toEqual([]);
  });
});

describe('applySpans (ReleaseSpanFinder.Apply)', () => {
  it('replaces each run by its pseudonym in brackets or its withheld placeholder', () => {
    const copy = testCopy();
    const desc = at(at(copy.sections, 0).elements, 2);
    expect(applySpans(description, mergeSpans(spansOf(desc, copy.reasons)))).toBe(
      "[T.S.] reports a former partner followed her home. Call [Withheld: Gov't Code 552.101].",
    );
  });

  it('never lets withheld text through, wherever the spans sit', () => {
    const text = 'Licence TX12345678 seen.';
    const out = applySpans(text, mergeSpans([span({ start: 8, length: 10, citation: "Gov't Code 552.130" })]));
    expect(out).toBe("Licence [Withheld: Gov't Code 552.130] seen.");
    expect(out).not.toContain('TX12345678');
  });
});

describe('pieces', () => {
  it('cuts the record text at the runs, keeping every offset', () => {
    const copy = testCopy();
    const parts = pieces(description, spansOf(at(at(copy.sections, 0).elements, 2), copy.reasons));
    expect(parts.map((p) => p.kind)).toEqual(['span', 'text', 'span', 'text']);
    expect(parts.map((p) => p.text).join('')).toBe(description);
    expect(parts[2]).toMatchObject({ start: 65, text: '972-555-0100' });
  });
});

describe('findOccurrences', () => {
  it('finds whole words in any case', () => {
    expect(findOccurrences('Ann met ANN at Annex.', 'ann')).toEqual([
      { start: 0, length: 3 },
      { start: 8, length: 3 },
    ]);
  });

  it('finds a phrase across any run of spaces, and text that is not a word as typed', () => {
    expect(findOccurrences('the  red car; $240 taken', 'red car')).toEqual([{ start: 5, length: 7 }]);
    expect(findOccurrences('the  red car; $240 taken', '$240')).toEqual([{ start: 14, length: 4 }]);
  });

  it('finds nothing for blank words', () => {
    expect(findOccurrences('text', '  ')).toEqual([]);
  });
});

describe('composePreview (ReleaseCopyReport.Compose)', () => {
  it('shows undecided items as such and counts them', () => {
    const preview = composePreview(testCopy());
    expect(preview.undecided).toBe(3);
    expect(preview.heading).toBe('Incident 26-004600');
    const report = at(
      preview.sections.filter((s) => s.title === 'Offense report'),
      0,
    );
    expect(report.blocks).toContainEqual({
      kind: 'field',
      label: 'Location',
      value: '[Not decided yet]',
      undecided: true,
      placeholder: true,
    });
  });

  it('prints protected items as one line, never in place, and never names the person', () => {
    const copy = testCopy();
    const preview = composePreview(copy);
    expect(preview.protectedLine).toBe("Information confidential by law was withheld (Gov't Code 552.101).");
    const persons = at(
      preview.sections.filter((s) => s.title === 'Persons'),
      0,
    );
    expect(persons.blocks.map((b) => b.label)).not.toContain('Person 1, sex, race and age');
    expect(preview.withheld).toEqual([]);
  });

  it('prints included free text with its runs replaced, and lists the clerk’s withheld parts', () => {
    const copy = testCopy();
    const desc = at(at(copy.sections, 0).elements, 2);
    at(copy.sections, 0).elements[2] = {
      ...desc,
      decision: 'Included',
      reviewed: true,
      clerkSpans: [{ start: 24, length: 16, reasonCode: 'TX-552.108(a)(1)' }],
    };
    const preview = composePreview(copy);
    const text = at(preview.sections, 0).blocks.find((b) => b.label === 'Description');
    expect(text).toMatchObject({
      kind: 'text',
      label: 'Description',
      text: "[T.S.] reports [Withheld: Gov't Code 552.108(a)(1)] followed her home. Call [Withheld: Gov't Code 552.101].",
    });
    // Only the copy's own placeholders are set apart: the record's words are plain.
    expect(text?.kind === 'text' && text.parts).toEqual([
      { text: '[T.S.]', placeholder: true },
      { text: ' reports ', placeholder: false },
      { text: "[Withheld: Gov't Code 552.108(a)(1)]", placeholder: true },
      { text: ' followed her home. Call ', placeholder: false },
      { text: "[Withheld: Gov't Code 552.101]", placeholder: true },
      { text: '.', placeholder: false },
    ]);
    expect(preview.withheld).toEqual([{ label: 'Description, part', citation: "Gov't Code 552.108(a)(1)" }]);
    expect(JSON.stringify(preview)).not.toContain('Sandoval');
    expect(JSON.stringify(preview)).not.toContain('555-0100');
  });

  it('prints an address that is text among the fields, where every other address is, with its runs replaced', () => {
    const text = 'c/o Ada Vee, 12 Vee Ln';
    const contact = (over: Partial<ReleaseCopyElement>) =>
      composePreview(
        testCopy({
          sections: [
            {
              title: 'Persons',
              elements: [
                element({ key: 'person.a.contact', label: 'Address', isFreeText: true, value: text, ...over }),
                element({ key: 'person.a.role', label: 'Person', value: 'Witness', decision: 'Included' }),
              ],
            },
          ],
        }),
      ).sections[0]?.blocks[0];
    expect(
      contact({
        decision: 'Included',
        reviewed: true,
        clerkSpans: [{ start: 4, length: 7, reasonCode: 'TX-552.108(a)(1)' }],
      }),
    ).toEqual({ kind: 'field', label: 'Address', value: "c/o [Withheld: Gov't Code 552.108(a)(1)], 12 Vee Ln" });
    expect(contact({ decision: null })).toMatchObject({ kind: 'field', undecided: true });
    expect(contact({ decision: 'Withheld', reasonCode: 'TX-552.108(a)(1)', printedCitation: 'the law' })).toMatchObject(
      { kind: 'field', value: '[Withheld: the law]' },
    );
  });

  it('lists what a court order withholds under its own law only where the agency cites it, and never before it is recorded', () => {
    const withheld = (over: Partial<ReleaseCopyElement>) =>
      composePreview(
        testCopy({
          sections: [
            {
              title: 'Persons',
              elements: [
                element({
                  key: 'person.bbbb.name',
                  label: 'Person 2, name',
                  value: null,
                  protection: 'Withheld',
                  decision: 'Withheld',
                  ...over,
                }),
              ],
            },
          ],
        }),
      );
    // Cited with everything confidential by law, the default: the server sends the one reason every protected item has.
    const shared = withheld({ reasonCode: 'TX-PROTECTED' });
    expect([Boolean(shared.protectedLine), shared.withheld]).toEqual([true, []]);
    // Under its own law, where the agency chose so.
    const own = withheld({ reasonCode: 'TX-552.142', printedCitation: "Gov't Code 552.142" });
    expect(own.withheld).toEqual([{ label: 'Person 2, name', citation: "Gov't Code 552.142" }]);
    // Withheld for the clerk's own reason before the order came.
    const pending = withheld({ reasonCode: 'TX-552.108(a)(1)', protectionPending: true });
    expect([Boolean(pending.protectedLine), pending.withheld]).toEqual([true, []]);
  });

  it('says that something was withheld when the law withholds what the reader cannot open', () => {
    const nothing = testCopy({ sections: [] });
    expect(composePreview(nothing).protectedLine).toBeUndefined();
    const unseen = composePreview({ ...nothing, withholdsUnseen: true });
    expect([unseen.protectedLine, unseen.withheld]).toEqual([nothing.protectedLine, []]);
  });

  it('withholds an element by the citation stored with its decision, and leaves out a section with nothing included', () => {
    const copy = testCopy({
      sections: [
        {
          title: 'Narratives',
          elements: [
            element({
              key: 'narrative.n1',
              label: 'Narrative 1',
              isFreeText: true,
              value: 'Secret text',
              decision: 'Withheld',
              reasonCode: 'TX-552.108(a)(1)',
              printedCitation: "Gov't Code 552.108(a)(1) as stored",
            }),
          ],
        },
      ],
    });
    const preview = composePreview(copy);
    expect(preview.sections).toEqual([]);
    expect(preview.withheld).toEqual([{ label: 'Narrative 1', citation: "Gov't Code 552.108(a)(1) as stored" }]);
    expect(preview.heading).toBe('Incident report');
    expect(JSON.stringify(preview)).not.toContain('Secret text');
  });

  it('treats a decision the record no longer allows as undecided', () => {
    const copy = testCopy({
      sections: [
        {
          title: 'Offense report',
          elements: [
            element({
              key: 'incident.number',
              label: 'Incident number',
              decision: 'Included',
              changedSinceDecided: true,
            }),
          ],
        },
      ],
    });
    const preview = composePreview(copy);
    expect(preview.undecided).toBe(1);
    expect(preview.heading).toBe('Incident report');
  });

  it('prints a part the reader cannot read as the issue does: included in place, withheld on the list', () => {
    const copy = testCopy({
      sections: [
        {
          title: 'Arrests',
          elements: [
            element({ key: 'arrests', label: 'Arrests', value: null, protection: 'Unreadable', decision: 'Included' }),
          ],
        },
        {
          title: 'Narratives',
          elements: [
            element({
              key: 'narratives',
              label: 'Narratives',
              value: null,
              protection: 'Unreadable',
              decision: 'Withheld',
              reasonCode: 'TX-552.108(a)(1)',
              printedCitation: "Gov't Code 552.108(a)(1)",
            }),
          ],
        },
      ],
    });
    const preview = composePreview(copy);
    expect(preview.sections).toEqual([
      {
        title: 'Arrests',
        blocks: [{ kind: 'field', label: 'Arrests', value: '[A part you cannot read]', placeholder: true }],
      },
    ]);
    expect(preview.withheld).toEqual([{ label: 'Narratives', citation: "Gov't Code 552.108(a)(1)" }]);
    expect(preview.undecided).toBe(0);
  });

  it('leaves brackets in the record’s own words plain', () => {
    const copy = testCopy({
      sections: [
        {
          title: 'Narratives',
          elements: [
            element({
              key: 'narrative.n1',
              label: 'Narrative 1',
              isFreeText: true,
              value: 'He said [unintelligible] and left.',
              decision: 'Included',
              reviewed: true,
            }),
          ],
        },
      ],
    });
    const block = composePreview(copy).sections[0]?.blocks[0];
    expect(block?.kind === 'text' && block.parts).toEqual([
      { text: 'He said [unintelligible] and left.', placeholder: false },
    ]);
  });
});
