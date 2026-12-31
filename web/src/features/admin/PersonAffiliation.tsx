// Whether a person is agency personnel (roadmap 1.3R, R27, CJIS IA-4(4)): it says who they are, and gives and takes no access. An
// administrator says it of somebody else, never of themselves, and can take it back; whoever reviews access reads it.
import { useState, type FormEvent } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Button } from '../../components/Button';
import { ChoiceField } from '../../components/ChoiceField';
import { focusIfLost } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { AffiliationValue } from './AffiliationValue';
import { adminKeys, setAffiliation, type Affiliation, type PersonRoles } from './api';
import { affiliationName, notSaid } from './roleAssignment';
import styles from './person.module.css';

const headingId = 'affiliation-heading';
/** The choice that takes back what was said (null). */
const NOT_SAID = 'none';
const choices = [
  { id: 'Agency', label: affiliationName('Agency') },
  { id: 'NonAgency', label: affiliationName('NonAgency') },
  { id: NOT_SAID, label: notSaid },
];

export function AffiliationSection({
  roles,
  canMark,
  why,
}: {
  roles: PersonRoles;
  canMark: boolean;
  /** Why somebody who manages users has no choice here. */
  why?: string | undefined;
}) {
  return (
    <section className={styles.section} aria-labelledby={headingId}>
      <h2 id={headingId} className={styles.sectionTitle} tabIndex={-1}>
        Agency personnel
      </h2>
      {canMark ? (
        <AffiliationForm roles={roles} />
      ) : (
        <p className={styles.value}>
          <AffiliationValue affiliation={roles.affiliation} hasHomeAgency={roles.hasHomeAgency} />
        </p>
      )}
      {why && <p className={styles.note}>{why}</p>}
      <p className={styles.note}>
        A contractor, a vendor’s technician or another agency’s officer is not agency personnel. It gives and takes no
        access.
      </p>
    </section>
  );
}

function AffiliationForm({ roles }: { roles: PersonRoles }) {
  const queryClient = useQueryClient();
  const current = roles.affiliation ?? NOT_SAID;
  // What is chosen, or null while nothing is: the choice then shows the marker as stored, also after a change made elsewhere.
  const [chosen, setChosen] = useState<string | null>(null);
  const value = chosen ?? current;
  useReportUnsaved(value !== current);
  const [saving, setSaving] = useState(false);
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (saving || value === current) return;
    setSaving(true);
    setNotice(undefined);
    setProblem(undefined);
    const next: Affiliation = value === 'Agency' || value === 'NonAgency' ? value : null;
    try {
      await setAffiliation(roles.userId, next);
      await queryClient.invalidateQueries({ queryKey: adminKeys.personnel });
      setChosen(null);
      setNotice(
        next === null
          ? `What was said of ${roles.displayName} is taken back.`
          : `${roles.displayName} is marked: ${affiliationName(next).toLowerCase()}.`,
      );
      // Save has nothing left to save, and a button that is turned off drops the focus.
      focusIfLost(() => document.getElementById(headingId));
    } catch (error) {
      setProblem(error);
    } finally {
      setSaving(false);
    }
  };

  return (
    <>
      <form onSubmit={(e) => void save(e)} className={styles.fieldRow} aria-labelledby={headingId}>
        <ChoiceField
          label={`Is ${roles.displayName} agency personnel?`}
          options={choices}
          value={value}
          onChange={(id) => {
            setChosen(id);
            setNotice(undefined);
          }}
        />
        <Button type="submit" isPending={saving} isDisabled={value === current}>
          Save
        </Button>
      </form>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not save whether they are agency personnel"
          onDismiss={() => setProblem(undefined)}
        />
      )}
    </>
  );
}
