// The features page's pictures, all taken from the seeded demo by scripts/demo-browser/features-pictures.js, which also
// says how. A picture's width and height are the file's own, so the page keeps its place while they load.
import homeClerk from './pictures/home-clerk.webp';
import homeOfficer from './pictures/home-officer.webp';
import matchCodes from './pictures/match-codes.webp';
import matchFields from './pictures/match-fields.webp';
import matches from './pictures/matches.webp';
import protectedClerk from './pictures/protected-clerk.webp';
import protectedOfficer from './pictures/protected-officer.webp';
import releaseCopy from './pictures/release-copy.webp';
import reportDesk from './pictures/report-desk.webp';
import reportPhone from './pictures/report-phone.webp';

export interface PictureFile {
  src: string;
  width: number;
  height: number;
  alt: string;
}

/** A computer's screen, 1280 by 800, taken at 1.25 to stay sharp. */
const desk = { width: 1600, height: 1000 };
/** A smaller screen, 800 by 600, taken at 2: its words can be read at half the page's width. */
const half = { width: 1600, height: 1200 };

export const pictures = {
  reportDesk: {
    src: reportDesk,
    ...desk,
    alt: 'Burglary report 26-004512 on a computer: the side menu, the report’s number and status, who, what, when and where, the supervisor’s approval, and the officer’s narrative.',
  },
  reportPhone: {
    src: reportPhone,
    width: 780,
    height: 1560,
    alt: 'The same burglary report on a phone: the same facts in one column, with Modify at the bottom of the screen.',
  },
  homeOfficer: {
    src: homeOfficer,
    ...desk,
    alt: 'A patrol officer’s Home: buttons for a new incident report, arrest, citation or field contact, then their notifications and to-dos, the calls that need a report and the agency’s numbers.',
  },
  homeClerk: {
    src: homeClerk,
    ...desk,
    alt: 'A records clerk’s Home: their notifications and to-dos, then what waits, from incoming data and crime reports to duplicate names and records requests, then the agency’s numbers.',
  },
  matches: {
    src: matches,
    width: 1484,
    height: 1794,
    alt: 'Lines from dispatch’s field names, such as EventNumber and CallReceived, to the fields they fill here, such as Call number and Received. Five of our fields have no line.',
  },
  matchFields: {
    src: matchFields,
    ...half,
    alt: 'The Match fields screen of the Northline CAD connection: each of our fields with what it holds, whether it is required, dispatch’s name for it and how it is copied.',
  },
  matchCodes: {
    src: matchCodes,
    ...half,
    alt: 'The Match codes screen of the Northline CAD connection: each code dispatch sends, what the agency says it means, and who answered and when.',
  },
  releaseCopy: {
    src: releaseCopy,
    ...half,
    alt: 'A release copy being prepared: each part of the report is included or withheld, the victim’s name is struck through with M.V. beside it.',
  },
  protectedOfficer: {
    src: protectedOfficer,
    ...half,
    alt: 'The stalking report as a patrol officer: the narrative calls the victim M.V. and withholds the phone number.',
  },
  protectedClerk: {
    src: protectedClerk,
    ...half,
    alt: 'The same report as a records clerk: the narrative gives the victim’s name and phone number.',
  },
} satisfies Record<string, PictureFile>;
