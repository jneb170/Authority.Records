// The parts of the warrant page (WarrantScreen.tsx), read only: the cautions first in the alert style (D12), then the
// facts, the subject, the charges, bond and extradition, the links, the pack check, the history in date order and the
// state file entries. The server writes the status sentence and decides every flag; this only shows them.
import type { ReactNode } from 'react';
import { Link } from '@tanstack/react-router';
import { AlertTriangle } from 'lucide-react';
import type { components } from '../../api/schema.gen';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { formatInstant, resolveLocal, utcInstant } from '../../time/zonedTime';
import type { Warrant } from './api';
import {
  bondText,
  cancelReasonLabel,
  cautionText,
  closingLabel,
  confirmationOutcomeLabel,
  confirmedWithLabel,
  levelLabel,
  methodLabel,
  ownerLabel,
  sourceLabel,
  stateFileKindLabel,
  validationContactLabel,
  validationOutcomeLabel,
} from './labels';
import styles from './warrants.module.css';
import { Dd } from '../../components/Value';

type Schemas = components['schemas'];
export type Names = Record<string, string> | undefined;
export interface Clock {
  timeZoneId: string;
  timeDisplayFormat: string;
}

export function Card({ id, title, children }: { id: string; title: string; children: ReactNode }) {
  return (
    <section className={styles.card} aria-labelledby={id}>
      <h2 id={id} className={styles.cardTitle}>
        {title}
      </h2>
      {children}
    </section>
  );
}

export function Facts({ children }: { children: ReactNode }) {
  return <dl className={styles.facts}>{children}</dl>;
}

/** A labelled value; an empty one says "None" in muted text rather than leaving a gap. */
export function Fact({ label, mono, children }: { label: string; mono?: boolean; children?: ReactNode }) {
  const empty = children === undefined || children === null || children === '' || children === false;
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <Dd className={empty ? styles.empty : mono ? styles.mono : undefined}>{empty ? 'None' : children}</Dd>
    </div>
  );
}

/** A user a record names, by name where the caller may see it, else "a user of the agency". */
export const userText = (names: Names, id: string | null | undefined) =>
  id ? (names?.[id] ?? 'a user of the agency') : undefined;

/** The catalog's offense level as words ("FirstDegreeFelony" reads "first degree felony"). */
export const offenseLevelText = (level: string) =>
  level
    .replace(/([a-z])([A-Z])/g, '$1 $2')
    .replace(/([A-Z])([A-Z][a-z])/g, '$1 $2')
    .toLowerCase();

const when = (utc: string, clock: Clock) => formatInstant(utcInstant(utc), clock.timeZoneId, clock.timeDisplayFormat);

/** The cautions, first on the page, in the alert style; nothing when there are none. */
export function Cautions({ warrant }: { warrant: Warrant }) {
  if (warrant.cautions.length === 0 && !warrant.cautionNote) return null;
  return (
    <section className={styles.cautions} aria-labelledby="warrant-cautions">
      <h2 id="warrant-cautions">
        <AlertTriangle aria-hidden="true" className={styles.titleIcon} />
        Caution
      </h2>
      <ul>
        {warrant.cautions.map((c) => (
          <li key={c.cautionId}>
            <strong>{cautionText(c)}</strong>
          </li>
        ))}
      </ul>
      {warrant.cautionNote && <p>{warrant.cautionNote}</p>}
    </section>
  );
}

export function WarrantFacts({ warrant }: { warrant: Warrant }) {
  return (
    <Card id="warrant-facts" title="The warrant">
      <Facts>
        <Fact label="Type">{warrant.typeLabel}</Fact>
        <Fact label="Warrant #" mono>
          {warrant.warrantNumber}
        </Fact>
        <Fact label="Court case #" mono>
          {warrant.courtCaseNumber}
        </Fact>
        <Fact label="Issuing court">{warrant.issuingCourtName}</Fact>
        <Fact label="Court ORI" mono>
          {warrant.issuingCourtOri}
        </Fact>
        <Fact label="Issuing state">{warrant.issuingState}</Fact>
        <Fact label="Judge or magistrate">{warrant.judgeName}</Fact>
        <Fact label="Issued">{warrant.issuedOn}</Fact>
        <Fact label="Received">{warrant.receivedOn}</Fact>
        <Fact label="Stated expiry">
          {warrant.expiresOn &&
            (warrant.pastStatedExpiry ? `${warrant.expiresOn} (past: confirm with the court)` : warrant.expiresOn)}
        </Fact>
        <Fact label="Level">{levelLabel(warrant.level)}</Fact>
        <Fact label="Where the paper is">{warrant.paperLocation}</Fact>
        <Fact label="Notes">{warrant.notes}</Fact>
      </Facts>
    </Card>
  );
}

