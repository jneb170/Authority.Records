// What a field contact says, read only (roadmap 1.17, PR 8a): the contact, its vehicles, each person by themselves (D9),
// what the officer did, the stop's data in the state's words, and who recorded and reviewed it. What is withheld from the
// reader says so in its place.
import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { yesNo, yesNoText } from '../../components/ChoiceField';
import { vehicleWithheldHint } from '../../components/PseudonymNote';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { describeOfficer } from '../incidents/officers';
import type { FieldContact, FieldContactOptions, StopAnswers, StopDataOptions } from './api';
import { noVehicleWords, vehicleLabel } from './fieldContactForm';
import { kindLabel, personText, roleLabel } from './labels';
import { stopLabels } from './stopData';
import styles from './field-contacts.module.css';

export interface Clock {
  timeZoneId: string;
  timeDisplayFormat: string;
}
export const when = (at: string, clock: Clock) =>
  formatInstant(utcInstant(at), clock.timeZoneId, clock.timeDisplayFormat);

export function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <dd>{children}</dd>
    </div>
  );
}

const None = ({ children }: { children: ReactNode }) => <span className={styles.muted}>{children}</span>;
const Withheld = () => <span className={styles.muted}>Shown in part: it names someone who is not shown to you.</span>;

function Text({ title, value }: { title: string; value: string | null | undefined }) {
  return (
    <>
      <h3 className={styles.subTitle}>{title}</h3>
      {value ? <p className={styles.prose}>{value}</p> : <None>Not given</None>}
    </>
  );
}

export function ContactFacts({
  contact: c,
  options,
  clock,
}: {
  contact: FieldContact;
  options: FieldContactOptions;
  clock: Clock;
}) {
  // The times on the contact's own clock, whatever the agency's zone is now.
  const own = { ...clock, timeZoneId: c.timeZoneId };
  const stopReason = options.stopData?.reasons.find((r) => r.code === c.stopData?.answers.reason)?.label;
  return (
    <section className={styles.card} aria-labelledby="contact-facts">
      <h2 id="contact-facts" className={styles.cardTitle}>
        The contact
      </h2>
      <dl className={styles.facts}>
        <Fact label="Kind">{kindLabel(c.kind)}</Fact>
        <Fact label="Reason">{stopReason ?? c.reason ?? <None>Not given</None>}</Fact>
        <Fact label="Began">{when(c.contactedAt, own)}</Fact>
        <Fact label="Ended">{c.endedAt ? when(c.endedAt, own) : <None>Not given</None>}</Fact>
        <Fact label="Location">
          {c.locationHidden ? <None>Not shown to you</None> : (c.place ?? <None>None chosen</None>)}
        </Fact>
        {c.locationDetail && <Fact label="Where exactly">{c.locationDetail}</Fact>}
        <Fact label="Officers">
          {c.officers.length === 0 ? (
            <None>Not named</None>
          ) : (
            c.officers.map((o) => `${describeOfficer(o)}${o.role === 'Reporting' ? ', reporting' : ''}`).join('; ')
          )}
        </Fact>
      </dl>
      <Text
        title="Legal basis"
        value={
          c.legalBasis ||
          // Mirrors the submit rule (A5): the citation a stop is linked to states its basis.
          (c.kind === 'MotorVehicleStop' && c.links.some((l) => l.recordType === 'Citation')
            ? 'Stated by the linked citation.'
            : null)
        }
      />
      <Text title="Narrative" value={c.narrative} />
      {c.textWithheld && (
        <p className={styles.muted}>Shown in part: the words here name someone who is not shown to you.</p>
      )}
    </section>
  );
}

