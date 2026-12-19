// The officers of record on an incident (post-MVP item 1): who answers for the report and who assisted. Read mode lists
// them; edit mode stages a change the save sends whole, as the charges are staged.
import { useQuery } from '@tanstack/react-query';
import { useId, useState } from 'react';
import { Button } from '../../components/Button';
import { SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { officerChoicesQuery } from './api';
import styles from './incidents.module.css';
import {
  addAssisting,
  assistingOf,
  describeOfficer,
  maxAssisting,
  officerLimits,
  removeAssisting,
  reportingOf,
  setReporting,
  type StagedOfficer,
} from './officers';

export interface OfficersSectionProps {
  /** The officers as staged on screen, or as the report keeps them. */
  officers: readonly StagedOfficer[];
  editing: boolean;
  /** The signed-in user, who may always name themselves (a demo visitor is not in the agency's list). */
  me: { userId: string; name: string };
  onChange: (next: StagedOfficer[]) => void;
}

export function OfficersSection({ officers, editing, me, onChange }: OfficersSectionProps) {
  const reporting = reportingOf(officers);
  const assisting = assistingOf(officers);
  return (
    <section className={styles.card} aria-labelledby="sec-officers">
      <h2 id="sec-officers" className={styles.cardTitle}>
        Officers
      </h2>
      {editing ? (
        <OfficersEditor officers={officers} me={me} onChange={onChange} />
      ) : (
        <dl className={styles.facts}>
          <dt>Reporting officer</dt>
          <dd>{reporting ? describeOfficer(reporting) : <span className={styles.muted}>Not named</span>}</dd>
          <dt>Assisting officers</dt>
          <dd>
            {assisting.length === 0 ? (
              <span className={styles.muted}>None</span>
            ) : (
              assisting.map((o) => describeOfficer(o)).join('; ')
            )}
          </dd>
        </dl>
      )}
    </section>
  );
}

function OfficersEditor({ officers, me, onChange }: Omit<OfficersSectionProps, 'editing'>) {
  const id = useId();
  const choices = useQuery(officerChoicesQuery());
  const reporting = reportingOf(officers);
  const assisting = assistingOf(officers);
  const [other, setOther] = useState({ name: '', agency: '', badge: '' });
  const [otherError, setOtherError] = useState<string>();

  const list = choices.data ?? [];
  const named = new Set(officers.map((o) => o.userId).filter(Boolean));
  // Who may report: those the server says may, plus whoever the report names now and the user themselves.
  const reportingOptions = [
    ...(reporting?.userId ? [{ id: reporting.userId, label: describeOfficer(reporting) }] : []),
    ...(reporting?.userId === me.userId || list.some((c) => c.userId === me.userId)
      ? []
      : [{ id: me.userId, label: `${me.name} (you)` }]),
    ...list
      .filter((c) => c.canReport && c.userId !== reporting?.userId)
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

  const pick = (userId: string) => {
    if (userId === me.userId)
      return { userId, name: me.name, badgeNumber: list.find((c) => c.userId === userId)?.badgeNumber };
    const c = list.find((x) => x.userId === userId);
    return c ? { userId, name: c.name, badgeNumber: c.badgeNumber } : undefined;
  };

  const addOther = () => {
    const name = other.name.trim();
    const agency = other.agency.trim();
    if (!name || !agency) {
      setOtherError('Give the officer’s name and their agency.');
      return;
    }
    setOtherError(undefined);
    onChange(
      addAssisting(officers, { userId: null, name, otherAgency: agency, badgeNumber: other.badge.trim() || null }),
    );
    setOther({ name: '', agency: '', badge: '' });
  };

  return (
    <div className={styles.column}>
      {choices.error && <ProblemMessage error={choices.error} action="Could not load the agency’s officers" />}
      <SelectField
        id={`${id}-reporting`}
        label="Reporting officer"
        description="Answers for the report and works on it as its writer does. Defaults to whoever created it."
        options={reportingOptions}
        selectedKey={reporting?.userId ?? ''}
        placeholder="Choose the reporting officer"
        onSelectionChange={(key) => {
          const chosen = key === reporting?.userId ? undefined : pick(key);
          if (chosen) onChange(setReporting(officers, chosen));
        }}
      />
      <div>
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
          <p className={styles.muted}>A report lists at most {maxAssisting} assisting officers.</p>
        ) : (
          <>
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
            <fieldset className={styles.column}>
              <legend className={styles.subTitle}>Or an officer of another agency</legend>
              <div className={styles.grid2}>
                <TextField
                  label="Name"
                  value={other.name}
                  onChange={(v) => setOther((o) => ({ ...o, name: v }))}
                  maxLength={officerLimits.name}
                  autoCapitalize="words"
                  spellCheck={false}
                  error={otherError && !other.name.trim() ? otherError : undefined}
                />
                <TextField
                  label="Agency"
                  value={other.agency}
                  onChange={(v) => setOther((o) => ({ ...o, agency: v }))}
                  maxLength={officerLimits.agency}
                  autoCapitalize="words"
                  error={otherError && !other.agency.trim() ? otherError : undefined}
                />
                <TextField
                  label="Badge or ID number"
                  value={other.badge}
                  onChange={(v) => setOther((o) => ({ ...o, badge: v }))}
                  maxLength={officerLimits.badge}
                  autoCapitalize="characters"
                  spellCheck={false}
                />
              </div>
              <div className={styles.formActions}>
                <Button onPress={addOther}>Add officer of another agency</Button>
              </div>
            </fieldset>
          </>
        )}
      </div>
    </div>
  );
}
