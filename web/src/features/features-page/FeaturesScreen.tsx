// The public features page (Documents/specs/frontend-shell.md, "Features page"): what the app does, with real pictures of
// the seeded demo and links to the records that show it. Public like the About page, and shown only where the demo sign-in
// is on (routes/base.tsx). It calls no API: a link into the app asks for the session, and sign-in brings a visitor back to
// the record they chose. A tag, request or report number the demo makes when it is filled carries that year, so a record is
// named without it. Every line says what the demo does today; check it again when a screen it names changes, and take
// the pictures again with scripts/demo-browser/features-pictures.js.
import { useEffect, useRef, type ReactNode } from 'react';
import { Link } from '@tanstack/react-router';
import { ArrowRight } from 'lucide-react';
import { CallMatches } from './CallMatches';
import { Picture } from './Picture';
import { pictures } from './pictures';
import styles from './FeaturesScreen.module.css';

const sections = [
  ['roles', 'Screens that fit the role'],
  ['connections', 'Connections'],
  ['requests', 'Records requests'],
  ['protected-names', 'Protected names'],
  ['reports', 'Faster reports'],
  ['workflows', 'Workflows'],
  ['advanced', 'Advanced features'],
] as const;

type SectionId = (typeof sections)[number][0];

export function FeaturesScreen() {
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    document.title = 'Features — Authority Records';
    heading.current?.focus();
  }, []);

  return (
    <div className={styles.page}>
      <header className={styles.bar}>
        <span className={styles.brand}>
          <span className={styles.brandMark} aria-hidden="true">
            AR
          </span>
          Authority Records
        </span>
        <nav className={styles.barLinks} aria-label="This site">
          <Link className="standaloneLink" to="/about">
            About
          </Link>
          <OpenDemo />
        </nav>
      </header>

      <main id="main-content" className={styles.main}>
        <div className={styles.hero}>
          <div>
            <p className={styles.eyebrow}>Features</p>
            <h1 ref={heading} tabIndex={-1}>
              One app, desk to street
            </h1>
            <p className={styles.lead}>Records work the same way on a phone, because it is the same system.</p>
            <Points
              points={[
                [
                  'Nothing left behind at the station.',
                  'Officers can start a report, add to it and save it on a phone. The property room can record evidence moves there too.',
                ],
                [
                  'The same record everywhere.',
                  'Start a report on a phone and finish it at a desk. There is nothing to sync or send across.',
                ],
                [
                  'Laid out for the screen.',
                  'Lists become cards, forms become one column, and the Modify and Save buttons stay in reach at the bottom.',
                ],
                [
                  'Set for the hands using it.',
                  'Each person can choose touch or compact spacing, and a light or dark screen.',
                ],
                ['Nothing to install.', 'It opens in the browser.'],
              ]}
            />
          </div>
          <div className={styles.deskAndPhone}>
            <Picture picture={pictures.reportDesk} eager>
              The same report on a computer
            </Picture>
            <Picture picture={pictures.reportPhone} eager>
              and on a phone
            </Picture>
          </div>
        </div>

        <nav className={styles.contents} aria-label="On this page">
          <ul>
            {sections.map(([id, title]) => (
              <li key={id}>
                <a href={`#${id}`}>{title}</a>
              </li>
            ))}
          </ul>
        </nav>

        <Section
          id="roles"
          title="Screens that fit the role"
          lead="Patrol and records do different work, so the system does not hand them the same screens."
          see={
            <Link className={styles.see} to="/">
              Enter as a patrol officer, then switch role to records clerk
            </Link>
          }
        >
          <div className={styles.pair}>
            <Picture picture={pictures.homeOfficer}>A patrol officer’s Home</Picture>
            <Picture picture={pictures.homeClerk}>A records clerk’s Home</Picture>
          </div>
          <Compare
            caption="What each role gets"
            columns={['Patrol officer', 'Records clerk']}
            rows={[
              [
                'Home opens with',
                'Buttons to start a report, then the calls that need one',
                'What waits: incoming data, crime reports the state sent back, duplicate names and records requests',
              ],
              ['Menu', '22 entries, without the records desk’s queues', '28 entries, adding the records desk’s queues'],
              [
                'Work of their own',
                'Reports, arrests, citations and field contacts',
                'Incoming review, possible duplicate names, crime reporting to the state, and public records requests',
              ],
              [
                'On a report',
                'Change their own reports, write a supplement, and take an item into evidence',
                'All of that on other people’s reports too, and correct the report number',
              ],
            ]}
          />
          <Points
            columns
            points={[
              [
                'The agency decides.',
                'It chooses what each role may do, where each role starts, and which narrative templates each role is offered.',
              ],
              [
                'Each person fine-tunes it.',
                'Everyone can set their own starting screen, list columns, starting filters and shortcuts.',
              ],
            ]}
          />
        </Section>

        <Section
          id="connections"
          title="Connections in plain words"
          lead="Each connection to another system is set up on screens that say what comes in, where it goes and who may see it."
          see={
            <Link className={styles.see} to="/admin/interfaces">
              Interfaces: open Northline CAD
            </Link>
          }
        >
          <div className={styles.beside}>
            <Picture picture={pictures.matches}>
              The system draws the matches itself. Dispatch’s fields are on the left and ours are on the right, with the
              unmatched ones in gray.
            </Picture>
            <Points
              points={[
                [
                  'Every field is explained.',
                  'Each line says what the field holds and whether it is required, beside the other system’s name for it and how it is copied.',
                ],
                [
                  'Every code has an answer.',
                  'The agency says what each of the other system’s codes means here, and the screen shows who answered and when. A message with an unknown code is held for a person.',
                ],
                [
                  'Tested first.',
                  'A connection in test mode shows what arrived and what was held, and nothing reaches live records.',
                ],
                [
                  'A person decides, unless the agency says otherwise.',
                  'A call that needs a report waits in a review queue. Accepting it starts a draft, and that can be undone until someone adds to it. An agency can let a connection accept by itself; what is unclear still waits for a person.',
                ],
              ]}
            />
          </div>
          <CallMatches />
          <h3>Who sees an incoming call</h3>
          <Compare
            caption="Who sees an incoming call"
            columns={['Patrol officer', 'Records clerk']}
            rows={[
              ['Calls from dispatch', 'All but the types the agency marks as about a child', 'Those types too'],
              ['The caller and dispatch’s remarks', 'Hidden', 'Shown on the call’s own page, and each view is logged'],
              ['Incoming review', 'Not in the menu', 'Accepts or rejects what came in'],
            ]}
          />
          <p>
            Once a call has a report, only people who may see the report see the call. These are the starting settings,
            and the agency can change what each role may do. Setting up a connection and turning it on are separate
            permissions, so an agency can require two people.
          </p>
          <div className={styles.pair}>
            <Picture picture={pictures.matchFields}>Match fields, from the demo</Picture>
            <Picture picture={pictures.matchCodes}>
              Match codes, where the agency’s answer decides who sees each type of call
            </Picture>
          </div>
          <p className={styles.muted}>
            Calls from dispatch are the one kind of record that comes in today. In the demo they come from a simulated
            dispatch center, and arrests go out to a simulated jail, which answers with a booking number.
          </p>
        </Section>

        <Section
          id="requests"
          title="Records requests, start to finish"
          lead="A public records request is logged, prepared and answered in the same system that holds the report."
          see={
            <Link className={styles.see} to="/release">
              Records requests: open the one ending in 000001, then Copy 1
            </Link>
          }
        >
          <div className={styles.beside}>
            <Picture picture={pictures.releaseCopy}>A release copy being prepared</Picture>
            <Points
              points={[
                [
                  'Deadlines worked out.',
                  'Each request shows the next date to meet, counted on the agency’s business calendar, with the law behind it.',
                ],
                [
                  'Checked item by item.',
                  'The clerk includes or withholds each part of the report. What the copy will withhold from the text is struck through, with its replacement beside it.',
                ],
                ['Two people.', 'By default, whoever prepared a copy can’t issue it.'],
                [
                  'A record of what left.',
                  'The issued PDF is kept as it was sent, and the original report doesn’t change. The requester’s details are never printed on the copy.',
                ],
              ]}
            />
          </div>
        </Section>

        <Section
          id="protected-names"
          title="Protected names"
          lead="Some victims may choose a pseudonym. The system then uses it for them, on screen and on paper."
          see={
            <Link className={styles.see} to="/incidents/by-number/$recordNumber" params={{ recordNumber: '10014' }}>
              The stalking report: a supervisor sees the name, and a patrol officer reads “M.V.”
            </Link>
          }
        >
          <div className={styles.pair}>
            <Picture picture={pictures.protectedOfficer}>
              The patrol officer reads “M.V.”, and the phone number is withheld
            </Picture>
            <Picture picture={pictures.protectedClerk}>The records clerk reads the name in the same report</Picture>
          </div>
          <Points
            columns
            points={[
              [
                'On the report.',
                'Roles that may not see the name see the pseudonym instead, in the list of people and in the narrative. The victim’s phone number is withheld from the narrative too.',
              ],
              ['In the name index.', 'The victim’s record is left out of those roles’ list of names.'],
              [
                'On a release copy.',
                'The pseudonym is printed in place of the name, and identifying details are withheld.',
              ],
              [
                'On a protection order.',
                'The order still names the person it protects, because officers have to enforce it. The addresses, phones, workplaces and schools the order records for that person are kept apart, for the roles allowed to open them, and each view is logged. If a report hides their name from someone, the order doesn’t show that person its link to the report.',
              ],
            ]}
          />
        </Section>

        <Section id="reports" title="Faster reports, fewer sent back">
          <Cards
            cards={[
              [
                'Start from the dispatch call.',
                'One key accepts a call and starts a draft with the call’s details.',
                <Link key="see" className={styles.see} to="/incoming">
                  Incoming review
                </Link>,
              ],
              [
                'Scan a license.',
                'The barcode on the back fills in the name, birth date and description for the officer to check.',
                <Link key="see" className={styles.see} to="/names/new" search={{}}>
                  Names, New name
                </Link>,
              ],
              [
                'Warrants before the arrest is written.',
                'Choose the person, and an active warrant shows with its cautions and bond.',
                <Link key="see" className={styles.see} to="/arrests/new" search={{}}>
                  New arrest: choose Kevin Doyle
                </Link>,
              ],
              [
                'State reporting from the report.',
                'Offenses for the crime report come from the charges already entered.',
                <IncidentLink key="see" number="10007">
                  Incident 26-004595, Modify, NIBRS
                </IncidentLink>,
              ],
              [
                'A list of what is missing.',
                'The report says what it still needs before a supervisor sees it.',
                <IncidentLink key="see" number="10015">
                  The family violence report
                </IncidentLink>,
              ],
              [
                'Help with the hard ones.',
                'The family violence section asks for the written notice and the injury photographs, and says which are still to do.',
                <IncidentLink key="see" number="10015">
                  The family violence report
                </IncidentLink>,
              ],
            ]}
          />
        </Section>

        <Section
          id="workflows"
          title="Workflows"
          lead="Each one can be followed in the demo as a supervisor, with records that are already there."
        >
          <div className={styles.workflows}>
            <Workflow
              title="From a call to an approved report"
              steps={[
                <>
                  A call arrives from the simulated dispatch system. Open <Link to="/incoming">Incoming review</Link>.
                </>,
                'Accept it, and a draft report starts with the call’s details.',
                'Its reporting officer adds people, property and the narrative, then submits it.',
                <>
                  The supervisor sees what is missing or doubtful, then approves it or returns it. Try 26-004590 on{' '}
                  <Link to="/">Home</Link>.
                </>,
                'After approval, a change needs a reason, and the reason stays on the record.',
              ]}
            />
            <Workflow
              title="From an arrest to the prosecutor"
              steps={[
                <>
                  The arrest links to its report, its charges and the warrant it served. Open{' '}
                  <ArrestLink number="10000">arrest 10000</ArrestLink>.
                </>,
                <>
                  The custody section counts down to the legal limits for seeing a magistrate and for release. Open{' '}
                  <ArrestLink number="10001">arrest 10001</ArrestLink>.
                </>,
                <>
                  An investigator works the case: tasks, activity log and solvability. Open{' '}
                  <Link to="/cases/by-incident/$recordNumber" params={{ recordNumber: '10000' }}>
                    the case for 26-004512
                  </Link>
                  .
                </>,
                'One button builds the filing packet as a PDF. The case then lists anything added later that the prosecutor has not been given.',
              ]}
            />
            <Workflow
              title="Evidence, from the scene to the shelf"
              steps={[
                <>
                  An item on a report is taken into evidence and gets a tag. Open <Link to="/evidence">Evidence</Link>,
                  the tag ending in 000002.
                </>,
                <>
                  The <Link to="/evidence/scan">scan station</Link> records a move, a checkout or a return for many tags
                  at once.
                </>,
                'Every step is numbered in the chain of custody, which prints for court.',
                'Holds keep an item from being disposed of while a report, a case or a prosecutor still needs it.',
              ]}
            />
            <Workflow
              title="A public records request"
              steps={[
                <>
                  A request is logged, and its due dates are worked out on the agency’s business calendar. Open{' '}
                  <Link to="/release">Records requests</Link>, the one ending in 000001.
                </>,
                'Staff prepare a release copy of the report, and the requester’s details stay off it.',
              ]}
            />
          </div>
        </Section>

        <Section id="advanced" title="Advanced features">
          <Cards
            cards={[
              [
                'A filing packet that keeps track.',
                'One button builds the prosecutor’s packet, and the case lists what was added since and not yet sent.',
                <Link
                  key="see"
                  className={styles.see}
                  to="/cases/by-incident/$recordNumber"
                  params={{ recordNumber: '10000' }}
                >
                  The case for 26-004512
                </Link>,
              ],
              [
                'Legal clocks on an arrest.',
                'It counts down to the limits for seeing a magistrate and for release, and cites the law.',
                <ArrestLink key="see" number="10001" see>
                  Arrest 10001
                </ArrestLink>,
              ],
              [
                'Evidence with a complete history.',
                'Every move is numbered in the chain of custody, and holds block disposal while a case still needs the item.',
                <Link key="see" className={styles.see} to="/evidence">
                  Evidence, the tag ending in 000002
                </Link>,
              ],
              [
                'Crime report checks.',
                'Each report is checked against FBI crime reporting rules while it is written, and a month’s reports go into one file for the state.',
                <IncidentLink key="see" number="10005">
                  Incident 26-004530, NIBRS
                </IncidentLink>,
              ],
              [
                'Numbers you can open.',
                'Click a figure in a report to see the records behind it, and count by beat or district.',
                <Link key="see" className={styles.see} to="/reports">
                  Reports, Offenses by period and area
                </Link>,
              ],
            ]}
          />
        </Section>

        <section className={styles.end} aria-labelledby="try-it">
          <h2 id="try-it">See it for yourself</h2>
          <p>
            Every person and record in the demo is made up. There is no sign-up: enter a fictional agency as a
            supervisor, a patrol officer or a records clerk, and switch role inside.
          </p>
          <OpenDemo />
        </section>
      </main>
    </div>
  );
}

