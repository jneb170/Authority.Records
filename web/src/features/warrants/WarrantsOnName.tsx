// The agency's warrants on a person where an officer meets them (Documents/specs/1.16-warrants.md, D29, PR 6): the
// first section of the React name profile (web/src/features/names/profileSections.tsx), and the pieces the arrest form's
// warning shares (ArrestWarrants.tsx). Shown only to a user who may read both warrants and names, as the server asks:
// anyone else sees nothing, and nothing is asked, never "none" (spec, "Visibility"). The server writes each warrant's
// status sentence (the "do not act" flags among them) and decides what is restricted (D21); this only shows it.
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { AlertTriangle } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { ProblemMessage } from '../../components/ProblemMessage';
import { warrantsOnNameQuery, type WarrantOnName } from './api';
import { bondText, cautionText, levelLabel } from './labels';
import { WarrantStatusBadge } from './WarrantBadges';
import styles from './warrants.module.css';
import { Dd, StandIn } from '../../components/Value';

/**
 * What every surface says when no active warrant is shown (D21): the same sentence whatever is hidden, so it never
 * tells a reader that a sealed warrant exists. The state's system is named generically, as the screens' words are (the
 * server's sentences name TCIC through the state profile).
 */
export const noWarrantShown =
  "No warrant shown from this agency's file. Confirm in your state's system and NCIC before release.";

/**
 * Said with every failed read of a person's warrants, whatever the error: ProblemMessage titles a known code (a server
 * error, a refusal) in its own words, so the warrant and what to do are said beside it, and a failed read is never
 * taken for none.
 */
export const checkFailed =
  "The warrant check did not complete: confirm in your state's system and NCIC before release.";

/** Whether this user may see a person's warrants: the name section needs warrant.read and name.read (D29). */
export function useCanSeeWarrantsOnName() {
  const user = useCurrentUser();
  return hasPermission(user, Permissions.warrantRead) && hasPermission(user, Permissions.nameRead);
}

/** The warrants on a person, asked only of a user who may see them and only once there is a person. */
export function useWarrantsOnName(nameId: string | null | undefined) {
  const canSee = useCanSeeWarrantsOnName();
  const query = useQuery({ ...warrantsOnNameQuery(nameId ?? ''), enabled: canSee && Boolean(nameId) });
  return { canSee, ...query };
}

/**
 * The active warrants to show: a restricted notice once (D21: it says only that one is on file, and the name list's
 * marker gives no count of them either; the server sends one at most), then the others in the server's order.
 */
export function activeToShow(warrants: readonly WarrantOnName[] | undefined): WarrantOnName[] {
  const active = (warrants ?? []).filter((w) => w.isActive);
  const notice = active.find((w) => w.restricted);
  return [...(notice ? [notice] : []), ...active.filter((w) => !w.restricted)];
}

/**
 * The name profile's section: the active warrants first, each in the alert style; the closed ones folded. On a record
 * merged away it asks nothing: a merge moves the warrants to the surviving name (D27), so this record would read as
 * having none, and the section sends the reader there instead.
 */
export function WarrantsOnName({
  nameId,
  merged = false,
  mergedIntoNameId,
}: {
  nameId: string;
  merged?: boolean | undefined;
  mergedIntoNameId?: string | null | undefined;
}) {
  const { canSee, data, error } = useWarrantsOnName(merged ? undefined : nameId);
  if (!canSee) return null;
  if (merged)
    return (
      <section className={styles.card} aria-labelledby="name-warrants">
        <h2 id="name-warrants" tabIndex={-1} className={styles.cardTitle}>
          Warrants
        </h2>
        <p className={styles.empty}>
          This record was merged away, and its warrants moved with the person.{' '}
          {mergedIntoNameId ? (
            <Link to="/names/$nameId" params={{ nameId: mergedIntoNameId }}>
              Open the name it was merged into to see them.
            </Link>
          ) : (
            'Open the name it was merged into to see them.'
          )}
        </p>
      </section>
    );
  const active = activeToShow(data);
  const closed = data?.filter((w) => !w.isActive) ?? [];

  return (
    <section className={styles.card} aria-labelledby="name-warrants">
      <h2 id="name-warrants" tabIndex={-1} className={styles.cardTitle}>
        Warrants
      </h2>
      {error ? (
        // Never taken for none: an officer must not release a person because the list failed to load.
        <ProblemMessage
          error={error}
          action="Could not load the warrants on this person"
          actions={<strong>{checkFailed}</strong>}
        />
      ) : !data ? (
        <p className={styles.muted}>Loading the warrants…</p>
      ) : (
        <>
          {active.length === 0 ? (
            <p className={styles.empty}>{noWarrantShown}</p>
          ) : (
            <ActiveWarrantList warrants={active} />
          )}
          {closed.length > 0 && <ClosedWarrants warrants={closed} />}
        </>
      )}
    </section>
  );
}

