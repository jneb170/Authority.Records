// The case's filings with the prosecutor (GET /cases/{id}/filings), read only: each filing with its state, charges,
// decision, the disclosures sent and what the prosecutor has not received yet (CaseFilingsSection.razor). The packet of
// each disclosure, and a draft's preview, download as a PDF from POST /filings/{id}/packet/pdf (each one logged on the
// filing); the buttons show only where the server would build the packet. A disclosure that sent files (roadmap 1.8, D26)
// also downloads as a ZIP with them, from POST /filings/{id}/packet/bundle.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import type { AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DownloadPdfButton, DownloadZipButton } from '../../components/DownloadButtons';
import { ProblemMessage } from '../../components/ProblemMessage';
import { claimFocus } from '../../layout/focusHeading';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  caseFilingsQuery,
  downloadFilingBundle,
  filingRoutes,
  printFilingPacket,
  type CaseDetail,
  type CaseFiling,
  type CaseFilings,
} from './api';
import { caseRoles } from './caseActions';
import type { StepContext } from './CaseSteps';
import { useDoneMessage } from './CaseWorkItems';
import { afterFilingChange, FilingForm, type FilingFormKind } from './FilingForms';
import { shownName } from './filingDefendants';
import { ageText } from './caseCodes';
import { arrangeLeftOut, filesText, leftOutFor, sentence, someoneElseDownloads } from './filingFiles';
import { formatInstantDate } from './caseTime';
import { focusWhenPresent } from '../../components/focusAfterDialog';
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

/** A filing's packet as a PDF from the API: a disclosure as sent, or a draft's live preview. Each one is logged. */
function PacketButton({ filingId, disclosure, label }: { filingId: string; disclosure?: number; label: string }) {
  return (
    <DownloadPdfButton
      inline
      label={label}
      busyLabel="Preparing the packet…"
      failure="Could not print the packet"
      send={printFilingPacket(filingId, disclosure)}
      fallbackName={`filing-packet${disclosure !== undefined ? `-disclosure-${disclosure}` : '-draft-preview'}.pdf`}
    />
  );
}

