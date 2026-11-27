// The case's filings with the prosecutor (GET /cases/{id}/filings), read only: each filing with its state, charges,
// decision, the disclosures sent and what the prosecutor has not received yet (CaseFilingsSection.razor). The packet of
// each disclosure, and a draft's preview, open as the classic PDF page until a PDF route exists under /api/v1
// (Documents/specs/web-cases.md, API gap 3); the links show only where the server would build it.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { ProblemMessage } from '../../components/ProblemMessage';
import { claimFocus } from '../../layout/focusHeading';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { caseFilingsQuery, type CaseFiling } from './api';
import { ageText } from './caseCodes';
import { formatInstantDate } from './caseTime';
import { Section } from './CaseSections';
import styles from './caseScreen.module.css';

type FilingCharge = CaseFiling['charges'][number];

/** "Burglary of a habitation (2 counts) · PC 30.02 · Felony 2 · DPS 22990003" (CaseFilingsSection.ChargeText). */
export function chargeText(c: FilingCharge): string {
  const parts = [c.statute, c.level, c.dpsOffenseCode ? `DPS ${c.dpsOffenseCode}` : null].filter(Boolean);
  const counts = c.counts === 1 ? '' : ` (${c.counts} counts)`;
  return `${c.offenseName}${counts}${parts.length > 0 ? ` · ${parts.join(' · ')}` : ''}`;
}

const sameCharges = (f: CaseFiling) =>
  f.charges.length === f.acceptedCharges.length &&
  f.charges.every((c, i) => c.chargeId === f.acceptedCharges[i]?.chargeId && c.counts === f.acceptedCharges[i]?.counts);

/** The classic packet page (FilingPacketPdf.cshtml): a disclosure as sent, or a draft's live preview. */
export const packetHref = (filingId: string, disclosure?: number) =>
  `/cases/filings/${filingId}/packet${disclosure !== undefined ? `?disclosure=${disclosure}` : ''}`;

