// What the NIBRS section says of the property, from the view and the code lists alone (roadmap 1.10N PR 7): the answers
// an offense is offered for its saved DE 7, a stored answer DE 7 no longer allows kept to be cleared, and "Property
// involved" in each state the view can be in.
import { describe, expect, it } from 'vitest';
import type { NibrsOffense } from './api';
import { itemsText, propertyAnswerOptions, propertyInvolvedText, reportedItems } from './property';
import { emptyNibrs, lists, noDrugPriority } from './testLists';

const offense = (code: string, de7: string | null, over: Partial<NibrsOffense> = {}): NibrsOffense => ({
  id: 'off-1',
  offenseCode: code,
  offenseName: code,
  crimeAgainst: 'Property',
  details: { attemptedCompleted: de7 },
  propertyLoss: null,
  propertyLossDerived: null,
  drugTypesNotSeized: [],
  ...over,
});

describe('the answers offered', () => {
  it("offers what the offense's saved DE 7 allows, a blank DE 7 as an attempt", () => {
    expect(propertyAnswerOptions(offense('35A', 'C'), lists).map((o) => o.id)).toEqual(['', '1']);
    expect(propertyAnswerOptions(offense('35A', 'A'), lists).map((o) => o.id)).toEqual(['', '1', '8']);
    expect(propertyAnswerOptions(offense('35A', null), lists).map((o) => o.id)).toEqual(['', '1', '8']);
  });

  it('offers nothing where the offense takes no answer: no property, or a completed robbery', () => {
    expect(propertyAnswerOptions(offense('13A', 'C'), lists)).toEqual([]);
    expect(propertyAnswerOptions(offense('120', 'C'), lists)).toEqual([]);
  });

  it('keeps a stored answer DE 7 no longer allows, marked, so it can be cleared', () => {
    const options = propertyAnswerOptions(offense('120', 'C', { propertyLoss: '8' }), lists);
    expect(options).toEqual([
      { id: '', label: 'Not answered' },
      { id: '8', label: 'Unknown (not allowed for this offense now: clear it)' },
    ]);
  });
});

describe('property involved', () => {
  it('says the answer, the derived None, withheld, the items on the report, or not answered', () => {
    const view = emptyNibrs();
    expect(propertyInvolvedText(offense('220', 'A', { propertyLoss: '8' }), view, lists)).toBe('Unknown');
    expect(propertyInvolvedText(offense('220', 'A', { propertyLossDerived: '1' }), view, lists)).toBe(
      'None (derived: every offense that uses property was attempted)',
    );
    const withheld = emptyNibrs({ property: { withheld: true, segments: null, drugPriority: null } });
    expect(propertyInvolvedText(offense('220', 'C'), withheld, lists)).toBe('Withheld');
    expect(propertyInvolvedText(offense('220', 'C'), view, lists)).toBe('Not answered');
  });

  it("names the report's items, never those of a None or Unknown segment", () => {
    const description = (itemNumbers: number[]) => ({
      code: '07',
      label: '07 = Computer Hardware/Software',
      value: 1,
      dateRecovered: null,
      itemNumbers,
      valueFixed: false,
    });
    const segment = (lossType: string, itemNumbers: number[]) => ({
      lossType,
      lossTypeLabel: lossType,
      descriptions: [description(itemNumbers)],
      stolenVehicles: null,
      recoveredVehicles: null,
      drugs: [],
      derived: false,
    });
    const view = emptyNibrs({
      property: {
        withheld: false,
        segments: [segment('5', [4, 2]), segment('7', [2, 1]), segment('8', [9])],
        drugPriority: noDrugPriority,
      },
    });
    expect(reportedItems(view)).toEqual([1, 2, 4]);
    expect(itemsText([3])).toBe('item 3');
    expect(itemsText([1, 2, 4])).toBe('items 1, 2 and 4');
  });
});
