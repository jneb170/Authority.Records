// The builder's dialogs: naming a report to save it (D25: the name and description are typed text others will read, so
// the dialog asks the author not to name a person), and sharing a report or a code group (Private, with units and the
// units beneath them, or with the agency; D25, D26). Each is a modal labelled by its heading that traps focus and puts
// it on the first field; Escape cancels. The server decides: a refusal stays in the dialog, and a field's own error
// beside the field.
import { useState, type FormEvent, type ReactNode } from 'react';
import { Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components';
import { ApiProblem, ProblemCodes } from '../../../api/problems';
import { Button } from '../../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../../components/fields';
import { ProblemMessage } from '../../../components/ProblemMessage';
import type { ReportSharing } from './api';
import { limits } from './definition';
import type { Option } from './FilterList';
import styles from './builder.module.css';

/** A modal form dialog, labelled by its heading. */
export function FormDialog({
  isOpen,
  title,
  onCancel,
  children,
}: {
  isOpen: boolean;
  title: string;
  onCancel: () => void;
  children: ReactNode;
}) {
  return (
    <ModalOverlay isOpen={isOpen} onOpenChange={(open) => !open && onCancel()} isDismissable className={styles.overlay}>
      <Modal className={styles.modal}>
        <Dialog className={styles.dialog}>
          <Heading slot="title" className={styles.dialogTitle}>
            {title}
          </Heading>
          {children}
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

/** A validation error's messages for one of the request's properties (`Name`, `Description`). */
const fieldErrors = (problem: unknown, name: string) =>
  problem instanceof ApiProblem && problem.problem.code === ProblemCodes.validation
    ? (problem.problem.errors?.[name] ?? [])
    : [];

export interface SaveDialogProps {
  isOpen: boolean;
  title: string;
  confirmLabel: string;
  initialName: string;
  initialDescription: string;
  onCancel: () => void;
  /** Saves; a refusal is thrown and shown in the dialog. */
  onSave: (name: string, description: string) => Promise<void>;
}

export function SaveDialog(props: SaveDialogProps) {
  return (
    <FormDialog isOpen={props.isOpen} title={props.title} onCancel={props.onCancel}>
      {/* Mounted only while open, so it starts from the report's name each time. */}
      <SaveForm {...props} />
    </FormDialog>
  );
}

function SaveForm({ confirmLabel, initialName, initialDescription, onCancel, onSave }: SaveDialogProps) {
  const [name, setName] = useState(initialName);
  const [description, setDescription] = useState(initialDescription);
  const [missing, setMissing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (!name.trim()) {
      setMissing(true);
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      await onSave(name.trim(), description.trim());
    } catch (err) {
      setProblem(err);
    } finally {
      setBusy(false);
    }
  };
  const nameError = missing && !name.trim() ? 'Enter a name.' : fieldErrors(problem, 'Name')[0];
  const descriptionError = fieldErrors(problem, 'Description')[0];
  const other = problem && !nameError && !descriptionError ? problem : undefined;
  return (
    <form onSubmit={(e) => void submit(e)} className={styles.dialogForm}>
      <p className={styles.help}>
        Others who run the report will read its name and description. Do not name a person in them.
      </p>
      <TextField
        label="Name"
        isRequired
        // The dialog opens to ask for the name (the dialog pattern), so the field takes the focus.
        // eslint-disable-next-line jsx-a11y/no-autofocus
        autoFocus
        value={name}
        onChange={setName}
        maxLength={limits.nameMaxLength}
        error={nameError}
      />
      <TextField
        label="Description"
        description={`What the report answers, at most ${limits.descriptionMaxLength} characters.`}
        multiline
        rows={3}
        value={description}
        onChange={setDescription}
        maxLength={limits.descriptionMaxLength}
        error={descriptionError}
      />
      {other !== undefined && <ProblemMessage error={other} action="Could not save the report" />}
      <div className={styles.dialogActions}>
        <Button onPress={onCancel}>Cancel</Button>
        <Button type="submit" variant="primary" isPending={busy}>
          {confirmLabel}
        </Button>
      </div>
    </form>
  );
}

export interface ShareDialogProps {
  isOpen: boolean;
  /** "Share Burglaries by beat", "Share the code group Our Part 1". */
  title: string;
  sharing: ReportSharing;
  unitIds: string[];
  /** The agency's units (config.read); undefined where the reader may not list them, so Units is not offered. */
  units: Option[] | undefined;
  /** An administrator who is not the owner may only make it private (D25, Review "PR 7", item 9). */
  privateOnly: boolean;
  onCancel: () => void;
  onShare: (sharing: ReportSharing, unitIds: string[]) => Promise<void>;
}

export const sharingLabels: Record<ReportSharing, string> = {
  Private: 'Private: only you',
  Units: 'With units: their members and the units beneath them',
  Agency: 'With the agency: everyone who runs reports',
};

export function ShareDialog(props: ShareDialogProps) {
  return (
    <FormDialog isOpen={props.isOpen} title={props.title} onCancel={props.onCancel}>
      <ShareForm {...props} />
    </FormDialog>
  );
}

function ShareForm({ sharing, unitIds, units, privateOnly, onCancel, onShare }: ShareDialogProps) {
  const [choice, setChoice] = useState<ReportSharing>(privateOnly ? 'Private' : sharing);
  const [chosen, setChosen] = useState<string[]>(unitIds);
  const [missing, setMissing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const options = (Object.keys(sharingLabels) as ReportSharing[])
    .filter((s) => !privateOnly || s === 'Private')
    // Units needs the agency's units to choose from; a report shared with units already keeps its choice.
    .filter((s) => s !== 'Units' || (units && units.length > 0) || sharing === 'Units');
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (choice === 'Units' && chosen.length === 0) {
      setMissing(true);
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      await onShare(choice, choice === 'Units' ? chosen : []);
    } catch (err) {
      setProblem(err);
    } finally {
      setBusy(false);
    }
  };
  return (
    <form onSubmit={(e) => void submit(e)} className={styles.dialogForm}>
      <p className={styles.help}>
        Sharing a report shares its definition, never its figures: each person who runs it sees only the records they
        may open.
      </p>
      <SelectField
        label="Who may run it"
        options={options.map((s) => ({ id: s, label: sharingLabels[s] }))}
        selectedKey={choice}
        onSelectionChange={(s) => setChoice(s as ReportSharing)}
      />
      {choice === 'Units' &&
        (units ? (
          <fieldset className={styles.checklist}>
            <legend className={styles.legendSmall}>Units (at most {limits.maxSharedUnits})</legend>
            {missing && chosen.length === 0 && (
              <p className={styles.fieldError} role="alert">
                Choose at least one unit.
              </p>
            )}
            <div className={units.length > 12 ? `${styles.checks} ${styles.checksLong}` : styles.checks}>
              {units.map((u) => {
                const on = chosen.includes(u.id);
                return (
                  <CheckboxField
                    key={u.id}
                    label={u.label}
                    isSelected={on}
                    isDisabled={!on && chosen.length >= limits.maxSharedUnits}
                    onChange={(selected) => setChosen(selected ? [...chosen, u.id] : chosen.filter((x) => x !== u.id))}
                  />
                );
              })}
            </div>
          </fieldset>
        ) : (
          <p className={styles.help}>
            Shared with {unitIds.length} {unitIds.length === 1 ? 'unit' : 'units'}. You may not list the agency's units,
            so they cannot be changed here.
          </p>
        ))}
      {problem !== undefined && <ProblemMessage error={problem} action="Could not change the sharing" />}
      <div className={styles.dialogActions}>
        <Button onPress={onCancel}>Cancel</Button>
        <Button type="submit" variant="primary" isPending={busy}>
          {privateOnly ? 'Make private' : 'Save sharing'}
        </Button>
      </div>
    </form>
  );
}
