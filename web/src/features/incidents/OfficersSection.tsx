// The officers of record (post-MVP item 1): who answers for a report or an arrest, who took the arrestee in, and who
// assisted. Read mode lists them; edit mode stages a change the save sends whole, as the charges are staged. The incident,
// arrest and field contact screens share it (`parts`).
import { useQuery } from '@tanstack/react-query';
import { useId, useState } from 'react';
import { Button } from '../../components/Button';
import { SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { officerChoicesQuery } from './api';
import styles from './incidents.module.css';
import {
  addAssisting,
  answeringOf,
  assistingOf,
  describeOfficer,
  incidentOfficerParts,
  isNamed,
  maxAssisting,
  officerLimits,
  removeAssisting,
  setAnswering,
  setTransporting,
  transportingOf,
  type OfficerParts,
  type StagedOfficer,
} from './officers';
import { Dd } from '../../components/Value';

export interface OfficersSectionProps {
  /** The officers as staged on screen, or as the report keeps them. */
  officers: readonly StagedOfficer[];
  editing: boolean;
  /** The signed-in user, who may always name themselves (a demo visitor is not in the agency's list). */
  me: { userId: string; name: string };
  onChange: (next: StagedOfficer[]) => void;
  /** What the record calls its officers: a report's (the default), an arrest's or a field contact's. */
  parts?: OfficerParts;
}

/** An officer of another agency, typed and not added yet. */
export interface OtherOfficer {
  name: string;
  agency: string;
  badge: string;
}
export const noOtherOfficer: OtherOfficer = { name: '', agency: '', badge: '' };
/** What was typed of them, in the order it is asked. */
export const describeTypedOfficer = (o: OtherOfficer) =>
  [o.name, o.agency, o.badge]
    .map((part) => part.trim())
    .filter(Boolean)
    .join(', ');
export const isTypedOfficer = (o: OtherOfficer) => Boolean(o.name.trim() || o.agency.trim() || o.badge.trim());

export function OfficersSection({
  officers,
  editing,
  me,
  onChange,
  parts = incidentOfficerParts,
}: OfficersSectionProps) {
  return (
    <section className={styles.card} aria-labelledby="sec-officers">
      <h2 id="sec-officers" tabIndex={-1} className={`${styles.cardTitle} ${styles.anchorTarget}`}>
        Officers
      </h2>
      {editing ? (
        <OfficersEditor officers={officers} me={me} onChange={onChange} parts={parts} />
      ) : (
        <OfficersList officers={officers} parts={parts} />
      )}
    </section>
  );
}

/** The officers as text. */
export function OfficersList({
  officers,
  parts = incidentOfficerParts,
}: Pick<OfficersSectionProps, 'officers' | 'parts'>) {
  const answering = answeringOf(officers);
  const transporting = transportingOf(officers);
  const assisting = assistingOf(officers);
  return (
    <dl className={styles.facts}>
      <dt data-edit="officer-answering">{parts.answeringLabel}</dt>
      <Dd data-edit="officer-answering">
        {answering ? describeOfficer(answering) : <span className={styles.muted}>Not named</span>}
      </Dd>
      {parts.transporting && (
        <>
          <dt data-edit="officer-transporting">Transporting officer</dt>
          <Dd data-edit="officer-transporting">
            {transporting ? describeOfficer(transporting) : <span className={styles.muted}>None</span>}
          </Dd>
        </>
      )}
      <dt data-edit="officer-assisting">Assisting officers</dt>
      <Dd data-edit="officer-assisting">
        {assisting.length === 0 ? (
          <span className={styles.muted}>None</span>
        ) : (
          assisting.map((o) => describeOfficer(o)).join('; ')
        )}
      </Dd>
    </dl>
  );
}

export function OfficersEditor({
  officers,
  me,
  onChange,
  parts = incidentOfficerParts,
  typed,
  onTyped,
}: Omit<OfficersSectionProps, 'editing'> & {
  /** The officer of another agency as typed so far, where the screen keeps it (it must outlive these fields). */
  typed?: OtherOfficer;
  onTyped?: (typed: OtherOfficer) => void;
}) {
  const id = useId();
  const choices = useQuery(officerChoicesQuery(parts.record));
  const reporting = answeringOf(officers);
  const transporting = transportingOf(officers);
  const assisting = assistingOf(officers);
  const [ownTyped, setOwnTyped] = useState(noOtherOfficer);
  const other = typed ?? ownTyped;
  const setOther = onTyped ?? setOwnTyped;
  const [otherError, setOtherError] = useState<string>();
  const [repeated, setRepeated] = useState<string>();
  const editOther = (patch: Partial<OtherOfficer>) => {
    setRepeated(undefined);
    setOther({ ...other, ...patch });
  };

  const list = choices.data ?? [];
  const named = new Set(officers.map((o) => o.userId).filter(Boolean));
  // Who may answer for the record: those the server says may, plus whoever it names now and the user themselves.
  const reportingOptions = [
    ...(reporting?.userId ? [{ id: reporting.userId, label: describeOfficer(reporting) }] : []),
    ...(reporting?.userId === me.userId || list.some((c) => c.userId === me.userId)
      ? []
      : [{ id: me.userId, label: `${me.name} (you)` }]),
    ...list
      .filter((c) => c.canReport && c.userId !== reporting?.userId)
      .map((c) => ({ id: c.userId, label: describeOfficer({ name: c.name, badgeNumber: c.badgeNumber }) })),
  ];
  // Anyone in the agency may drive the arrestee in, the arresting officer too; naming an assisting officer moves them.
  const transportingOptions = [
    ...(transporting?.userId === me.userId || list.some((c) => c.userId === me.userId)
      ? []
      : [{ id: me.userId, label: `${me.name} (you)` }]),
    ...list
      .filter((c) => c.userId !== transporting?.userId)
      .map((c) => ({ id: c.userId, label: describeOfficer({ name: c.name, badgeNumber: c.badgeNumber }) })),
  ];
  const assistingOptions = [
    ...(named.has(me.userId) || list.some((c) => c.userId === me.userId)
      ? []
      : [{ id: me.userId, label: `${me.name} (you)` }]),
    ...list
      .filter((c) => !named.has(c.userId))
      .map((c) => ({ id: c.userId, label: describeOfficer({ name: c.name, badgeNumber: c.badgeNumber }) })),
  ];
  const full = assisting.length >= maxAssisting;
  // One typed before the list was full stays in view: it is added in another's place, or cleared. Its fields stay until
  // they are left, so that clearing the last letter takes none from under whoever is typing.
  const [inOther, setInOther] = useState(false);
  const offersOther = !full || Boolean(parts.transporting) || isTypedOfficer(other) || inOther;

  const pick = (userId: string) => {
    if (userId === me.userId)
      return { userId, name: me.name, badgeNumber: list.find((c) => c.userId === userId)?.badgeNumber };
    const c = list.find((x) => x.userId === userId);
    return c ? { userId, name: c.name, badgeNumber: c.badgeNumber } : undefined;
  };

  const addOther = (as: 'assisting' | 'transporting') => {
    const name = other.name.trim();
    const agency = other.agency.trim();
    if (!name || !agency) {
      setOtherError('Give the officer’s name and their agency.');
      return;
    }
    const named = { userId: null, name, otherAgency: agency, badgeNumber: other.badge.trim() || null };
    // The transporting officer moves over from assisting; an assisting officer named already would be refused.
    if (as === 'assisting' && isNamed(officers, named)) {
      setOtherError(undefined);
      setRepeated(`${name} of ${agency} is already named on this ${parts.noun}.`);
      return;
    }
    setOtherError(undefined);
    setRepeated(undefined);
    onChange(as === 'transporting' ? setTransporting(officers, named) : addAssisting(officers, named));
    setOther(noOtherOfficer);
    setInOther(false);
  };

  return (
    <div className={styles.column}>
      {choices.error && <ProblemMessage error={choices.error} action="Could not load the agency’s officers" />}
      {parts.answeringFixed ? (
        <dl className={styles.facts}>
          <dt>{parts.answeringLabel}</dt>
          <Dd>{reporting ? describeOfficer(reporting) : <span className={styles.muted}>Not named</span>}</Dd>
        </dl>
      ) : (
        <SelectField
          id={`${id}-reporting`}
          label={parts.answeringLabel}
          help={parts.answeringHelp}
          options={reportingOptions}
          selectedKey={reporting?.userId ?? ''}
          placeholder={`Choose the ${parts.answeringLabel.toLowerCase()}`}
          onSelectionChange={(key) => {
            const chosen = key === reporting?.userId ? undefined : pick(key);
            if (chosen) onChange(setAnswering(officers, chosen, parts.answering));
          }}
        />
      )}
      {parts.transporting && (
        <div data-field="officer-transporting">
          <h3 className={styles.subTitle} id={`${id}-transporting-heading`}>
            Transporting officer
          </h3>
          {transporting ? (
            <ul className={styles.offenseList} aria-labelledby={`${id}-transporting-heading`}>
              <li>
                <div className={styles.grow}>
                  <p className={styles.offenseName}>{describeOfficer(transporting)}</p>
                </div>
                <Button
                  variant="quiet"
                  aria-label={`Take ${transporting.name} off as transporting officer`}
                  onPress={() => onChange(setTransporting(officers, null))}
                >
                  Take {transporting.name} off
                </Button>
              </li>
            </ul>
          ) : (
            <p className={styles.muted}>None named.</p>
          )}
          <SelectField
            id={`${id}-transporting`}
            label="Name the transporting officer from the agency"
            help="Who took the arrestee in. The arresting officer may be named here too."
            options={transportingOptions}
            selectedKey=""
            placeholder="Choose an officer"
            onSelectionChange={(key) => {
              const chosen = pick(key);
              if (chosen) onChange(setTransporting(officers, chosen));
            }}
          />
        </div>
      )}
      <div data-field="officer-assisting">
        <h3 className={styles.subTitle} id={`${id}-assisting-heading`}>
          Assisting officers
        </h3>
        {assisting.length === 0 ? (
          <p className={styles.muted}>None named.</p>
        ) : (
          <ul className={styles.offenseList} aria-labelledby={`${id}-assisting-heading`}>
            {assisting.map((o, i) => (
              <li key={o.userId ?? `${o.name}|${o.otherAgency}|${i}`}>
                <div className={styles.grow}>
                  <p className={styles.offenseName}>{describeOfficer(o)}</p>
                </div>
                <Button variant="quiet" onPress={() => onChange(removeAssisting(officers, i))}>
                  Take {o.name} off
                </Button>
              </li>
            ))}
          </ul>
        )}
        {full ? (
          <p className={styles.muted}>
            {parts.noun === 'arrest' ? 'An' : 'A'} {parts.noun} lists at most {maxAssisting} assisting officers.
          </p>
        ) : (
          <SelectField
            id={`${id}-assisting`}
            label="Add an assisting officer from the agency"
            options={assistingOptions}
            selectedKey=""
            placeholder="Choose an officer"
            onSelectionChange={(key) => {
              const chosen = pick(key);
              if (chosen) onChange(addAssisting(officers, chosen));
            }}
          />
        )}
        {offersOther && (
          // It only notes whether the focus is in it: the fields inside are what is worked.
          // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions
          <fieldset
            className={styles.column}
            onFocus={() => setInOther(true)}
            // With no next element the window may only have lost the focus: the field still has it then.
            onBlur={(e) => setInOther(e.currentTarget.contains(e.relatedTarget ?? document.activeElement))}
          >
            <legend className={styles.subTitle}>
              {parts.transporting ? 'An officer of another agency' : 'Or an officer of another agency'}
            </legend>
            <div className={styles.grid2}>
              <TextField
                label="Name"
                value={other.name}
                onChange={(v) => editOther({ name: v })}
                maxLength={officerLimits.name}
                autoCapitalize="words"
                spellCheck={false}
                error={otherError && !other.name.trim() ? otherError : repeated}
              />
              <TextField
                label="Agency"
                value={other.agency}
                onChange={(v) => editOther({ agency: v })}
                maxLength={officerLimits.agency}
                autoCapitalize="words"
                error={otherError && !other.agency.trim() ? otherError : undefined}
              />
              <TextField
                label="Badge or ID number"
                value={other.badge}
                onChange={(v) => editOther({ badge: v })}
                maxLength={officerLimits.badge}
                autoCapitalize="characters"
                spellCheck={false}
              />
            </div>
            <div className={styles.formActions}>
              {parts.transporting ? (
                <>
                  {!full && <Button onPress={() => addOther('assisting')}>Add as assisting officer</Button>}
                  <Button onPress={() => addOther('transporting')}>Name as transporting officer</Button>
                </>
              ) : (
                !full && <Button onPress={() => addOther('assisting')}>Add officer of another agency</Button>
              )}
            </div>
          </fieldset>
        )}
      </div>
    </div>
  );
}