export function FilingsSection({
  caseId,
  settings,
  user,
  detail,
  ctx,
}: {
  caseId: string;
  settings: AgencySettings;
  user: CurrentUser;
  detail: CaseDetail;
  ctx: StepContext;
}) {
  const { data, error } = useQuery(caseFilingsQuery(caseId));
  const [open, setOpen] = useState<{ kind: FilingFormKind; filingId?: string | undefined }>();
  const [discarding, setDiscarding] = useState<CaseFiling>();
  const [discardProblem, setDiscardProblem] = useState<unknown>();
  const queryClient = useQueryClient();
  const { view: doneView, setDone } = useDoneMessage();
  // The case's investigator or a supervisor, working cases (CaseFilingsSection.razor, CanWork); the server decides.
  const { isSupervisor, isPrimary, works } = caseRoles(user, detail);
  const canWork = works && (isSupervisor || isPrimary);
  // ExportFilingPacketCommand needs case.work as the case's investigator or a supervisor (CaseCommandSupport), and
  // building a packet everything it carries (FilingPacketBuilder), the case's incident among it: a reader who sees only the
  // case (incidentHidden) is refused every packet, so filing and disclosing too.
  const mayOpenPacket =
    canWork &&
    !detail.incidentHidden &&
    [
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
  // The button that opened a form takes the focus back when it is cancelled (the toolbars hide while it is open).
  const opener = useRef<string>(undefined);
  const openForm = (kind: FilingFormKind, filingId?: string) => {
    setDone(undefined);
    opener.current = document.activeElement instanceof HTMLElement ? document.activeElement.id : undefined;
    setOpen({ kind, filingId });
  };
  const cancelForm = () => {
    setOpen(undefined);
    const id = opener.current;
    if (id) focusWhenPresent(() => document.getElementById(id));
  };
  const form = (filing?: CaseFiling) =>
    open && data && (open.filingId ?? undefined) === filing?.id ? (
      <FilingForm
        key={`${open.kind}-${filing?.id ?? 'new'}`}
        kind={open.kind}
        caseId={caseId}
        detail={detail}
        data={data}
        filing={filing}
        ctx={ctx}
        onCancel={cancelForm}
        onDone={(message) => {
          setOpen(undefined);
          setDone(message);
        }}
      />
    ) : null;
  // Naming a defendant needs name.read (StartCaseFilingCommand): without it there is nothing to choose from.
  const mayName = data?.defendants !== null && data?.defendants !== undefined;
  // One discard at a time: a second press while the first is on its way sends nothing.
  const discardSent = useRef(false);
  const discard = async (f: CaseFiling) => {
    if (discardSent.current) return;
    discardSent.current = true;
    setDiscardProblem(undefined);
    try {
      await filingRoutes.discard(f.id);
      setDiscarding(undefined);
      await afterFilingChange(queryClient, caseId);
      setDone(`Draft filing ${f.number} discarded.`);
    } catch (e) {
      setDiscarding(undefined);
      setDiscardProblem(e);
    } finally {
      discardSent.current = false;
    }
  };

  return (
    <Section
      id="filing"
      title="Prosecutor filing"
      lead="A filing sends the prosecutor the report, the case and the report's arrests, citations and property, but for what its form lists as not in the packet. What is written or struck later is disclosed from here."
    >
      {doneView}
      {discardProblem !== undefined && (
        <ProblemMessage
          error={discardProblem}
          action="Could not discard the draft"
          onDismiss={() => setDiscardProblem(undefined)}
        />
      )}
      {data && canWork && !open && (
        <div className={styles.toolbar}>
          {data.canStartFiling && mayName && data.offices.length > 0 && (
            <Button id="filing-start" onPress={() => openForm('start')}>
              Start a filing
            </Button>
          )}
          {data.canStartFiling && data.offices.length === 0 && (
            <p className={styles.muted}>
              Add your prosecutor offices in Administration, Picklist items (Prosecutor Office), to file cases.
            </p>
          )}
          {data.canStartFiling && !mayName && (
            <p className={styles.muted}>Your role cannot read names, so it cannot name a defendant.</p>
          )}
          {!data.canStartFiling && data.filings.every((f) => f.status !== 'Draft') && (
            <p className={styles.muted}>A case is filed once it is assigned and open.</p>
          )}
        </div>
      )}
      {open?.kind === 'start' && form(undefined)}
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
                <span className={styles.strong}>
                  {shownName(f.defendantName ?? 'Defendant (you cannot read names)', f.pseudonym, f.nameWithheld)}
                </span>{' '}
                · {f.prosecutorOffice} · {f.custodyLabel}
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
                  This filing names an arrest you cannot read.
                  {f.status === 'Draft' && ' Someone who can read arrests must edit, file or discard it.'}
                </p>
              )}
              {f.status === 'Draft' && f.checklist.length > 0 && (
                <p className={styles.muted}>
                  Packet checklist: {f.checklist.length - unanswered(f)} of {f.checklist.length} answered
                  {unanswered(f) > 0 && data.checklistBlocks && ' · every item must be answered before filing'}
                </p>
              )}
              {f.status === 'Draft' && mayOpenPacket && !f.namesHiddenArrest && (
                <PacketButton filingId={f.id} label="Preview packet (PDF)" />
              )}
              {f.disclosures.length > 0 && (
                <div>
                  <p className={styles.muted}>Sent:</p>
                  <ul className={styles.charges} aria-label={`Disclosures sent, filing ${f.number}`}>
                    {f.disclosures.map((d) => {
                      const name = d.isSupplemental ? `Disclosure ${d.number}` : 'Filing packet';
                      return (
                        <li key={d.number}>
                          {name}{' '}
                          <span className={styles.muted}>
                            ({day(d.disclosedAtUtc)}, {d.itemCount} {d.itemCount === 1 ? 'item' : 'items'}, certified by{' '}
                            {d.certifiedByName ?? 'Unknown user'})
                          </span>
                          {mayOpenPacket && (
                            <div className={styles.packetDownloads}>
                              <PacketButton filingId={f.id} disclosure={d.number} label={`${name} (PDF)`} />
                              {d.fileCount > 0 && (
                                <DownloadZipButton
                                  inline
                                  label={`${name} with ${filesText(d.fileCount)} (ZIP)`}
                                  busyLabel="Putting the files together…"
                                  failure="Could not download the packet with its files"
                                  send={downloadFilingBundle(f.id, d.number)}
                                  fallbackName={`filing-packet-disclosure-${d.number}.zip`}
                                />
                              )}
                            </div>
                          )}
                        </li>
                      );
                    })}
                  </ul>
                  {mayOpenPacket && f.withheldFileCount > 0 && f.disclosures.some((d) => d.fileCount > 0) && (
                    <p>
                      {f.withheldFileCount === 1
                        ? '1 file on this case may name a protected victim'
                        : `${f.withheldFileCount} files on this case may name a protected victim`}
                      , so your copy leaves {f.withheldFileCount === 1 ? 'it' : 'them'} out. {someoneElseDownloads}
                    </p>
                  )}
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
              {(f.status === 'Filed' || f.status === 'Accepted') && f.notSent.length > 0 && (
                <div className={styles.undisclosed}>
                  <p className={styles.strong}>Held back from this filing</p>
                  <ul className={styles.charges}>
                    {leftOutFor(f.notSent).map((left) => (
                      <li key={left}>{sentence(left)}</li>
                    ))}
                  </ul>
                  <p className={styles.muted}>A disclosure from here leaves it out. {arrangeLeftOut}</p>
                </div>
              )}
              {canWork && open?.filingId !== f.id && (
                <FilingActions
                  filing={f}
                  data={data}
                  mayName={mayName}
                  // A hidden arrest stops what reads it (edit, file, disclose, discard, refile); the decision and the
                  // prosecutor's number do not (the server checks the arrest only for those that read it).
                  hiddenArrest={f.namesHiddenArrest === true}
                  packets={mayOpenPacket}
                  onOpen={(kind) => openForm(kind, f.id)}
                  onDiscard={() => setDiscarding(f)}
                />
              )}
              {open?.kind !== 'start' && form(f)}
            </li>
          ))}
        </ul>
      )}
      <ConfirmDialog
        isOpen={discarding !== undefined}
        title={`Discard draft filing ${discarding?.number ?? ''}?`}
        confirmLabel="Discard draft"
        onCancel={() => setDiscarding(undefined)}
        onConfirm={() => discarding && void discard(discarding)}
      >
        The draft is kept on the case, marked discarded. Nothing has been sent to the prosecutor.
      </ConfirmDialog>
    </Section>
  );
}

