// What a reviewer checks before deciding (usability item 11, Documents/backlog-react-usability.md), beside Approve and
// Return: whether the report holds what the agency requires (the readiness read), and how many errors and warnings the
// NIBRS check finds now (the NIBRS view's counts, the same read as the NIBRS section's, so the numbers match the
// findings listed there). Each line links to where the reviewer reads the detail. Presentational: the reads are the
// review slot's, the rules the server's, and neither line holds an action back.
import { CheckCircle2, AlertTriangle, Info, XCircle } from 'lucide-react';
import { FieldLink } from '../../../components/ReadinessChecklist';
import type { IncidentReadiness } from '../api';
import type { IncidentNibrs } from '../nibrs/api';
import { readinessLabels, type ReadinessTargets } from '../ReadinessPanel';
import nibrsStyles from '../nibrs/nibrs.module.css';
import styles from '../incidents.module.css';

/** Where the NIBRS check's findings are read: the findings list, else the NIBRS section. */
export const nibrsFindingsTargets = ['nibrs-findings', 'sec-nibrs'];

/** "2 errors and 1 warning", "1 error", "3 warnings"; empty when there are none. */
export function findingCounts(errors: number, warnings: number): string {
  const parts = [
    errors > 0 ? `${errors} error${errors === 1 ? '' : 's'}` : '',
    warnings > 0 ? `${warnings} warning${warnings === 1 ? '' : 's'}` : '',
  ].filter(Boolean);
  return parts.join(' and ');
}

export interface ReviewChecksProps {
  /** The readiness read; the line is left out until it answers, or when it fails. */
  readiness: IncidentReadiness | undefined;
  /** The NIBRS view; the line is left out until it answers, or when it fails (the NIBRS section says so). */
  nibrs: IncidentNibrs | undefined;
  /** Where each missing item is supplied on the screen; an item with none is text. */
  targets?: Partial<ReadinessTargets>;
  /** That answers of the state report were filled in from the type, and who checked them (4.13, entry by type, E14). */
  filled?: string | undefined;
  /** Approve is offered: what approving would do with what is found is said beside it. */
  canApprove: boolean;
  /** The report is a draft, which approving opens: the server then refuses one that lacks a required item. */
  isDraft: boolean;
}

export function ReviewChecks({ readiness, nibrs, targets, filled, canApprove, isDraft }: ReviewChecksProps) {
  if (!readiness && !nibrs) return null;
  const missing = readiness && !readiness.isComplete ? readiness.missing : [];
  const errors = nibrs?.errorCount ?? 0;
  const warnings = nibrs?.warningCount ?? 0;
  return (
    <section className={styles.reviewChecks} aria-labelledby="review-checks-heading">
      <h3 id="review-checks-heading" className={styles.reviewChecksHeading}>
        Before you decide
      </h3>
      <ul>
        {readiness &&
          (missing.length > 0 ? (
            <li>
              <XCircle aria-hidden="true" className={styles.reviewCheckDanger} />
              <span>
                Missing, though your agency requires it:{' '}
                {missing.map((code, i) => (
                  <span key={code}>
                    {i > 0 && (i === missing.length - 1 ? ' and ' : ', ')}
                    <FieldLink targets={targets?.[code as keyof ReadinessTargets] ?? []}>
                      {readinessLabels[code] ?? code}
                    </FieldLink>
                  </span>
                ))}
                .{canApprove && isDraft && ' Approving is refused until it is added: return the report to its author.'}
              </span>
            </li>
          ) : (
            <li>
              <CheckCircle2 aria-hidden="true" className={styles.reviewCheckSuccess} />
              <span>Everything your agency requires is on the report.</span>
            </li>
          ))}
        {nibrs &&
          // A finding counts even with no Group A offense: a standalone Texas Segment 9 is checked without one.
          (errors + warnings === 0 && nibrs.offenses.length === 0 ? (
            <li>
              <CheckCircle2 aria-hidden="true" className={styles.reviewCheckMuted} />
              <span>The NIBRS check has no Group A offense to check.</span>
            </li>
          ) : errors + warnings === 0 ? (
            <li>
              <CheckCircle2 aria-hidden="true" className={styles.reviewCheckSuccess} />
              <span>The NIBRS check finds nothing to fix.</span>
            </li>
          ) : (
            <li>
              {errors > 0 ? (
                <XCircle aria-hidden="true" className={styles.reviewCheckDanger} />
              ) : (
                <AlertTriangle aria-hidden="true" className={styles.reviewCheckWarning} />
              )}
              <span>
                The NIBRS check finds{' '}
                <span
                  className={[nibrsStyles.tag, errors > 0 ? nibrsStyles.tagDanger : nibrsStyles.tagWarning].join(' ')}
                >
                  {findingCounts(errors, warnings)}
                </span>
                .{canApprove && errors > 0 && ' Approving records the errors with the approval.'}{' '}
                <FieldLink targets={nibrsFindingsTargets}>Read the findings</FieldLink>
              </span>
            </li>
          ))}
        {filled && (
          <li>
            <Info aria-hidden="true" className={styles.reviewCheckMuted} />
            <span>
              Some answers of the state report were {filled.charAt(0).toLowerCase() + filled.slice(1)}{' '}
              <FieldLink targets={['sec-nibrs']}>Read them</FieldLink>
            </span>
          </li>
        )}
      </ul>
    </section>
  );
}
