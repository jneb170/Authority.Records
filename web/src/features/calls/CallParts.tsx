// What the call's own page, the new-report form and the report's dispatch card show of a call the same way: dispatch's
// facts and times, as sent.
import { Fragment, type ReactNode } from 'react';
import type { Call } from './api';
import { needLabels, timesOf, typeOf, whenOf, whereOf, type AgencyTimes } from './display';
import styles from './calls.module.css';
import { Dd } from '../../components/Value';

/** Label and value pairs; one with no value is left out, so nothing reads as an empty field of ours. */
export function Facts({ facts }: { facts: readonly (readonly [string, ReactNode])[] }) {
  return (
    <dl className={styles.facts}>
      {facts.map(([label, value]) =>
        value ? (
          <Fragment key={label}>
            <dt>{label}</dt>
            <Dd>{value}</Dd>
          </Fragment>
        ) : null,
      )}
    </dl>
  );
}

/** Who or what of ours the crosswalk says dispatch's officer or unit is, beside dispatch's own words for them. */
const withOurs = (theirs: string | null, ours: string | null) =>
  ours && ours !== theirs ? (theirs ? `${theirs} (${ours})` : ours) : theirs;

export function CallFacts({ call }: { call: Call }) {
  return (
    <Facts
      facts={[
        ['Type', typeOf(call)],
        ['Received as', call.typeClosed && call.typeClosed !== call.typeReceived ? call.typeReceived : null],
        ['Address', whereOf(call)],
        ['Priority', call.priority],
        ['Units', withOurs(call.units, call.unitName)],
        ['Officers', withOurs(call.officers, call.officerName)],
        ['Disposition', call.disposition],
        ['Report', needLabels[call.reportNeed]],
        [
          'Dispatch’s report number',
          call.dispatchReportNumber && <span className={styles.mono}>{call.dispatchReportNumber}</span>,
        ],
        ['Dispatch’s own ID', call.sourceCallId && <span className={styles.mono}>{call.sourceCallId}</span>],
        ['From', call.connectionName],
      ]}
    />
  );
}

export function CallTimes({ call, settings }: { call: Call; settings: AgencyTimes }) {
  const when = whenOf(settings);
  return (
    <ol className={styles.times}>
      {timesOf(call).map(({ label, utc }) => (
        <li key={label}>
          <span>{label}</span> <span className={styles.when}>{when(utc)}</span>
        </li>
      ))}
    </ol>
  );
}
