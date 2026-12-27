// One made-up call from the demo, N104404, followed from what dispatch sends to where it lands: three fields start the
// draft report when a person accepts the call, and the rest stay on the call. A connection that accepts by itself picks no
// place, and makes the call's officer the reporting officer. The answers are the ones the seeded Northline CAD connection holds
// (Modules.Records.UI/Demo/DemoInterfaces.cs), so a change there changes this too.
import { ArrowRight } from 'lucide-react';
import styles from './CallMatches.module.css';

type Match = readonly [sent: string, value: string, how: string, lands: string, as: string];

const report: readonly Match[] = [
  ['EventNumber', 'N104404', 'Copied as it is', 'CFS number', 'N104404'],
  ['CallReceived', 'The time of the call', 'Read as a date and time', 'Reported on', 'The time of the call'],
  ['Address', '930 E Marlow St', 'A person can pick the place', 'Location', 'One of the agency’s places'],
];

const call: readonly Match[] = [
  ['BadgeNumber', '231', '231 is Morgan Chen', 'Officer', 'Morgan Chen'],
  ['Disposition', 'RPT', 'RPT means report needed', 'Report needed', 'Asks for a report'],
  ['Nature', 'BURG VEH', 'Not a type about a child', 'Who sees the call', 'Everyone who reads calls'],
  ['Comments', 'Dispatch’s notes', 'Copied as they are', 'Remarks', 'Some roles only, views logged'],
];

export function CallMatches() {
  return (
    <figure className={styles.figure}>
      <h3>Three fields start the report, and the rest stay on the call</h3>
      <table className={styles.table}>
        <thead>
          <tr>
            <th scope="col">What dispatch sends</th>
            <th scope="col">How it is matched</th>
            <th scope="col">Where it lands</th>
          </tr>
        </thead>
        <Rows title="Draft report, once a person accepts" matches={report} main />
        <Rows title="The call’s own page" matches={call} />
      </table>
      <figcaption>One made-up call from the demo, N104404, with seven of its matched fields</figcaption>
    </figure>
  );
}

function Rows({ title, matches, main = false }: { title: string; matches: readonly Match[]; main?: boolean }) {
  return (
    <tbody className={main ? styles.main : undefined}>
      <tr>
        <th scope="rowgroup" colSpan={3} className={styles.group}>
          {title}
        </th>
      </tr>
      {matches.map(([sent, value, how, lands, as]) => (
        <tr key={sent}>
          <td>
            <span className={styles.field}>{sent}</span>
            <span className={styles.value}>{value}</span>
          </td>
          <td className={styles.how}>
            <ArrowRight aria-hidden="true" />
            {how}
          </td>
          <td>
            <span className={styles.field}>{lands}</span>
            <span className={styles.value}>{as}</span>
          </td>
        </tr>
      ))}
    </tbody>
  );
}
