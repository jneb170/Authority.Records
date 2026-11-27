import { checkNarrative, narrativeLimits } from './NarrativesSection';

describe('a narrative before it is sent', () => {
  it('needs a title, as CreateNarrativeValidator does', () => {
    expect(checkNarrative({ title: '  ', content: 'Text' }).title).toBe('Enter a title.');
    expect(checkNarrative({ title: 'Initial report', content: '' })).toEqual({});
  });

  it('keeps the title and text within the domain limits', () => {
    expect(checkNarrative({ title: 'x'.repeat(narrativeLimits.title + 1), content: '' }).title).toMatch(/200/);
    expect(checkNarrative({ title: 'T', content: 'x'.repeat(narrativeLimits.content + 1) }).content).toMatch(
      /1,000,000/,
    );
  });
});