/** The site's root, outside the app: a signed-in person's starting screen, or the first page, where the demo's roles and button are. */
function OpenDemo() {
  return (
    <a className={styles.primaryLink} href="/">
      Open the demo
    </a>
  );
}

function Section({
  id,
  title,
  lead,
  see,
  children,
}: {
  id: SectionId;
  title: string;
  lead?: string;
  /** Where the demo shows it. */
  see?: ReactNode;
  children: ReactNode;
}) {
  return (
    <section className={styles.section} aria-labelledby={id}>
      <div className={styles.sectionHead}>
        <h2 id={id}>{title}</h2>
        {lead && <p className={styles.lead}>{lead}</p>}
        {see && <SeeIt>{see}</SeeIt>}
      </div>
      {children}
    </section>
  );
}

function SeeIt({ children }: { children: ReactNode }) {
  return (
    <p className={styles.seeIt}>
      <ArrowRight aria-hidden="true" />
      <span className="sr-only">See it in the demo: </span>
      {children}
    </p>
  );
}

type Point = readonly [title: string, text: string];

function Points({ points, columns = false }: { points: readonly Point[]; columns?: boolean }) {
  return (
    <ul className={columns ? `${styles.points} ${styles.columns}` : styles.points}>
      {points.map(([title, text]) => (
        <li key={title}>
          <strong>{title}</strong> {text}
        </li>
      ))}
    </ul>
  );
}