export function ContactVehicles({ contact, mayOpen }: { contact: FieldContact; mayOpen: boolean }) {
  if (contact.vehicles.length === 0) return null;
  return (
    <section className={styles.card} aria-labelledby="contact-vehicles">
      <h2 id="contact-vehicles" className={styles.cardTitle}>
        {contact.vehicles.length === 1 ? 'Vehicle' : 'Vehicles'}
      </h2>
      <ul className={styles.list}>
        {contact.vehicles.map((v, i) => {
          const label = vehicleLabel(v);
          // A vehicle known by its plate or description only is told by those: the section's title says it is one.
          const said = label !== noVehicleWords || (!v.plateNumber && !v.description);
          return (
            <li key={v.lineId}>
              {contact.vehicles.length > 1 && `${i + 1}. `}
              {v.vehicleId && mayOpen ? (
                <Link className="standaloneLink" to="/vehicles/$vehicleId" params={{ vehicleId: v.vehicleId }}>
                  {label}
                </Link>
              ) : (
                said && label
              )}
              {v.plateNumber && (
                <>
                  {said && ' · '}
                  <span className={styles.mono}>{[v.plateNumber, v.plateStateCode].filter(Boolean).join(' ')}</span>
                </>
              )}
              {v.vehicleWithheld && <p className={styles.note}>{vehicleWithheldHint}</p>}
              {v.description && <p className={styles.prose}>{v.description}</p>}
              {v.descriptionWithheld && <Withheld />}
            </li>
          );
        })}
      </ul>
    </section>
  );
}

export function ContactPeople({
  contact,
  options,
  mayOpen,
}: {
  contact: FieldContact;
  options: FieldContactOptions;
  mayOpen: boolean;
}) {
  return (
    <section className={styles.card} aria-labelledby="contact-people">
      <h2 id="contact-people" className={styles.cardTitle}>
        People
      </h2>
      {contact.persons.length === 0 && <p className={styles.note}>Nobody was spoken to or identified.</p>}
      {contact.persons.map((p) => {
        const age =
          p.age != null
            ? String(p.age)
            : p.estimatedAgeLow != null || p.estimatedAgeHigh != null
              ? `About ${[p.estimatedAgeLow, p.estimatedAgeHigh].filter((a) => a != null).join(' to ')}`
              : undefined;
        return (
          <div key={p.lineId} className={styles.entry} role="group" aria-label={personText(p)}>
            <h3 className={styles.personName}>
              {p.nameId && mayOpen && !p.nameWithheld ? (
                <Link className="standaloneLink" to="/names/$nameId" params={{ nameId: p.nameId }}>
                  {personText(p)}
                </Link>
              ) : (
                personText(p)
              )}
            </h3>
            <dl className={styles.facts}>
              <Fact label="Part">{roleLabel(options, p.role)}</Fact>
              {p.vehicleNumber != null && contact.vehicles.length > 1 && (
                <Fact label="Vehicle">Vehicle {p.vehicleNumber}</Fact>
              )}
              {age && <Fact label="Age then">{age}</Fact>}
              {p.snapshot?.sex && <Fact label="Sex">{p.snapshot.sex}</Fact>}
              {p.snapshot?.race && <Fact label="Race">{p.snapshot.race}</Fact>}
            </dl>
            {p.descriptionAtTime && <p className={styles.prose}>{p.descriptionAtTime}</p>}
            {p.descriptionWithheld && <Withheld />}
          </div>
        );
      })}
    </section>
  );
}

export function ContactActionsTaken({ contact }: { contact: FieldContact }) {
  if (contact.actions.length === 0) return null;
  return (
    <section className={styles.card} aria-labelledby="contact-actions-taken">
      <h2 id="contact-actions-taken" className={styles.cardTitle}>
        Actions taken
      </h2>
      <ul className={styles.list}>
        {contact.actions.map((a) => (
          <li key={a.actionId}>
            <strong>{a.label}</strong>
            {a.basis && <p className={styles.prose}>Basis: {a.basis}</p>}
            {a.basisWithheld && (
              <p>
                <Withheld />
              </p>
            )}
          </li>
        ))}
      </ul>
    </section>
  );
}

