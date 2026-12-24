import { ApiProblem } from '../../api/problems';
import {
  checkSection,
  clearRequest,
  noTakesAway,
  pointLabel,
  pointState,
  refusedFields,
  saysMore,
  stillOnReport,
  toRequest,
  typedFrom,
  victimKey,
  whichKey,
  withAnswer,
  withListed,
  withVictim,
  lethalityChoices,
  type FamilyViolencePoint,
} from './familyViolence';
import { answeredSection, at, child, emptySection, harlow, witness } from './familyViolenceFixtures';

const ask = { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' };

describe('what a save of the family violence section sends', () => {
  it('sends the section back as it was read when nothing changed', () => {
    const record = answeredSection();
    const typed = typedFrom(record);
    expect(saysMore(record, typed)).toBe(false);
    expect(toRequest(record, typed)).toEqual({
      expectedVersion: 'v1',
      answer: 'Yes',
      childrenPresent: true,
      deadlyWeapon: false,
      earlierViolence: 'Unknown',
      orderRequestedBy: 'NotRequested',
      fosterHome: true,
      fosterHomeReportedAt: { at: '2026-06-15T01:10:00', choice: null },
      suspectMilitary: false,
      militaryNoticeAt: null,
      victims: [
        {
          involvementId: harlow,
          noticeGivenAt: { at: '2026-06-14T22:05:00', choice: null },
          noticeNotGiven: null,
          breathingImpeded: true,
          injury: 'Visible',
          injuriesPhotographed: true,
          lethality: null,
        },
        {
          involvementId: child,
          noticeGivenAt: null,
          noticeNotGiven: 'Child',
          breathingImpeded: null,
          injury: 'None',
          injuriesPhotographed: null,
          lethality: null,
        },
      ],
      entryTimeZoneId: 'America/Chicago',
    });
  });

  it('keeps only the written notices under a "no", and says that it takes the rest away', () => {
    const record = answeredSection();
    let typed = withAnswer(record, typedFrom(record), 'No');
    expect(noTakesAway(typed)).toBe(true);
    // A victim nobody answered the notice for says nothing under a "no".
    typed = withVictim(typed, child, { notice: '' });
    expect(toRequest(record, typed)).toMatchObject({
      answer: 'No',
      childrenPresent: null,
      deadlyWeapon: null,
      earlierViolence: null,
      orderRequestedBy: null,
      fosterHome: null,
      fosterHomeReportedAt: null,
      suspectMilitary: null,
      victims: [
        {
          involvementId: harlow,
          noticeGivenAt: { at: '2026-06-14T22:05:00', choice: null },
          breathingImpeded: null,
          injury: null,
          injuriesPhotographed: null,
        },
      ],
    });
    expect(noTakesAway(withAnswer(emptySection(), typedFrom(emptySection()), 'No'))).toBe(false);
  });

  it('leaves out what an answer no longer asks: a time without its yes, photographs without an injury', () => {
    const record = answeredSection();
    let typed = { ...typedFrom(record), fosterHome: 'no' };
    typed = withVictim(typed, harlow, { injury: 'None', notice: 'no', noticeNotGiven: 'Refused' });
    const sent = toRequest(record, typed);
    expect(sent.fosterHomeReportedAt).toBeNull();
    expect(sent.victims?.[0]).toMatchObject({
      noticeGivenAt: null,
      noticeNotGiven: 'Refused',
      injury: 'None',
      injuriesPhotographed: null,
    });
  });

  it('takes the whole section back', () => {
    const sent = clearRequest(answeredSection());
    expect(sent).toMatchObject({ expectedVersion: 'v1', answer: null, childrenPresent: null, fosterHome: null });
    expect(sent.victims).toEqual([]);
  });
});

describe('who is listed', () => {
  it('starts a section with the victims of the report, and never adds them again', () => {
    const record = emptySection();
    const begun = withAnswer(record, typedFrom(record), 'Possible');
    expect(begun.listed).toEqual([harlow, child]);
    const without = withListed(record, begun, child, false);
    expect(withAnswer(record, without, 'Yes').listed).toEqual([harlow]);
    const no = withAnswer(record, typedFrom(record), 'No');
    expect(no.listed).toEqual([]);
    // A "no" pressed or saved by mistake is no start: the yes after it lists them.
    expect(withAnswer(record, no, 'Yes').listed).toEqual([harlow, child]);
  });

  it('keeps what was typed of a person taken off and put back, in the order of the report', () => {
    const record = answeredSection();
    let typed = withListed(record, typedFrom(record), witness, true);
    typed = withListed(record, withListed(record, typed, harlow, false), harlow, true);
    expect(typed.listed).toEqual([harlow, child, witness]);
    expect(toRequest(record, typed).victims?.[0]).toMatchObject({ breathingImpeded: true, injury: 'Visible' });
  });
});

it('offers a lethality result where the agency makes the assessments, and elsewhere only the one already recorded', () => {
  const codes = (record: ReturnType<typeof answeredSection>, id: string) =>
    lethalityChoices(record, id).map((c) => c.code);
  expect(codes(answeredSection({ asksLethality: true }), child)).toEqual(['HighDanger', 'NotDone']);
  const off = answeredSection();
  expect(codes(off, harlow)).toEqual([]);
  const kept = {
    ...off,
    victims: off.victims.map((v) => (v.involvementId === harlow ? { ...v, lethality: 'NotDone' } : v)),
  };
  expect(codes(kept, harlow)).toEqual(['NotDone']);
  expect(codes(kept, child)).toEqual([]);
});

it('leaves out a victim taken off the report while the form is open, and takes that for no input', () => {
  const read = answeredSection();
  const now = { ...read, people: read.people.filter((p) => p.involvementId !== harlow) };
  expect(stillOnReport(now, typedFrom(read)).listed).toEqual([child]);
  expect(toRequest(now, typedFrom(read)).victims?.map((v) => v.involvementId)).toEqual([child]);
  expect(saysMore(now, typedFrom(read))).toBe(false);
});

describe('what is said before anything is sent', () => {
  it('asks for the answer, the time of a notice given and the reason of one that was not', () => {
    const record = emptySection();
    expect(checkSection(record, typedFrom(record), ask)).toEqual({ answer: 'Say whether this is family violence.' });
    let typed = withAnswer(record, typedFrom(record), 'Yes');
    // Not saying is allowed: the section then says what is still owed.
    expect(checkSection(record, typed, ask)).toEqual({});
    typed = withVictim(withVictim(typed, harlow, { notice: 'yes' }), child, { notice: 'no' });
    expect(checkSection(record, typed, ask)).toEqual({
      [victimKey(harlow, 'noticeGivenAt')]: 'Enter when the notice was given.',
      [victimKey(child, 'noticeNotGiven')]: 'Choose why the notice was not given.',
    });
  });

  it('asks which of the two for a time that happened twice, and refuses one the clocks skipped', () => {
    const record = emptySection();
    const key = victimKey(harlow, 'noticeGivenAt');
    const given = (value: string, which?: 'earlier' | 'later') =>
      withVictim(withAnswer(record, typedFrom(record), 'Yes'), harlow, {
        notice: 'yes',
        noticeGivenAt: { value, which },
      });
    expect(checkSection(record, given('2026-11-01T01:30'), ask)).toEqual({
      [whichKey(key)]: 'Choose which of the two times you mean.',
    });
    expect(checkSection(record, given('2026-11-01T01:30', 'later'), ask)).toEqual({});
    expect(toRequest(record, given('2026-11-01T01:30', 'later')).victims?.[0]?.noticeGivenAt).toEqual({
      at: '2026-11-01T01:30:00',
      choice: 0,
    });
    expect(checkSection(record, given('2026-03-08T02:30'), ask)[key]).toMatch(/does not exist/);
  });
});

describe('a refused save', () => {
  const refuse = (errors: Record<string, string[]>) =>
    new ApiProblem(400, {
      status: 400,
      code: 'validation',
      title: 'Invalid',
      detail: 'Check the fields.',
      errors,
    } as never);

  it('puts each refusal on the victim that the save sent in that place', () => {
    const record = answeredSection();
    const typed = withListed(record, typedFrom(record), harlow, false);
    const refused = refusedFields(
      refuse({
        'Victims[0].NoticeNotGiven': ['Not one of the answers.'],
        fosterHomeReportedAt: ['It cannot be in the future.'],
        Section: ['Send the section.'],
      }),
      toRequest(record, typed),
      record.timeZoneId,
    );
    expect(refused?.errors).toEqual({
      [victimKey(child, 'noticeNotGiven')]: 'Not one of the answers.',
      fosterHomeReportedAt: 'It cannot be in the future.',
    });
    expect(refused?.other).toEqual(['Send the section.']);
  });

  it('asks which time where the server says that it happened twice', () => {
    const record = emptySection();
    const typed = withVictim(withAnswer(record, typedFrom(record), 'Yes'), harlow, {
      notice: 'yes',
      noticeGivenAt: { value: '2026-11-01T01:30' },
    });
    const key = victimKey(harlow, 'noticeGivenAt');
    const refused = refusedFields(
      refuse({ 'Victims[0].NoticeGivenAt': ['That time happened twice.'] }),
      toRequest(record, typed),
      record.timeZoneId,
    );
    expect(refused).toEqual({ errors: { [whichKey(key)]: 'That time happened twice.' }, other: [], twice: [key] });
  });

  it('leaves a refusal that is about no field to be shown as it is', () => {
    const problem = new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Changed' } as never);
    expect(refusedFields(problem, toRequest(emptySection(), typedFrom(emptySection())), 'America/Chicago')).toBe(
      undefined,
    );
  });
});

describe('what is still owed', () => {
  const point = (change: Partial<FamilyViolencePoint>): FamilyViolencePoint => ({
    code: 'foster-home',
    state: 'due',
    text: 'Tell the department.',
    law: null,
    involvementId: null,
    dueAt: at('2026-06-15T23:30:00', '2026-06-16T04:30:00'),
    ...change,
  });
  const format = (t: { at: string }) => t.at;

  it('has a name for each code the server gives, and still says one it does not know', () => {
    const codes = ['answer', 'victims', 'notice', 'unlisted', 'relationship', 'breathing', 'emergency-order'];
    const labels = [...codes, 'photos', 'lethality', 'foster-home', 'military-notice'].map((code) =>
      pointLabel(point({ code })),
    );
    expect(new Set(labels).size).toBe(11);
    expect(labels).not.toContain('Family violence');
    expect(pointLabel(point({ code: 'something-new' }))).toBe('Family violence');
  });

  it('says in words how each stands, and calls a deadline past once it is', () => {
    const before = Date.parse('2026-06-16T04:00:00Z');
    expect(pointState(point({}), before, format)).toEqual({ tone: 'due', text: 'Due by 2026-06-15T23:30:00' });
    expect(pointState(point({}), before + 3_600_000, format).tone).toBe('past');
    expect(pointState(point({ state: 'past' }), before, format).text).toBe('Was due by 2026-06-15T23:30:00');
    expect(pointState(point({ state: 'missing', dueAt: null }), before, format).text).toBe('Still to do');
    expect(pointState(point({ state: 'note', dueAt: null }), before, format).tone).toBe('note');
  });
});