function Cards({ cards }: { cards: readonly (readonly [title: string, text: string, see: ReactNode])[] }) {
  return (
    <ul className={styles.cards}>
      {cards.map(([title, text, see]) => (
        <li key={title}>
          <h3>{title}</h3>
          <p>{text}</p>
          <SeeIt>{see}</SeeIt>
        </li>
      ))}
    </ul>
  );
}

function Workflow({ title, steps }: { title: string; steps: readonly ReactNode[] }) {
  return (
    <div className={styles.workflow}>
      <h3>{title}</h3>
      <ol>
        {steps.map((step, i) => (
          <li key={i}>{step}</li>
        ))}
      </ol>
    </div>
  );
}

function Compare({
  caption,
  columns,
  rows,
}: {
  caption: string;
  columns: readonly [string, string];
  rows: readonly (readonly [row: string, first: string, second: string])[];
}) {
  return (
    <table className={styles.compare}>
      <caption className="sr-only">{caption}</caption>
      <thead>
        <tr>
          <td />
          <th scope="col">{columns[0]}</th>
          <th scope="col">{columns[1]}</th>
        </tr>
      </thead>
      <tbody>
        {rows.map(([row, first, second]) => (
          <tr key={row}>
            <th scope="row">{row}</th>
            <td>{first}</td>
            <td>{second}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

function IncidentLink({ number, children }: { number: string; children: ReactNode }) {
  return (
    <Link className={styles.see} to="/incidents/by-number/$recordNumber" params={{ recordNumber: number }}>
      {children}
    </Link>
  );
}

function ArrestLink({ number, see = false, children }: { number: string; see?: boolean; children: ReactNode }) {
  return (
    <Link
      className={see ? styles.see : undefined}
      to="/arrests/by-number/$recordNumber"
      params={{ recordNumber: number }}
    >
      {children}
    </Link>
  );
}