/** The active warrants (and the restricted notice), as the server orders them: the notice first, then newest received. */
export function ActiveWarrantList({ warrants }: { warrants: readonly WarrantOnName[] }) {
  return (
    <ul className={styles.onNameList}>
      {warrants.map((w, i) => (
        // A restricted notice has no id (D21): its place in the server's order is its key.
        <li key={w.id ?? `restricted-${i}`}>
          <ActiveWarrant warrant={w} />
        </li>
      ))}
    </ul>
  );
}

/**
 * One active warrant in the alert style: the cautions first (D12), then the server's status sentence, then the facts an
 * officer acts on. A restricted notice is its sentence alone: no number, type, court, charge, date or link (D21). A sealed
 * warrant reaches only a reader who may see sealed ones (warrant.confidential), and its heading says it is sealed.
 */
export function ActiveWarrant({ warrant: w }: { warrant: WarrantOnName }) {
  if (w.restricted)
    return (
      <div className={styles.onNameAlert}>
        <h3 className={styles.onNameTitle}>
          <AlertTriangle aria-hidden="true" className={styles.titleIcon} />
          Restricted warrant on file
        </h3>
        <p className={styles.onNameSentence}>{w.statusSentence}</p>
      </div>
    );

  return (
    <div className={styles.onNameAlert}>
      <h3 className={styles.onNameTitle}>
        <AlertTriangle aria-hidden="true" className={styles.titleIcon} />
        {w.isSealed ? 'Active warrant (sealed)' : 'Active warrant'}
      </h3>
      {w.cautions.length > 0 && (
        <p className={styles.onNameCautions}>
          <strong>Caution:</strong> {w.cautions.map(cautionText).join('; ')}
        </p>
      )}
      <p className={styles.onNameSentence}>{w.statusSentence}</p>
      <dl className={styles.onNameFacts}>
        <div>
          <dt>Warrant</dt>
          <Dd>
            {w.id ? (
              <Link to="/warrants/$warrantId" params={{ warrantId: w.id }}>
                Warrant #{w.recordNumber}
              </Link>
            ) : (
              `Warrant #${w.recordNumber}`
            )}
            {w.typeLabel && `, ${w.typeLabel}`}
            {w.level && ` (${levelLabel(w.level).toLowerCase()})`}
          </Dd>
        </div>
        {w.offenses.length > 0 && (
          <div>
            <dt>{w.offenses.length === 1 ? 'Offense' : 'Offenses'}</dt>
            <Dd>{w.offenses.join('; ')}</Dd>
          </div>
        )}
        <div>
          <dt>Bond</dt>
          <Dd>
            {bondText(w.bond) || <StandIn>Not stated on the warrant</StandIn>}
            {w.bond?.note && ` (${w.bond.note})`}
          </Dd>
        </div>
        {w.extraditionDescription && (
          <div>
            <dt>Extradition</dt>
            <Dd>{w.extraditionDescription}</Dd>
          </div>
        )}
        {(w.issuingCourtName || w.issuedOn) && (
          <div>
            <dt>Issued</dt>
            <Dd>
              {[w.issuedOn, w.issuingCourtName].filter(Boolean).join(', ')}
              {w.warrantNumber && <span className={styles.mono}> · warrant # {w.warrantNumber}</span>}
            </Dd>
          </div>
        )}
      </dl>
    </div>
  );
}

/**
 * The closed warrants, folded: each a link, its status and the server's sentence (a late recall or a clear pending), and
 * "Sealed" on a sealed one, which only a reader of sealed warrants is sent.
 */
function ClosedWarrants({ warrants }: { warrants: readonly WarrantOnName[] }) {
  return (
    <details className={styles.folded}>
      <summary>
        {warrants.length} closed {warrants.length === 1 ? 'warrant' : 'warrants'}
      </summary>
      <ul className={styles.list}>
        {warrants.map((w, i) => (
          <li key={w.id ?? `closed-${i}`}>
            <p className={styles.order}>
              {w.id ? (
                <Link to="/warrants/$warrantId" params={{ warrantId: w.id }}>
                  Warrant #{w.recordNumber}
                </Link>
              ) : (
                <span>Warrant #{w.recordNumber}</span>
              )}
              {w.typeLabel && <span>{w.typeLabel}</span>}
              {w.isSealed && <span>Sealed</span>}
              <WarrantStatusBadge status={w.status} />
            </p>
            <p className={styles.muted}>{w.statusSentence}</p>
          </li>
        ))}
      </ul>
    </details>
  );
}