/** The answers in the state's words, only those that were asked; a code its set no longer has shows as it is. */
export function StopDataFacts({
  answers: a,
  offenseCharge,
  textWithheld = false,
  options,
}: {
  answers: StopAnswers;
  offenseCharge?: string | null | undefined;
  textWithheld?: boolean | undefined;
  options: StopDataOptions;
}) {
  const word = (codes: readonly { code: string; label: string }[], code: string | null | undefined) =>
    code ? (codes.find((c) => c.code === code)?.label ?? code) : undefined;
  const yes = (v: boolean | null | undefined) => yesNo.find((o) => o.id === yesNoText(v))?.label;
  const arrest = options.results.find((r) => r.code === a.result)?.includesArrest ?? false;
  const rows: [string, string | undefined, boolean][] = [
    [stopLabels.reason, word(options.reasons, a.reason), true],
    [stopLabels.placeKind, word(options.placeKinds, a.placeKind), true],
    [stopLabels.raceOrEthnicityKnownBefore, yes(a.raceOrEthnicityKnownBefore), true],
    [stopLabels.raceOrEthnicity, word(options.racesOrEthnicities, a.raceOrEthnicity), true],
    [stopLabels.raceOrEthnicitySource, word(options.raceOrEthnicitySources, a.raceOrEthnicitySource), true],
    [stopLabels.gender, word(options.genders, a.gender), true],
    [stopLabels.searched, yes(a.searched), true],
    [stopLabels.searchReason, word(options.searchReasons, a.searchReason), a.searched === true],
    [stopLabels.searchConsented, yes(a.searchConsented), a.searched === true],
    [stopLabels.contrabandFound, yes(a.contrabandFound), a.searched === true],
    [stopLabels.contrabandKind, word(options.contrabandKinds, a.contrabandKind), a.contrabandFound === true],
    [stopLabels.contrabandDescription, a.contrabandDescription ?? undefined, Boolean(a.contrabandDescription)],
    [stopLabels.contrabandLedToArrest, yes(a.contrabandLedToArrest), a.contrabandFound === true],
    [stopLabels.result, word(options.results, a.result), true],
    [stopLabels.arrestBasis, word(options.arrestBases, a.arrestBasis), arrest],
    // Blank where an arrest linked to the stop answers it with its charges.
    [
      stopLabels.offenseChargeId,
      a.offenseText ?? offenseCharge ?? undefined,
      Boolean(a.offenseText) || Boolean(offenseCharge),
    ],
    [stopLabels.forceUsed, yes(a.forceUsed), true],
    [stopLabels.injuryTo, word(options.injuries, a.injuryTo), a.forceUsed === true],
  ];
  return (
    <>
      <dl className={styles.facts}>
        {rows
          .filter(([, , shown]) => shown)
          .map(([label, value]) => (
            <Fact key={label} label={label}>
              {value ?? <None>Not answered</None>}
            </Fact>
          ))}
      </dl>
      {textWithheld && <Withheld />}
    </>
  );
}

export function StopDataCard({ contact, options }: { contact: FieldContact; options: StopDataOptions | null }) {
  if (contact.kind !== 'MotorVehicleStop' || !options) return null;
  return (
    <section className={styles.card} aria-labelledby="contact-stop-data">
      <h2 id="contact-stop-data" className={styles.cardTitle}>
        Stop data
      </h2>
      {contact.stopData ? (
        <StopDataFacts
          answers={contact.stopData.answers}
          offenseCharge={contact.stopData.offenseCharge}
          textWithheld={contact.stopData.textWithheld}
          options={options}
        />
      ) : (
        <p className={styles.note}>No question about this stop is answered yet.</p>
      )}
    </section>
  );
}

export function ContactRecord({ contact: c, clock }: { contact: FieldContact; clock: Clock }) {
  const by = (who: string | null | undefined) => (who ? ` by ${who}` : '');
  return (
    <section className={styles.card} aria-labelledby="contact-record">
      <h2 id="contact-record" className={styles.cardTitle}>
        Record
      </h2>
      <ul className={styles.list}>
        <li>
          Entered {when(c.createdAtUtc, clock)}
          {by(c.createdBy)}
        </li>
        {c.submittedAtUtc && (
          <li>
            Submitted {when(c.submittedAtUtc, clock)}
            {by(c.submittedBy)}
          </li>
        )}
        {c.reviewedAtUtc && (
          <li>
            Reviewed {when(c.reviewedAtUtc, clock)}
            {by(c.reviewedBy)}
          </li>
        )}
        {c.isDeleted && c.deletedAtUtc && (
          <li>
            Deleted {when(c.deletedAtUtc, clock)}
            {by(c.deletedBy)}
            {c.deleteReason && `: ${c.deleteReason}`}
          </li>
        )}
      </ul>
    </section>
  );
}