/** What can be done with a filing now (CaseFilingsSection.razor, the filing's buttons). */
function FilingActions({
  filing: f,
  data,
  mayName,
  hiddenArrest,
  packets,
  onOpen,
  onDiscard,
}: {
  filing: CaseFiling;
  data: CaseFilings;
  mayName: boolean;
  hiddenArrest: boolean;
  /** File and disclose build the packet, which needs everything it carries (FilingPacketBuilder). */
  packets: boolean;
  onOpen: (kind: FilingFormKind) => void;
  onDiscard: () => void;
}) {
  const takesDisclosures = f.status === 'Filed' || f.status === 'Accepted';
  const label = (action: string) => `${action}, filing ${f.number}`;
  const id = (action: string) => `filing-${f.id}-${action}`;
  return (
    <div className={styles.toolbar}>
      {f.status === 'Draft' && !hiddenArrest && (
        <>
          {mayName && (
            <Button id={id('edit')} aria-label={label('Edit')} onPress={() => onOpen('edit')}>
              Edit
            </Button>
          )}
          {data.canStartFiling && packets && (
            <Button
              id={id('file')}
              aria-label={label('File with prosecutor')}
              variant="primary"
              onPress={() => onOpen('file')}
            >
              File with prosecutor
            </Button>
          )}
          <Button aria-label={label('Discard')} onPress={onDiscard}>
            Discard
          </Button>
        </>
      )}
      {f.status === 'Filed' && (
        <Button id={id('decide')} aria-label={label('Record decision')} onPress={() => onOpen('decide')}>
          Record decision
        </Button>
      )}
      {takesDisclosures && (
        <Button id={id('number')} aria-label={label("Prosecutor's number")} onPress={() => onOpen('caseNumber')}>
          Prosecutor's number
        </Button>
      )}
      {takesDisclosures && f.undisclosed.length > 0 && packets && !hiddenArrest && (
        <Button id={id('disclose')} aria-label={label('Disclose to prosecutor')} onPress={() => onOpen('disclose')}>
          Disclose to prosecutor
        </Button>
      )}
      {f.status === 'Returned' &&
        typeof f.refiledByNumber !== 'number' &&
        data.canStartFiling &&
        mayName &&
        !hiddenArrest && (
          <Button id={id('refile')} aria-label={label('Refile')} onPress={() => onOpen('refile')}>
            Refile
          </Button>
        )}
    </div>
  );
}

/** CaseFilingDto.UnansweredChecklistCount: items answered "Missing". */
const unanswered = (f: CaseFiling) => f.checklist.filter((c) => c.answer === 'Missing').length;
