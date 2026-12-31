import { describe, expect, it } from 'vitest';
import { ApiProblem } from '../../../api/problems';
import { withAnswer, withListed, withVictim, type TypedSection } from '../familyViolence';
import { pairKey } from './assault';
import {
  breathingBesideSimple,
  holdSection,
  joinedSection,
  listable,
  militaryToSay,
  noSection,
  refusedSection,
  sectionNow,
  sectionRecord,
  signsOfViolence,
  violencePart,
  violenceRequest,
  type HeldSection,
  type Listable,
  type ViolenceForEntry,
} from './violence';

const asks: ViolenceForEntry = {
  timeZoneId: 'America/Chicago',
  asksByStateLaw: true,
  asksLethality: false,
  choices: {
    answers: [],
    noticeReasons: [],
    injuries: [],
    earlierViolence: [],
    orderRequesters: [],
    lethalityResults: [],
  },
  signRelationships: ['SE', 'CO'],
  law: null,
  assaultMilitaryLaw: 'Code of Criminal Procedure art. 2A.202',
};
const roles = [
  { id: 'r-v', value: 'Victim', label: 'Victim' },
  { id: 'r-s', value: 'Suspect', label: 'Suspect' },
  { id: 'r-r', value: 'ReportingParty', label: 'Reporting party' },
];
const ana: Listable = { ref: 'p1', roleId: 'r-v', roleLabel: 'Victim', isVictim: true };
const ben: Listable = { ref: 'p2', roleId: 'r-r', roleLabel: 'Reporting party', isVictim: false };
const cam: Listable = { ref: 'p3', roleId: 'r-v', roleLabel: 'Victim', isVictim: true };
const answered = (answer: string, over: Partial<HeldSection> = {}): HeldSection => ({ ...noSection, answer, ...over });
/** What the fields do with a change, on the page: they see the section as it stands and say what it becomes. */
const change = (held: HeldSection, people: Listable[], to: (typed: TypedSection) => TypedSection) =>
  holdSection(held, people, to(sectionNow(held, people)));

