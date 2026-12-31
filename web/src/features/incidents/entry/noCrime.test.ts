import { describe, expect, it } from 'vitest';
import { articleOf } from './noCrime';
import { entryPattern } from './patterns';

const law = { adultAge: 18 };
const typed = (dateOfBirth: string) => ({
  fresh: { lastName: 'Okafor', firstName: 'Ada', middleName: '', dateOfBirth, phone: '' },
});
const onFile = (filedBirth?: string) => ({ nameId: 'n1', ...(filedBirth && { filedBirth }) });

describe('the article a missing person’s report is under', () => {
  it.each([
    ['the day before the 18th birthday', '2008-12-31', '2026-12-30', 'child'],
    ['the 18th birthday', '2008-12-31', '2026-12-31', 'adult'],
    ['a leap day’s 18th birthday not reached', '2008-02-29', '2026-02-28', 'child'],
    ['a leap day’s 18th birthday passed', '2008-02-29', '2026-03-01', 'adult'],
  ] as const)('goes by the age on the day the report was received: %s', (_, born, received, article) => {
    expect(articleOf(law, [typed(born)], received)).toBe(article);
    expect(articleOf(law, [onFile(born)], received)).toBe(article);
  });

  it('is either while nobody is missing yet, or an age is not known', () => {
    expect(articleOf(law, [], '2026-12-31')).toBe('either');
    expect(articleOf(law, [typed('')], '2026-12-31')).toBe('either');
    expect(articleOf(law, [onFile()], '2026-12-31')).toBe('either');
    expect(articleOf(law, [typed('2012-03-04')], '')).toBe('either');
  });

  it('is either for a child and an adult missing together, and one of them for two of an age', () => {
    expect(articleOf(law, [typed('2012-03-04'), onFile('1980-01-01')], '2026-12-31')).toBe('either');
    expect(articleOf(law, [typed('2012-03-04'), onFile()], '2026-12-31')).toBe('either');
    expect(articleOf(law, [typed('2012-03-04'), onFile('2010-01-01')], '2026-12-31')).toBe('child');
  });
});

describe('the help of the second time', () => {
  // The first may be left blank, and the server takes no second one without it: the page says so before the save does.
  it.each(['MissingPerson', 'WelfareCheck'])('says where it goes with the first left blank: %s', (pattern) => {
    const { whenLabels, whenHelps } = entryPattern(pattern) ?? {};
    expect(whenHelps?.occurredOn).toContain('Leave it blank');
    expect(whenHelps?.occurredTo).toContain(`With “${whenLabels?.occurredOn}” blank, it goes in the narrative`);
  });
});
