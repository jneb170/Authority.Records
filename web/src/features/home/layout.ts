// What a person's home page shows of the work they may do (Documents/specs/web-home.md, "The page by the person's job").
// Permission says what a person may do; home shows what their job is. A role is given wide permissions for coverage (a night
// sergeant may work the records unit's queues), so a page built from permissions alone fills with other people's work.
//
// The page has kinds of work ("areas"). A person's own work always shows. Each other area shows by, in this order:
//   1. the person's own choice, their role's or their agency's (the five Home settings of the server's catalog, read through
//      GET /me/settings, where the server has already picked the layer in use);
//   2. on "Automatic", the standard roles they hold, each with the page the product ships for that job (`standardRoles`);
//   3. for a role the agency made, the areas where the person may act, not only read (`byWhatTheyMayDo`). Beside a standard
//      role it adds only the areas that role does not already account for, so a narrow extra role never fills the page again.
// Somebody with several roles gets the areas of all of them. Nothing here opens a queue: every card is still read with its
// own permission (WorkWaiting.tsx), so a setting can show an area and never a record.
import { mySettingValue, type MySettings } from '../../api/mySettings';
import { Permissions } from '../../auth/permissions';

/** A kind of work other people's records make: reviewing them, the case queues, the records unit's queues. */
export type WorkArea = 'review' | 'cases' | 'records';

export const workAreas: readonly WorkArea[] = ['review', 'cases', 'records'];

/** Where the buttons that start a record stand. */
export type NewButtons = 'first' | 'lower' | 'none';

/** How much of the agency's numbers the foot of the page shows. */
export type Numbers = 'full' | 'brief' | 'none';

export interface HomeLayout {
  areas: WorkArea[];
  newButtons: NewButtons;
  numbers: Numbers;
}

/** The settings' keys (`ConfigurationKeys`, "The home page"). */
export const homeSettingKeys = {
  review: 'HomeReviewWork',
  cases: 'HomeCaseQueues',
  records: 'HomeRecordsWork',
  newButtons: 'HomeNewButtons',
  numbers: 'HomeNumbers',
} as const;

/**
 * The home page of each standard role (`RoleNames`), as the people who do the job asked for it. A patrol supervisor reviews;
 * the records unit's and the investigations supervisor's queues are not theirs, though their role may open them. Command
 * and analysts work no queue, so the numbers are their page.
 */
export const standardRoles: Readonly<Record<string, HomeLayout>> = {
  Officer: { areas: [], newButtons: 'first', numbers: 'none' },
  Supervisor: { areas: ['review'], newButtons: 'lower', numbers: 'brief' },
  Investigator: { areas: [], newButtons: 'none', numbers: 'none' },
  InvestigationsSupervisor: { areas: ['cases'], newButtons: 'none', numbers: 'brief' },
  Records: { areas: ['records'], newButtons: 'none', numbers: 'none' },
  RecordsSupervisor: { areas: ['records'], newButtons: 'none', numbers: 'none' },
  CustodianOfRecords: { areas: [], newButtons: 'none', numbers: 'none' },
  RecordsManagementOfficer: { areas: [], newButtons: 'none', numbers: 'none' },
  EvidenceTechnician: { areas: [], newButtons: 'none', numbers: 'none' },
  Command: { areas: [], newButtons: 'none', numbers: 'full' },
  Analyst: { areas: [], newButtons: 'none', numbers: 'full' },
  // Often a member of the city's staff: no report or case queue is put in front of them because the role may open it.
  Admin: { areas: [], newButtons: 'none', numbers: 'none' },
  Dispatcher: { areas: [], newButtons: 'none', numbers: 'none' },
  Auditor: { areas: [], newButtons: 'none', numbers: 'none' },
  InternalAffairs: { areas: [], newButtons: 'none', numbers: 'none' },
  // The jurisdiction's role works no agency queue.
  Super: { areas: [], newButtons: 'none', numbers: 'none' },
};

/**
 * The areas a standard role may act in by default though its page leaves them out (`RolePermissions`; HomeSettingsTests keeps
 * the two together). Somebody's acting there says nothing of another role they hold.
 */
const actsButLeavesOut: Readonly<Record<string, readonly WorkArea[]>> = { Admin: ['review', 'cases'] };

type Can = (permission: string) => boolean;

/** The permissions that make an area somebody's job: the decision or the step itself, which a role given for coverage lacks. */
const actsIn: Readonly<Record<WorkArea, readonly string[]>> = {
  review: [Permissions.incidentApprove, Permissions.arrestApprove, Permissions.fieldContactReview],
  cases: [Permissions.caseSupervise],
  records: [Permissions.nibrsSubmit, Permissions.releasePrepare, Permissions.incidentRecordsCheck],
};

/** The permissions that let somebody open any queue of an area, their job or not: what "Other work you can do" offers. */
const opens: Readonly<Record<WorkArea, readonly string[]>> = {
  review: [
    Permissions.incidentApprove,
    Permissions.arrestApprove,
    Permissions.incidentReopen,
    Permissions.fieldContactReview,
  ],
  cases: [Permissions.caseSupervise],
  records: [
    Permissions.nibrsReport,
    Permissions.nameMerge,
    Permissions.releaseRead,
    Permissions.interfaceReview,
    Permissions.incidentRecordsCheck,
  ],
};