describe('who the section can list', () => {
  it('is each person once, by their victim’s role first, never a suspect alone or a business', () => {
    const people = [
      { ref: 'p1', roleIds: ['r-r', 'r-v'] },
      { ref: 'p2', roleIds: ['r-s', 'r-r'] },
      { ref: 'p3', roleIds: ['r-s'] },
      { ref: 'p4', roleIds: ['r-v'], organization: true },
    ];
    expect(listable(people, roles)).toEqual([ana, ben]);
  });

  it('is every victim once it is or may be family violence, also one entered later', () => {
    expect(sectionNow(noSection, [ana, ben]).listed).toEqual([]);
    expect(sectionNow(answered('Yes'), [ana, ben]).listed).toEqual(['p1']);
    expect(sectionNow(answered('Possible'), [ana, ben, cam]).listed).toEqual(['p1', 'p3']);
    expect(sectionNow(answered('No'), [ana, ben]).listed).toEqual([]);
  });

  it('leaves off whom the officer took off, and keeps whom they ticked', () => {
    const people = [ana, ben];
    const record = sectionRecord(asks, people);
    const off = change(answered('Yes'), people, (t) => withListed(record, t, 'p1', false));
    expect([off.listed, off.takenOff]).toEqual([[], ['p1']]);
    const both = change(off, people, (t) => withListed(record, t, 'p2', true));
    expect(sectionNow(both, [ana, ben, cam]).listed).toEqual(['p2', 'p3']);
    const back = change(both, people, (t) => withListed(record, t, 'p1', true));
    expect(sectionNow(back, people).listed).toEqual(['p1', 'p2']);
  });

  it('is nobody’s choice where another answer lists the victims: with a no they go again', () => {
    const people = [ana];
    const record = sectionRecord(asks, people);
    const yes = change(noSection, people, (t) => withAnswer(record, t, 'Yes'));
    expect([yes.answer, yes.listed]).toEqual(['Yes', []]);
    const no = change(yes, people, (t) => withAnswer(record, t, 'No'));
    expect(sectionNow(no, people).listed).toEqual([]);
    // A notice that was answered is kept under a "no" (D13).
    const told = change(yes, people, (t) => withVictim(t, 'p1', { notice: 'yes' }));
    expect(sectionNow({ ...told, answer: 'No' }, people).listed).toEqual(['p1']);
  });

  it('goes with an entry that went into another one, as the same record on file', () => {
    const held = answered('Yes', { takenOff: ['p3'], listed: ['p2'] });
    const typed = withVictim(held, 'p3', { injury: 'Visible' });
    const people = [{ ref: 'p1', joined: ['p3'] }, { ref: 'p2' }];
    const joined = joinedSection({ ...held, ...typed }, people, ['p2']);
    expect([joined.listed, joined.victims.p1?.injury]).toEqual([['p2'], 'Visible']);
    expect(joinedSection(held, [{ ref: 'p1' }], [])).toBe(held);
  });

  it('joins a duplicate’s answers question by question, and keeps the entry’s own where both have one', () => {
    const time = { value: '2026-12-24T09:10' };
    const one = withVictim(answered('Yes'), 'p1', { injury: 'Visible', breathingImpeded: 'no' });
    const both = withVictim(one, 'p3', {
      notice: 'yes',
      noticeGivenAt: time,
      injury: 'Reported',
      injuriesPhotographed: 'yes',
      breathingImpeded: 'yes',
      lethality: 'High',
    });
    const joined = joinedSection({ ...answered('Yes'), ...both }, [{ ref: 'p1', joined: ['p3'] }], []);
    expect(joined.victims.p1).toEqual({
      notice: 'yes',
      noticeGivenAt: time,
      noticeNotGiven: '',
      injury: 'Visible',
      // Of the other entry's injury, so it does not go with this one's.
      injuriesPhotographed: '',
      breathingImpeded: 'no',
      lethality: 'High',
    });
  });

  it('takes nobody off the list for a duplicate that was unticked, and keeps off whom no entry had on it', () => {
    const people = [{ ref: 'p1', joined: ['p3'] }];
    const onList = (takenOff: string[], before: string[]) =>
      sectionNow(joinedSection(answered('Yes', { takenOff }), people, before), [ana]).listed;
    expect(onList(['p3'], ['p1'])).toEqual(['p1']);
    expect(onList(['p1'], ['p3'])).toEqual(['p1']);
    expect(onList(['p1', 'p3'], [])).toEqual([]);
    // The duplicate never stood there (a witness, say), so it does not put them back.
    expect(onList(['p1'], [])).toEqual([]);
    // Once: what the officer unticks afterwards stands when the save works the fold out again.
    const joined = joinedSection(answered('Yes'), people, ['p1', 'p3']);
    const off = change(joined, [ana], (t) => withListed(sectionRecord(asks, [ana]), t, 'p1', false));
    expect(sectionNow(joinedSection(off, people, []), [ana]).listed).toEqual([]);
  });

  it('lists every victim on a yes, also one ticked for a notice and unticked under a no', () => {
    const record = sectionRecord(asks, [ana]);
    const no = change(noSection, [ana], (t) => withAnswer(record, t, 'No'));
    const ticked = change(no, [ana], (t) => withListed(record, t, 'p1', true));
    const unticked = change(ticked, [ana], (t) => withListed(record, t, 'p1', false));
    expect(sectionNow(unticked, [ana]).listed).toEqual([]);
    const yes = change(unticked, [ana], (t) => withAnswer(record, t, 'Yes'));
    expect(sectionNow(yes, [ana]).listed).toEqual(['p1']);
  });
});

