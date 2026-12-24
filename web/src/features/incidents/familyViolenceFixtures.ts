// A family violence section as the API gives it, for the tests of its form and its card.
import type { FamilyViolence } from './familyViolence';

export const harlow = '11111111-1111-4111-8111-111111111111';
export const child = '22222222-2222-4222-8222-222222222222';
export const witness = '33333333-3333-4333-8333-333333333333';

const choice = (code: string, label = code) => ({ code, label });

/** 10:05 PM on 14 June 2026, US Central: "2026-06-15T03:05:00" UTC. */
export const at = (local: string, utc: string, zone = 'CDT') => ({ at: local, zone, atUtc: utc });

/** A report with two victims and a witness on it, nobody having answered. */
export const emptySection = (change: Partial<FamilyViolence> = {}): FamilyViolence => ({
  answer: null,
  signaled: true,
  childrenPresent: null,
  deadlyWeapon: null,
  earlierViolence: null,
  orderRequestedBy: null,
  orderMandatory: false,
  fosterHome: null,
  fosterHomeReportedAt: null,
  suspectMilitary: null,
  militaryNoticeAt: null,
  victims: [],
  people: [
    { involvementId: harlow, roleLabel: 'Victim', sequenceNumber: 1, isVictim: true },
    { involvementId: child, roleLabel: 'Victim', sequenceNumber: 2, isVictim: true },
    { involvementId: witness, roleLabel: 'Witness', sequenceNumber: 1, isVictim: false },
  ],
  version: null,
  timeZoneId: 'America/Chicago',
  asksByStateLaw: true,
  asksLethality: false,
  choices: {
    answers: [
      choice('Yes', 'Yes, this is family violence'),
      choice('Possible', 'It may be family violence'),
      choice('No'),
    ],
    noticeReasons: [choice('Child', 'The victim is a child'), choice('Refused', 'The victim refused it')],
    injuries: [choice('None', 'None seen or reported'), choice('Visible'), choice('Serious', 'Serious bodily injury')],
    earlierViolence: [choice('Yes'), choice('No'), choice('Unknown', 'Not known')],
    orderRequesters: [choice('Officer', 'An officer'), choice('NotRequested', 'Nobody has asked')],
    lethalityResults: [choice('HighDanger', 'High danger'), choice('NotDone', 'Not done')],
  },
  points: [],
  law: {
    notice: 'CCP art. 5.04(b)',
    report: 'CCP art. 5.05(a)',
    fosterHome: 'CCP art. 5.05(a-1)',
    military: 'CCP art. 5.05(a-2)',
    emergencyOrder: 'CCP art. 17.292(b)',
    breathing: 'PC 22.01(b)(2)(B)',
  },
  ...change,
});

/** The section answered: one victim given the notice, the other a child. */
export const answeredSection = (change: Partial<FamilyViolence> = {}): FamilyViolence =>
  emptySection({
    answer: 'Yes',
    childrenPresent: true,
    deadlyWeapon: false,
    earlierViolence: 'Unknown',
    orderRequestedBy: 'NotRequested',
    fosterHome: true,
    fosterHomeReportedAt: at('2026-06-15T01:10:00', '2026-06-15T06:10:00'),
    suspectMilitary: false,
    victims: [
      {
        involvementId: harlow,
        roleLabel: 'Victim',
        sequenceNumber: 1,
        noticeGivenAt: at('2026-06-14T22:05:00', '2026-06-15T03:05:00'),
        noticeNotGiven: null,
        breathingImpeded: true,
        injury: 'Visible',
        injuriesPhotographed: true,
        lethality: null,
      },
      {
        involvementId: child,
        roleLabel: 'Victim',
        sequenceNumber: 2,
        noticeGivenAt: null,
        noticeNotGiven: 'Child',
        breathingImpeded: null,
        injury: 'None',
        injuriesPhotographed: null,
        lethality: null,
      },
    ],
    version: 'v1',
    ...change,
  });
