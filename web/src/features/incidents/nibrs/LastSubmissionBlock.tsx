// The incident's report as the state last saw it (roadmap 1.15 PR 8b; Documents/specs/1.15-nibrs-submission.md, "Report
// status and the work queue"): the last submission that carried the report, with its month, what it did, the outcome and
// the state's numbers and messages. The server decides who is given it (nibrs.report, within scope) and reduces what it
// carries (an arrestee's or property's results are withheld from a reader who may not open them, each named by a line);
// this block shows what it is given and holds no rule of its own.
import { Link } from '@tanstack/react-router';
import { formatWallDate } from '../../../time/wallClock';
import { monthName, submissionActionLabels } from '../../nibrs/labels';
import { OutcomeBadge, ResultText } from '../../nibrs/SubmissionParts';
import nibrsStyles from '../../nibrs/nibrs.module.css';
import type { IncidentNibrs } from './api';
import incidentStyles from '../incidents.module.css';
import styles from './nibrs.module.css';

type LastSubmission = NonNullable<NonNullable<IncidentNibrs['reportStatus']>['lastSubmission']>;

/**
 * There is more to know of the submission than that the state took it: the report still waits there (so nothing is sent
 * or recorded again yet, whatever the status asks for), or the state sent it back or had something to say about it.
 */
export const saysMoreThanAccepted = (last: LastSubmission) =>
  last.outcome === 'Pending' ||
  last.outcome === 'Rejected' ||
  last.outcome === 'AcceptedWithWarnings' ||
  last.rejectedAfterAcceptance ||
  last.results.length > 0 ||
  last.resultsWithheld.length > 0;

export function LastSubmissionBlock({ last }: { last: LastSubmission }) {
  const month = monthName(last.reportingYear, last.reportingMonth);
  return (
    <section className={styles.block} aria-labelledby="nibrs-last-submission">
      <h3
        id="nibrs-last-submission"
        tabIndex={-1}
        className={[styles.blockTitle, incidentStyles.anchorTarget].join(' ')}
      >
        Last submission
      </h3>
      <p>
        <strong>{month}</strong>, submission #{last.sequence}
        {last.sentOn ? `, sent ${formatWallDate(last.sentOn)}` : ''}: {submissionActionLabels[last.action]}.{' '}
        <OutcomeBadge outcome={last.outcome} />
        {last.rejectedAfterAcceptance && (
          <>
            {' '}
            <span className={`${nibrsStyles.badge} ${nibrsStyles.voided}`}>Rejected after acceptance</span>
          </>
        )}
      </p>
      {(last.results.length > 0 || last.resultsWithheld.length > 0) && (
        <ul className={nibrsStyles.results}>
          {last.results.map((r, i) => (
            <li key={`${r.kind}-${r.number}-${r.responseLine ?? 'hand'}-${i}`}>
              <ResultText result={r} />
            </li>
          ))}
          {last.resultsWithheld.map((w) => (
            <li key={w} className={styles.muted}>
              {w}
            </li>
          ))}
        </ul>
      )}
      <p className={styles.muted}>
        {/* Alone on its line, so a target of its own (spec 1.23, D9; the crawl's R2 on the citation, classic B6a). */}
        <Link
          to="/nibrs/submissions/$submissionId"
          params={{ submissionId: last.submissionId }}
          className="standaloneLink"
        >
          Open the {month} submission
        </Link>
      </p>
    </section>
  );
}