export function Subject({ warrant }: { warrant: Warrant }) {
  const user = useCurrentUser();
  const s = warrant.subject;
  const canOpenName = hasPermission(user, Permissions.nameRead) && s.displayName !== null;
  return (
    <Card id="warrant-subject" title="Wanted person">
      <Facts>
        <Fact label="Name record">
          {canOpenName ? (
            <Link to="/names/$nameId" params={{ nameId: s.nameId }}>
              {s.displayName}
              {s.nameRecordNumber !== null && ` (name #${s.nameRecordNumber})`}
            </Link>
          ) : s.nameRecordNumber !== null ? (
            `Name #${s.nameRecordNumber}`
          ) : (
            'Withheld'
          )}
        </Fact>
        <Fact label="Name as on the warrant">{s.nameAsOnWarrant}</Fact>
        <Fact label="Date of birth as on the warrant">{s.dateOfBirthOnWarrant}</Fact>
        {s.deceased && <Fact label="Deceased">Recorded as deceased: recall or cancel this warrant.</Fact>}
      </Facts>
      {warrant.packCheckMissing.length > 0 && (
        <div className={styles.warningBox}>
          <h3 className={styles.subTitle}>Before entry in the state file</h3>
          <p>
            The name record lacks what a wanted person entry needs: {warrant.packCheckMissing.join(', ').toLowerCase()}.
            Complete the name record. The CJIS Systems Agency's manual governs which fields an entry requires.
          </p>
        </div>
      )}
    </Card>
  );
}

export function Charges({ warrant }: { warrant: Warrant }) {
  return (
    <Card id="warrant-charges" title="Charges">
      <ol className={styles.list}>
        {warrant.charges.map((c) => (
          <li key={c.id}>
            <strong>{c.chargeLabel ?? c.offenseText ?? 'Charge not found'}</strong>
            {c.counts > 1 && `, ${c.counts} counts`}
            {c.statute && `, ${c.statute}`}
            {c.offenseLevel && ` (${offenseLevelText(c.offenseLevel)})`}
            {c.ncicOffenseCode && <span className={styles.mono}> · NCIC {c.ncicOffenseCode}</span>}
            {c.originalCaseNumber && <span className={styles.mono}> · case {c.originalCaseNumber}</span>}
          </li>
        ))}
      </ol>
    </Card>
  );
}

export function BondAndExtradition({ warrant }: { warrant: Warrant }) {
  return (
    <Card id="warrant-bond" title="Bond and extradition">
      <Facts>
        <Fact label="Bond">{bondText(warrant.bond)}</Fact>
        <Fact label="Bond note">{warrant.bond.note}</Fact>
        <Fact label="Extradition">{`${warrant.extraditionDescription} (EXL ${warrant.extraditionCode})`}</Fact>
        <Fact label="Extradition limits">{warrant.extraditionLimits}</Fact>
      </Facts>
    </Card>
  );
}

/** The links (D14): a row only for a reader of that type; the server answers null both for none and for withheld. */
export function Links({ warrant }: { warrant: Warrant }) {
  const user = useCurrentUser();
  const canReadIncidents = hasPermission(user, Permissions.incidentRead);
  const canReadCitations = hasPermission(user, Permissions.citationRead);
  // The server withholds a warrant's case unless the user reads incidents too (RecordAccess.CanReadCases), as the case screens ask.
  const canReadCases = hasPermission(user, Permissions.caseRead) && canReadIncidents;
  if (!canReadIncidents && !canReadCitations && !canReadCases) return null;
  return (
    <Card id="warrant-links" title="Where it came from">
      <Facts>
        {canReadIncidents && (
          <Fact label="Incident">
            {warrant.linkedIncident && (
              <Link to="/incidents/$incidentId" params={{ incidentId: warrant.linkedIncident.id }}>
                Incident #{warrant.linkedIncident.recordNumber}
              </Link>
            )}
          </Fact>
        )}
        {canReadCitations && (
          <Fact label="Citation">
            {warrant.linkedCitation && (
              <Link to="/citations/$citationId" params={{ citationId: warrant.linkedCitation.id }}>
                Citation #{warrant.linkedCitation.recordNumber}
              </Link>
            )}
          </Fact>
        )}
        {canReadCases && (
          <Fact label="Case">
            {warrant.linkedCase && (
              <Link to="/cases/$caseId" params={{ caseId: warrant.linkedCase.id }}>
                {/* A case has no number of its own: the read gives its incident's. */}
                {warrant.linkedCase.recordNumber !== null
                  ? `The case of incident #${warrant.linkedCase.recordNumber}`
                  : 'The case'}
              </Link>
            )}
          </Fact>
        )}
      </Facts>
    </Card>
  );
}