describe('the section’s part of the save', () => {
  it('is nothing while nobody has answered, whatever else is on the page', () => {
    expect(violencePart(asks, noSection, [ana])).toBeUndefined();
    expect(violencePart(undefined, answered('Yes'), [ana])).toBeUndefined();
  });

  it('names each victim by the page’s key and role, with a time in the agency’s zone', () => {
    const held = answered('Yes', { childrenPresent: 'yes' });
    const typed = withVictim(held, 'p1', {
      notice: 'yes',
      noticeGivenAt: { value: '2026-12-24T09:10' },
      breathingImpeded: 'no',
    });
    const part = violencePart(asks, { ...held, ...typed }, [ana, ben]);
    const body = part && violenceRequest(part);
    expect(body).toMatchObject({ answer: 'Yes', childrenPresent: true, entryTimeZoneId: 'America/Chicago' });
    expect(body?.victims).toEqual([
      {
        personRef: 'p1',
        roleId: 'r-v',
        noticeGivenAt: expect.objectContaining({ at: expect.stringContaining('2026-12-24T09:10') }),
        noticeNotGiven: null,
        breathingImpeded: false,
        injury: null,
        injuriesPhotographed: null,
        lethality: null,
      },
    ]);
    expect(body).not.toHaveProperty('expectedVersion');
  });

  it('sends a plain "no" with nobody listed', () => {
    const part = violencePart(asks, answered('No'), [ana]);
    expect(part && violenceRequest(part)).toMatchObject({ answer: 'No', victims: [], suspectMilitary: null });
  });

  it('puts a refusal on the field and the victim it names', () => {
    const part = violencePart(asks, answered('Yes'), [ben, ana]);
    if (!part) throw new Error('A section that is answered has a part.');
    const refusal = new ApiProblem(400, {
      code: 'validation',
      errors: {
        'FamilyViolence.Victims[0].NoticeGivenAt': ['The notice was given before the incident.'],
        'FamilyViolence.MilitaryNoticeAt': ['Too early.'],
        'People[0].New.FirstName': ['Not of this part.'],
      },
    } as never);
    expect(refusedSection(refusal, part)?.errors).toEqual({
      'p1.noticeGivenAt': 'The notice was given before the incident.',
      militaryNoticeAt: 'Too early.',
    });
  });
});

describe('what the page says beside its other questions', () => {
  const known = { known: { [pairKey('p1', 's1')]: 'SE', [pairKey('p3', 's1')]: 'ST' }, knownOther: {} };

  it('brings the question into view for a relationship of a family or a couple, and answers nothing', () => {
    expect(signsOfViolence(known, asks, ['p1'], ['s1'])).toBe(true);
    expect(signsOfViolence(known, asks, ['p3'], ['s1'])).toBe(false);
    // Somebody no longer on the page says nothing, and nor does a page that could not read what a sign is.
    expect(signsOfViolence(known, asks, [], ['s1'])).toBe(false);
    expect(signsOfViolence(known, undefined, ['p1'], ['s1'])).toBe(false);
  });

  it('notes impeded breathing beside a simple assault, and beside nothing else', () => {
    const impeded = withVictim({ ...answered('Yes'), listed: ['p1'] }, 'p1', { breathingImpeded: 'yes' });
    expect(breathingBesideSimple(impeded, ['13B'])).toBe(true);
    expect(breathingBesideSimple(impeded, ['13A'])).toBe(false);
    expect(breathingBesideSimple({ ...impeded, answer: 'No' }, ['13B'])).toBe(false);
    expect(breathingBesideSimple({ ...impeded, listed: [] }, ['13B'])).toBe(false);
  });

  it('names the article on the military only where the answer is no, and only where the state has one', () => {
    expect(militaryToSay(asks, 'No')).toBe('Code of Criminal Procedure art. 2A.202');
    for (const answer of ['', 'Yes', 'Possible']) expect(militaryToSay(asks, answer)).toBeUndefined();
    expect(militaryToSay({ assaultMilitaryLaw: null }, 'No')).toBeUndefined();
    expect(militaryToSay(undefined, 'No')).toBeUndefined();
  });
});