const writes = [
  Permissions.incidentWrite,
  Permissions.arrestWrite,
  Permissions.citationWrite,
  Permissions.fieldContactWrite,
];

/**
 * The page of somebody whose role the product does not know (one the agency made): the areas where they may act. Somebody
 * who only writes their own reports starts one first; a reviewer finds the buttons under the queues; somebody who writes
 * nothing and works no queue reads the numbers.
 */
export function byWhatTheyMayDo(can: Can): HomeLayout {
  const areas = workAreas.filter((area) => actsIn[area].some(can));
  const writer = writes.some(can);
  return {
    areas,
    newButtons: !writer ? 'none' : areas.length === 0 ? 'first' : areas.includes('review') ? 'lower' : 'none',
    numbers:
      areas.includes('review') || areas.includes('cases') ? 'brief' : areas.length === 0 && !writer ? 'full' : 'none',
  };
}

const newButtonRank: NewButtons[] = ['none', 'lower', 'first'];
const numbersRank: Numbers[] = ['none', 'brief', 'full'];

/** Several roles together: every area of each, the more prominent buttons and the fuller numbers. */
function together(pages: HomeLayout[]): HomeLayout {
  const areas = workAreas.filter((area) => pages.some((p) => p.areas.includes(area)));
  const most = <T>(rank: T[], of: (p: HomeLayout) => T) =>
    rank[Math.max(0, ...pages.map((p) => rank.indexOf(of(p))))] as T;
  const newButtons = most(newButtonRank, (p) => p.newButtons);
  return {
    areas,
    // Somebody with other people's work waiting has it first: the buttons never lead their page.
    newButtons: newButtons === 'first' && areas.length > 0 ? 'lower' : newButtons,
    numbers: most(numbersRank, (p) => p.numbers),
  };
}

/** The page with every setting on "Automatic": by the roles the person holds. */
export function automaticLayout(roles: readonly string[], can: Can): HomeLayout {
  const known = roles.flatMap((role) => (standardRoles[role] ? [standardRoles[role]] : []));
  // Roles the agency made alone, or no role at all: what the person may act on speaks for them.
  if (known.length === 0) return byWhatTheyMayDo(can);
  if (known.length === roles.length) return together(known);
  // One beside a standard role. The permissions are the person's, not each role's, so what the standard role accounts for is
  // set aside: the agency's role adds the kinds of work it brings, and the buttons and the numbers stay the standard role's.
  const accounted = roles.flatMap((role) => actsButLeavesOut[role] ?? []);
  const brought = byWhatTheyMayDo(can).areas.filter((area) => !accounted.includes(area));
  return together([...known, { areas: brought, newButtons: 'none', numbers: 'none' }]);
}

const choice = <T extends string>(value: string | null, choices: Readonly<Record<string, T>>): T | undefined =>
  value === null ? undefined : choices[value];

/**
 * The person's page: the automatic one, with what they, their role or their agency chose over it. `mine` is undefined while
 * their settings are not read (or could not be): the automatic page then, so a preference never keeps the page from showing.
 */
export function homeLayout(roles: readonly string[], can: Can, mine: MySettings | undefined): HomeLayout {
  const automatic = automaticLayout(roles, can);
  if (!mine) return automatic;
  const shown = (area: WorkArea) => {
    const value = mySettingValue(mine, homeSettingKeys[area]);
    // "Shown" for a whole agency or role reaches people who may open none of that work: their page stays as it is.
    return value === 'Shown' ? mayOpen(area, can) : value === 'Hidden' ? false : automatic.areas.includes(area);
  };
  const areas = workAreas.filter(shown);
  return {
    areas,
    newButtons:
      choice<NewButtons>(mySettingValue(mine, homeSettingKeys.newButtons), {
        First: 'first',
        Lower: 'lower',
        Hidden: 'none',
      }) ??
      // Left to the page: under the queues once a setting gives the person some, as for a role that has them.
      (automatic.newButtons === 'first' && areas.length > 0 ? 'lower' : automatic.newButtons),
    numbers:
      choice<Numbers>(mySettingValue(mine, homeSettingKeys.numbers), {
        Full: 'full',
        Brief: 'brief',
        Hidden: 'none',
      }) ?? automatic.numbers,
  };
}

/** Whether the person may open any queue of an area at all: a setting is offered only for work they could be shown. */
export const mayOpen = (area: WorkArea, can: Can): boolean => opens[area].some(can);

/** Whether the person may start a record of any kind, so the New buttons have something to hold. */
export const mayWrite = (can: Can): boolean => writes.some(can);

/** The areas the page leaves out that the person may still open: offered in one line at its foot, and read only when asked for. */
export const otherAreas = (layout: HomeLayout, can: Can): WorkArea[] =>
  workAreas.filter((area) => !layout.areas.includes(area) && mayOpen(area, can));

/** An area in a sentence: "You can also work the records queues." */
export const areaNames: Readonly<Record<WorkArea, string>> = {
  review: 'the review queues',
  cases: 'the case queues',
  records: 'the records queues',
};

/** An area as the heading over its cards, shown when the page has more than one group of them. */
export const areaTitles: Readonly<Record<WorkArea, string>> = {
  review: 'Review',
  cases: 'Cases',
  records: 'Records',
};