export function StateFile({ warrant, names }: { warrant: Warrant; names: Names }) {
  const entries = warrant.history.stateFileEntries;
  return (
    <Card id="warrant-state-file" title="State file">
      <Facts>
        <Fact label="Entered by">
          {warrant.stateFileOwner === 'OtherAgency'
            ? `${warrant.ownerAgencyName ?? 'Another agency'}${warrant.ownerAgencyOri ? ` (${warrant.ownerAgencyOri})` : ''}`
            : ownerLabel(warrant.stateFileOwner ?? 'ThisAgency')}
        </Fact>
        {warrant.stateFileOwner === 'NotEntered' && <Fact label="Why not">{warrant.notEnteredReason}</Fact>}
        {warrant.stateFileOwner === 'ThisAgency' && <Fact label="Next validation due">{warrant.validationDueOn}</Fact>}
      </Facts>
      <h3 className={styles.subTitle}>What was done in the state file</h3>
      <p className={styles.note}>Kept by hand: recording an entry here sends nothing to the state file or NCIC.</p>
      {entries.length === 0 ? (
        <p className={styles.empty}>Nothing recorded.</p>
      ) : (
        <ul className={styles.list}>
          {entries.map((e) => (
            <li key={e.id} className={e.withdrawal ? styles.withdrawn : undefined}>
              <strong>{stateFileKindLabel(e.kind)}</strong> {e.on}
              {e.number && <span className={styles.mono}> · {e.number}</span>}
              {(e.byUserId || e.byText) && `, by ${userText(names, e.byUserId) ?? e.byText}`}
              {e.note && <>. {e.note}</>}
              <Withdrawn w={e.withdrawal} names={names} />
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

/** Everyone the history names, so their names are read once. */
export function historyUserIds(warrant: Warrant): string[] {
  const h = warrant.history;
  const withdrawn = [
    ...h.confirmations,
    ...h.attempts,
    ...h.locates,
    ...h.services,
    ...h.statusEntries,
    ...h.validations,
    ...h.stateFileEntries,
  ];
  return [
    ...withdrawn.map((e) => e.recordedByUserId),
    ...withdrawn.map((e) => e.withdrawal?.byUserId),
    ...h.attempts.map((e) => e.byUserId),
    ...h.services.map((e) => e.byUserId),
    ...h.stateFileEntries.map((e) => e.byUserId),
    ...h.checks.map((e) => e.checkedByUserId),
    ...h.relinks.map((e) => e.recordedByUserId),
  ].filter((x): x is string => Boolean(x));
}

/** The instant an agency date (yyyy-mm-dd) begins in its zone: the first midnight, or the moment after a skipped one. */
export function dayStart(date: string, zone: string): number {
  const r = resolveLocal(`${date}T00:00`, zone);
  if (!r) return Number.NaN;
  return r.kind === 'exact' ? r.instant : r.kind === 'ambiguous' ? r.earlier.instant : r.shifted.instant;
}

interface Line {
  key: string;
  /**
   * Sorts the timeline: the instant of the entry (ms), or for an entry with a date alone, the start of that day in the
   * agency's zone. Never the local wall-clock text, which runs backwards in the hour the clocks repeat.
   */
  at: number;
  node: ReactNode;
  withdrawn: boolean;
}

/** Every entry but the state file's, in the order it happened: by its instant, or a date's start in the agency's zone. */
export function timeline(warrant: Warrant, names: Names, clock: Clock): Line[] {
  const h = warrant.history;
  const local = utcInstant;
  const day = (date: string) => dayStart(date, clock.timeZoneId);
  const lines: Line[] = [
    ...h.confirmations.map((c) => ({
      key: `c:${c.id}`,
      at: local(c.confirmedAtUtc),
      withdrawn: c.withdrawal !== null,
      node: (
        <>
          <strong>{confirmationOutcomeLabel(c.outcome)}</strong> with {confirmedWithLabel(c.with).toLowerCase()}
          {c.withWhom && ` (${c.withWhom})`}, {when(c.confirmedAtUtc, clock)}
          {c.note && <>. {c.note}</>}
          <Withdrawn w={c.withdrawal} names={names} />
        </>
      ),
    })),
    ...h.attempts.map((a) => ({
      key: `a:${a.id}`,
      at: local(a.attemptedAtUtc),
      withdrawn: a.withdrawal !== null,
      node: (
        <>
          <strong>Service attempt</strong>, {when(a.attemptedAtUtc, clock)}: {a.resultLabel ?? 'result not found'}
          {a.addressTried && `, at ${a.addressTried}`}
          {(a.byUserId || a.byText) && `, by ${userText(names, a.byUserId) ?? a.byText}`}
          {a.note && <>. {a.note}</>}
          <Withdrawn w={a.withdrawal} names={names} />
        </>
      ),
    })),
    ...h.locates.map((l) => ({
      key: `l:${l.id}`,
      at: day(l.heldSince),
      withdrawn: l.withdrawal !== null,
      node: (
        <>
          <strong>Located</strong>: held by {l.holdingAgency} since {l.heldSince}
          {l.holdingReference && ` (their reference ${l.holdingReference})`}
          {l.pickup && `. Pickup: ${l.pickup}`}
          <Withdrawn w={l.withdrawal} names={names} />
        </>
      ),
    })),
    ...h.services.map((s) => ({
      key: `s:${s.id}`,
      at: local(s.servedAtUtc),
      withdrawn: s.withdrawal !== null,
      node: (
        <>
          <strong>Served</strong>, {when(s.servedAtUtc, clock)}: {methodLabel(s.method).toLowerCase()}
          {s.arrest && (
            <>
              {' '}
              (
              {s.arrest.recordNumber !== null ? (
                <Link to="/arrests/$arrestId" params={{ arrestId: s.arrest.id }}>
                  arrest #{s.arrest.recordNumber}
                </Link>
              ) : (
                'an arrest you cannot see'
              )}
              )
            </>
          )}
          {(s.byUserId || s.byText) && `, by ${userText(names, s.byUserId) ?? s.byText}`}
          {s.place && `, at ${s.place}`}
          {s.note && <>. {s.note}</>}
          <Withdrawn w={s.withdrawal} names={names} />
        </>
      ),
    })),
    ...h.statusEntries.map((e) => ({
      key: `x:${e.id}`,
      at: day(e.effectiveOn),
      withdrawn: e.withdrawal !== null,
      node: (
        <>
          <strong>
            {closingLabel(e.kind)}
            {e.isLateRecall && ' (after service)'}
          </strong>{' '}
          effective {e.effectiveOn}, learned {e.learnedOn} from {sourceLabel(e.learnedFrom).toLowerCase()}
          {e.cancelReason && ` (${cancelReasonLabel(e.cancelReason).toLowerCase()})`}
          {e.supersededBy && (
            <>
              , by{' '}
              <Link to="/warrants/$warrantId" params={{ warrantId: e.supersededBy.id }}>
                warrant #{e.supersededBy.recordNumber}
              </Link>
            </>
          )}
          {e.note && <>. {e.note}</>}
          <Withdrawn w={e.withdrawal} names={names} />
        </>
      ),
    })),
    ...h.checks.map((c) => ({
      key: `k:${c.id}`,
      at: local(c.checkedAtUtc),
      withdrawn: c.supersededAtUtc !== null,
      node: (
        <>
          <strong>Entry checked against the warrant</strong> by {userText(names, c.checkedByUserId)},{' '}
          {when(c.checkedAtUtc, clock)}
          {c.note && <>. {c.note}</>}
          {c.supersededAtUtc && (
            <span className={styles.muted}>
              {' '}
              · no longer stands: the facts changed {when(c.supersededAtUtc, clock)}
            </span>
          )}
        </>
      ),
    })),
    ...h.validations.map((v) => ({
      key: `v:${v.id}`,
      at: day(v.validatedOn),
      withdrawn: v.withdrawal !== null,
      node: (
        <>
          <strong>Validation: {validationOutcomeLabel(v.outcome).toLowerCase()}</strong> on {v.validatedOn}, with{' '}
          {validationContactLabel(v.contactKind).toLowerCase()}
          {v.contact && ` (${v.contact})`}
          {v.note && <>. {v.note}</>}
          <Withdrawn w={v.withdrawal} names={names} />
        </>
      ),
    })),
    ...h.relinks.map((r) => ({
      key: `r:${r.id}`,
      at: local(r.recordedAtUtc),
      withdrawn: false,
      node: (
        <>
          <strong>Subject moved to another name record</strong>, {when(r.recordedAtUtc, clock)}
          {r.reason && <>: {r.reason}</>}
        </>
      ),
    })),
  ];
  return lines.sort((a, b) => a.at - b.at);
}

export function History({ warrant, names, clock }: { warrant: Warrant; names: Names; clock: Clock }) {
  const lines = timeline(warrant, names, clock);
  return (
    <Card id="warrant-history" title="History">
      {lines.length === 0 ? (
        <p className={styles.empty}>Nothing recorded since the warrant was received.</p>
      ) : (
        <ol className={styles.list}>
          {lines.map((l) => (
            <li key={l.key} className={l.withdrawn ? styles.withdrawn : undefined}>
              {l.node}
            </li>
          ))}
        </ol>
      )}
    </Card>
  );
}

function Withdrawn({ w, names }: { w: Schemas['WarrantWithdrawalDto'] | null; names: Names }) {
  if (!w) return null;
  return (
    <span className={styles.muted}>
      {' '}
      · withdrawn by {userText(names, w.byUserId)}: {w.reason}
    </span>
  );
}