export function FilingsSection({
  caseId,
  settings,
  user,
}: {
  caseId: string;
  settings: AgencySettings;
  user: CurrentUser;
}) {
  const { data, error } = useQuery(caseFilingsQuery(caseId));
  // ExportFilingPacketCommand needs case.work, and building a packet everything it carries (FilingPacketBuilder).
  const mayOpenPacket = [
    Permissions.caseWork,
    Permissions.caseRead,
    Permissions.nameRead,
    Permissions.locationRead,
    Permissions.recordsRead,
  ].every((p) => hasPermission(user, p));

  // A queue row for a case to file links here with #filing: once the section is on the page, its heading takes the
  // focus (claimFocus, so the page's h1 does not take it back and scroll the view to the top).
  const loaded = Boolean(data);
  useEffect(() => {
    if (loaded && window.location.hash === '#filing') claimFocus(document.getElementById('filing-title'));
  }, [loaded]);

  const day = (utc: string) => formatInstantDate(utc, settings.timeZoneId);
  const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);
  return (
    <Section
      id="filing"
      title="Prosecutor filing"
      lead="Everything on the case goes to the prosecutor with a filing; what is written or struck later is disclosed from here."
    >
      {error ? (
        <ProblemMessage error={error} action="Could not load the filings" />
      ) : !data ? (
        <p className={styles.muted} aria-busy="true">
          Loading the filings…
        </p>
      ) : data.filings.length === 0 ? (
        <p className={styles.muted}>
          Not filed with a prosecutor.
          {/* Null for a reader who cannot read arrests: then nothing is said about them, never "none". */}
          {data.arrests && data.arrests.length > 0 && (
            <span className={styles.text}>
              {' '}
              {data.arrests.length === 1 ? 'An arrest is' : `${data.arrests.length} arrests are`} linked to the incident
              with no filing.
            </span>
          )}
        </p>
      ) : (
        <ul className={styles.items} aria-label="Filings">
          {data.filings.map((f) => (
            <li key={f.id} className={styles.item}>
              <h3 className={styles.itemHeading}>
                Filing {f.number} <span className={styles.flagNeutral}>{f.statusLabel}</span>
                {f.isInCustodyOverdue === true ? (
                  <span className={styles.flagDanger}>
                    In custody {ageText(f.daysInCustody ?? 0)}, past the {data.inCustodyDays}-day deadline
                  </span>
                ) : (
                  typeof f.daysInCustody === 'number' && (
                    <span className={styles.flagWarning}>In custody {ageText(f.daysInCustody)}</span>
                  )
                )}
              </h3>
              <p>
                <span className={styles.strong}>{f.defendantName ?? 'Defendant (you cannot read names)'}</span> ·{' '}
                {f.prosecutorOffice} · {f.custodyLabel}
                {f.arrestNum && ` · arrest ${f.arrestNum}`}
                {typeof f.refilesNumber === 'number' && ` · refiles filing ${f.refilesNumber}`}
                {typeof f.refiledByNumber === 'number' && ` · refiled as filing ${f.refiledByNumber}`}
                {f.prosecutorCaseNumber && (
                  <>
                    {' '}
                    · prosecutor's no. <span className={styles.strong}>{f.prosecutorCaseNumber}</span>
                  </>
                )}
              </p>
              {f.charges.length > 0 && (
                <ul className={styles.charges} aria-label={`Charges filed, filing ${f.number}`}>
                  {f.charges.map((c) => (
                    <li key={c.sequence}>{chargeText(c)}</li>
                  ))}
                </ul>
              )}
              {f.acceptedCharges.length > 0 && !sameCharges(f) && (
                <>
                  <p>Accepted as:</p>
                  <ul className={styles.charges} aria-label={`Charges as accepted, filing ${f.number}`}>
                    {f.acceptedCharges.map((c) => (
                      <li key={c.sequence}>{chargeText(c)}</li>
                    ))}
                  </ul>
                </>
              )}
              <p className={styles.muted}>
                {f.filedAtUtc
                  ? `Filed ${when(f.filedAtUtc)} by ${f.filedByName ?? 'Unknown user'}${f.methodLabel ? ` (${f.methodLabel})` : ''}`
                  : `Started ${day(f.draftedAtUtc)} by ${f.draftedByName ?? 'Unknown user'}`}
                {f.decidedAtUtc &&
                  ` · decision recorded ${day(f.decidedAtUtc)} by ${f.decidedByName ?? 'Unknown user'}`}
              </p>
              {f.declineReasonLabel && (
                <p>
                  <span className={styles.strong}>Declined:</span> {f.declineReasonLabel}
                </p>
              )}
              {f.decisionNote && <p className={styles.reason}>{f.decisionNote}</p>}
              {f.namesHiddenArrest && (
                <p className={styles.muted}>
                  This filing names an arrest you cannot read. Someone who can read arrests must edit, file or discard
                  it.
                </p>
              )}
              {f.status === 'Draft' && f.checklist.length > 0 && (
                <p className={styles.muted}>
                  Packet checklist: {f.checklist.length - unanswered(f)} of {f.checklist.length} answered
                  {unanswered(f) > 0 && data.checklistBlocks && ' · every item must be answered before filing'}
                </p>
              )}
              {f.status === 'Draft' && mayOpenPacket && !f.namesHiddenArrest && (
                <p>
                  <a href={packetHref(f.id)} target="_blank" rel="noopener">
                    Preview packet (PDF, opens in a new tab)
                  </a>
                </p>
              )}
              {f.disclosures.length > 0 && (
                <div>
                  <p className={styles.muted}>Sent:</p>
                  <ul className={styles.charges} aria-label={`Disclosures sent, filing ${f.number}`}>
                    {f.disclosures.map((d) => {
                      const name = d.isSupplemental ? `Disclosure ${d.number}` : 'Filing packet';
                      return (
                        <li key={d.number}>
                          {mayOpenPacket ? (
                            <a href={packetHref(f.id, d.number)} target="_blank" rel="noopener">
                              {name} (PDF, opens in a new tab)
                            </a>
                          ) : (
                            name
                          )}{' '}
                          <span className={styles.muted}>
                            ({day(d.disclosedAtUtc)}, {d.itemCount} {d.itemCount === 1 ? 'item' : 'items'}, certified by{' '}
                            {d.certifiedByName ?? 'Unknown user'})
                          </span>
                        </li>
                      );
                    })}
                  </ul>
                </div>
              )}
              {f.undisclosed.length > 0 && (
                <div className={styles.undisclosed}>
                  <p className={styles.strong}>Not yet disclosed to the prosecutor ({f.undisclosed.length})</p>
                  <ul className={styles.charges}>
                    {f.undisclosed.map((u) => (
                      <li key={`${u.itemType}-${u.itemId}`}>
                        {u.label}
                        {typeof u.lastDisclosureNumber === 'number' && (
                          <span className={styles.muted}> · changed since disclosure {u.lastDisclosureNumber}</span>
                        )}
                      </li>
                    ))}
                  </ul>
                </div>
              )}
            </li>
          ))}
        </ul>
      )}
    </Section>
  );
}

/** CaseFilingDto.UnansweredChecklistCount: items answered "Missing". */
const unanswered = (f: CaseFiling) => f.checklist.filter((c) => c.answer === 'Missing').length;
