// An organization's type and closed date on its profile (roadmap 1.13 PR 5a; D2, D5, D18): shown to every reader, changed
// while the user holds the name's lock through their own save (PUT /names/{id}/organization), which the name's details
// save never touches. The server decides: the type comes from its fixed list, the date is not after the agency's today,
// and an agency that requires the type refuses clearing it; each refusal shows on its field.
import { useState, type FormEvent } from 'react';
import { Building2 } from 'lucide-react';
import type { AgencySettings } from '../../../api/agency';
import { ApiProblem, isProblem, ProblemCodes } from '../../../api/problems';
import { Button } from '../../../components/Button';
import { FormDialog } from '../../../components/FormDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { SelectField, TextField } from '../../../components/fields';
import { saveOrganizationDetails, type Name } from '../api';
import { Card, Fact, Facts } from '../nameCards';
import { calendarDate, formatDate } from '../nameDisplay';
import { organizationTypeHelp, useOrganizationTypes } from './organizationTypes';
import names from '../names.module.css';
import styles from './organizations.module.css';

/** The agency requires an organization's type (OrganizationRequiredFields, D18): a save may not clear it. */
export const typeRequired = (settings: Pick<AgencySettings, 'organizationRequiredFields'>) =>
  (settings.organizationRequiredFields ?? []).includes('Type');

export function OrganizationPanel({
  name,
  editing,
  canWrite,
  settings,
  today,
  expectedVersion,
  onSaved,
  onActivity,
}: {
  name: Name;
  /** The user holds the name's lock. */
  editing: boolean;
  /** name.write on a name not merged away. */
  canWrite: boolean;
  settings: AgencySettings;
  /** The agency's calendar date (YYYY-MM-DD): no closed date after it. */
  today: string;
  /** The version the change begins from: a save over a newer one is refused (409 `concurrency`). */
  expectedVersion: string | undefined;
  /** The name as saved (undefined for a role that may save but not read it). */
  onSaved: (saved: Name | undefined) => Promise<void> | void;
  /** A change counts as activity on the name, which keeps its lock. */
  onActivity: () => void;
}) {
  const { labelOf } = useOrganizationTypes();
  const [open, setOpen] = useState(false);
  const [done, setDone] = useState(false);
  const mayChange = editing && canWrite;
  // The change belongs to the edit: once the lock is let go, lapses or is lost, an open dialog is withdrawn.
  const [couldChange, setCouldChange] = useState(mayChange);
  if (mayChange !== couldChange) {
    setCouldChange(mayChange);
    if (!mayChange) setOpen(false);
    if (mayChange) setDone(false);
  }
  const closedOn = calendarDate(name.closedOn);
  const suggested = name.organizationType ? undefined : labelOf(name.suggestedOrganizationType);

  return (
    <Card id="name-organization" title="Type and closed date">
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(false)}>
          Type and closed date saved.
        </StatusMessage>
      )}
      <Facts>
        <Fact label="Type">
          {name.organizationType ? (
            labelOf(name.organizationType)
          ) : (
            <span className={styles.notRecorded}>
              Not recorded
              {suggested && <span className={styles.suggestion}>Suggested from its name: {suggested}</span>}
            </span>
          )}
        </Fact>
        <Fact label="Closed on">{closedOn ? formatDate(closedOn) : 'Still operating'}</Fact>
      </Facts>
      {mayChange && (
        <div className={styles.cardActions}>
          <Button
            variant="secondary"
            onPress={() => {
              onActivity();
              setDone(false);
              setOpen(true);
            }}
          >
            <Building2 aria-hidden="true" />
            Change type or closed date
          </Button>
        </div>
      )}
      {open && (
        <OrganizationDetailsDialog
          name={name}
          settings={settings}
          today={today}
          expectedVersion={expectedVersion}
          onCancel={() => setOpen(false)}
          onSaved={async (saved) => {
            await onSaved(saved);
            setOpen(false);
            setDone(true);
          }}
          onActivity={onActivity}
        />
      )}
    </Card>
  );
}

interface DetailErrors {
  organizationType?: string | undefined;
  closedOn?: string | undefined;
}

/** What the dialog checks before sending, as the server does (SaveOrganizationDetailsCommandValidator and handler). */
export function checkOrganizationDetails(
  values: { organizationType: string; closedOn: string },
  stored: { organizationType: string | null | undefined },
  today: string,
  typeIsRequired: boolean,
): DetailErrors {
  const errors: DetailErrors = {};
  // D18: a save refuses only clearing a required type.
  if (typeIsRequired && !values.organizationType && stored.organizationType)
    errors.organizationType = 'This agency requires an organization’s type.';
  if (values.closedOn && values.closedOn > today)
    errors.closedOn = 'An organization cannot have closed on a date that has not come yet.';
  return errors;
}

function OrganizationDetailsDialog({
  name,
  settings,
  today,
  expectedVersion,
  onCancel,
  onSaved,
  onActivity,
}: {
  name: Name;
  settings: AgencySettings;
  today: string;
  expectedVersion: string | undefined;
  onCancel: () => void;
  onSaved: (saved: Name | undefined) => Promise<void>;
  onActivity: () => void;
}) {
  const { types, labelOf, error: typesError } = useOrganizationTypes();
  const [organizationType, setOrganizationType] = useState(name.organizationType ?? '');
  const [closedOn, setClosedOn] = useState(calendarDate(name.closedOn) ?? '');
  const [errors, setErrors] = useState<DetailErrors>({});
  const [failure, setFailure] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const suggestion = name.organizationType ? undefined : name.suggestedOrganizationType;

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const found = checkOrganizationDetails(
      { organizationType, closedOn },
      { organizationType: name.organizationType },
      today,
      typeRequired(settings),
    );
    setErrors(found);
    setFailure(undefined);
    if (found.organizationType || found.closedOn) return;
    onActivity();
    setSending(true);
    try {
      const saved = await saveOrganizationDetails(name.id, {
        organizationType: organizationType || null,
        closedOn: closedOn || null,
        checkOrganizationFields: true,
        expectedVersion: expectedVersion ?? null,
      });
      await onSaved(saved);
    } catch (e) {
      // Field errors on their fields (keyed by the request's property); anything else above the buttons.
      if (isProblem(e, ProblemCodes.validation) && e instanceof ApiProblem) {
        const fieldErrors = (e.problem.errors ?? {}) as Record<string, string[]>;
        const byField: DetailErrors = {};
        for (const [key, messages] of Object.entries(fieldErrors)) {
          const k = key.toLowerCase();
          if (k === 'organizationtype') byField.organizationType = messages[0];
          else if (k === 'closedon') byField.closedOn = messages[0];
        }
        if (byField.organizationType || byField.closedOn) setErrors(byField);
        else setFailure(e);
      } else setFailure(e);
    } finally {
      setSending(false);
    }
  };

  return (
    <FormDialog isOpen title="Organization type and closed date" onCancel={onCancel}>
      <form className={names.dialogForm} onSubmit={(e) => void submit(e)} noValidate>
        {failure !== undefined && (
          <ProblemMessage
            error={failure}
            action={
              isProblem(failure, ProblemCodes.concurrency)
                ? 'Someone saved this name after you began: release it and press Modify to start from their change'
                : 'Could not save the type and closed date'
            }
          />
        )}
        {typesError !== undefined && typesError !== null && (
          <ProblemMessage error={typesError} action="Could not load the organization types" />
        )}
        <SelectField
          label="Type"
          help={organizationTypeHelp}
          options={[{ id: '', label: 'Not recorded' }, ...types.map((t) => ({ id: t.code, label: t.label }))]}
          selectedKey={organizationType}
          onSelectionChange={setOrganizationType}
          isRequired={typeRequired(settings) && Boolean(name.organizationType)}
          error={errors.organizationType}
          description={suggestion ? `Suggested from its name: ${labelOf(suggestion)}.` : undefined}
        />
        <TextField
          label="Closed on"
          type="date"
          value={closedOn}
          onChange={setClosedOn}
          error={errors.closedOn}
          help="The day it closed or stopped operating. A closed organization stays in the index and can still be linked to reports."
        />
        <div className={names.dialogActions}>
          <Button type="submit" variant="primary" isDisabled={sending}>
            {sending ? 'Saving…' : 'Save'}
          </Button>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
