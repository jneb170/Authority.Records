// The form of a field an agency adds (roadmap 4.11, D2): the questions, and under them the field as it will look, before it is saved
// (D4). A change sends the edition it was made from, so nobody writes over what they never saw: refused, what was typed stays here.
import { useId, useRef, useState, type FormEvent } from 'react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ChoiceField } from '../../components/ChoiceField';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { SelectField, TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import { AddedFieldPreview } from './AddedFieldPreview';
import {
  addedFieldLimits,
  checkDraft,
  draftOf,
  kinds,
  notYet,
  roleOptions,
  theEvent,
  toRequest,
  type DraftErrors,
  type FieldDraft,
} from './addedFields';
import {
  addedFieldCodes,
  createAddedField,
  updateAddedField,
  type AddedField,
  type AddedFieldKind,
  type AddedFieldRole,
} from './api';
import styles from './addedFields.module.css';

/** Where a 400 `validation` puts its message, by the validator's property names; what fits none is said under the form. */
const placed = ['Name', 'Help', 'Kind', 'AboutRole', 'Required'] as const;
type Placed = (typeof placed)[number];

const requiredRefusal =
  "A field that not everybody can change or see can't be required: an officer would be stopped by a field they can't fill in.";

export interface AddedFieldDialogProps {
  /** The field to change; none for a new one. */
  field: AddedField | undefined;
  roles: AddedFieldRole[];
  onCancel: () => void;
  /** Somebody else changed it first, or it is gone: the list is read again. */
  onChangedMeanwhile: () => Promise<unknown>;
  onSaved: (field: AddedField) => Promise<void>;
}

export function AddedFieldDialog({ field, roles, onCancel, onChangedMeanwhile, onSaved }: AddedFieldDialogProps) {
  const noteId = useId();
  const formId = useId();
  const previewId = useId();
  const form = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(form);
  const [original] = useState(() => draftOf(field));
  const [draft, setDraft] = useState(original);
  const [errors, setErrors] = useState<DraftErrors>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [asking, setAsking] = useState<'built-in' | 'discard'>();

  const set = (change: Partial<FieldDraft>) => setDraft((d) => ({ ...d, ...change }));
  const typed = (Object.keys(draft) as (keyof FieldDraft)[]).some((key) => draft[key] !== original[key]);
  const limited = draft.locked || draft.restricted;
  const options = roleOptions(roles, field);

  const code = problem instanceof ApiProblem ? problem.code : undefined;
  const server =
    code === ProblemCodes.validation && problem instanceof ApiProblem ? (problem.problem.errors ?? {}) : undefined;
  const serverError = (key: Placed) => server?.[key]?.[0];
  const unplaced = Object.entries(server ?? {}).flatMap(([key, messages]) =>
    placed.includes(key as Placed) ? [] : messages,
  );

  const cancel = () => {
    if (busy) return;
    if (typed) setAsking('discard');
    else onCancel();
  };

  const send = async (confirmBuiltInName: boolean) => {
    setAsking(undefined);
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      const body = toRequest(draft, confirmBuiltInName, field?.edition);
      await onSaved(await (field ? updateAddedField(field.id, body) : createAddedField(body)));
    } catch (err) {
      setProblem(err);
      const refused = err instanceof ApiProblem ? err.code : undefined;
      if (refused === ProblemCodes.validation) focusFirstInvalid();
      if (refused === addedFieldCodes.builtInName) setAsking('built-in');
      if (refused === ProblemCodes.concurrency || refused === ProblemCodes.notFound) await onChangedMeanwhile();
    } finally {
      setBusy(false);
    }
  };

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkDraft(draft);
    setErrors(found);
    if (Object.keys(found).length) focusFirstInvalid();
    else void send(false);
  };

  return (
    <>
      <FormDialog
        isOpen
        title={field ? `Change “${field.name}”` : 'Add a field'}
        onCancel={cancel}
        describedBy={noteId}
      >
        <form id={formId} ref={form} onSubmit={submit} noValidate className={styles.dialogForm}>
          <div id={noteId} className={styles.dialogNotes}>
            <p className={styles.note}>
              {field
                ? 'This field is for incident reports. No report shows it yet.'
                : 'The field goes on incident reports. It is saved switched off: you switch it on after a last look.'}
            </p>
          </div>
          <TextField
            label="Name"
            description="What officers read beside it. Never a person's name."
            isRequired
            // The dialog opens to ask for the name (the dialog pattern), so the field takes the focus.
            // eslint-disable-next-line jsx-a11y/no-autofocus
            autoFocus
            value={draft.name}
            onChange={(name) => set({ name })}
            maxLength={addedFieldLimits.name}
            error={errors.name ?? serverError('Name')}
          />
          <TextField
            label="Line of help"
            description="Shown under the field. Leave it empty for none."
            value={draft.help}
            onChange={(help) => set({ help })}
            maxLength={addedFieldLimits.help}
            error={serverError('Help')}
          />
          <SelectField
            label="What kind of answer?"
            description={kinds.find((k) => k.id === draft.kind)?.hint}
            isRequired
            placeholder="Choose a kind"
            options={kinds.map(({ id, label }) => ({ id, label }))}
            selectedKey={draft.kind || null}
            onSelectionChange={(kind) => set({ kind: kind as AddedFieldKind })}
            error={errors.kind ?? serverError('Kind')}
          />
          <SelectField
            label="Who is it about?"
            description="If the answer tells you something about one person, choose that person's role. A court order and a protected victim's rules follow the person."
            options={[{ id: theEvent, label: 'The event itself' }, ...options]}
            selectedKey={draft.about}
            onSelectionChange={(about) => set({ about })}
            error={serverError('AboutRole')}
          />
          <ChoiceField
            label="Who can change it?"
            options={[
              { id: 'anyone', label: 'Anyone who can edit the report' },
              { id: 'few', label: 'Only people allowed to change locked fields' },
            ]}
            value={draft.locked ? 'few' : 'anyone'}
            onChange={(who) => set({ locked: who === 'few', ...(who === 'few' && { required: false }) })}
          />
          <ChoiceField
            label="Who can see it?"
            options={[
              { id: 'anyone', label: 'Anyone who can open the report' },
              { id: 'few', label: 'Only people allowed to see restricted fields' },
            ]}
            value={draft.restricted ? 'few' : 'anyone'}
            onChange={(who) => set({ restricted: who === 'few', ...(who === 'few' && { required: false }) })}
          />
          <ChoiceField
            label="Must it be filled in?"
            description={limited ? requiredRefusal : undefined}
            options={[
              { id: 'no', label: 'No' },
              { id: 'yes', label: 'Yes, on reports started from now on' },
            ]}
            value={draft.required ? 'yes' : 'no'}
            onChange={(must) => set({ required: must === 'yes' })}
            isReadOnly={limited}
            error={serverError('Required')}
          />
          <ChoiceField
            label="Print it on the report?"
            options={[
              { id: 'yes', label: 'Yes' },
              { id: 'no', label: 'No' },
            ]}
            value={draft.prints ? 'yes' : 'no'}
            onChange={(prints) => set({ prints: prints === 'yes' })}
          />
        </form>
        {/* Outside the form: Enter on an answer that is only being tried must not save the field. */}
        <div className={styles.dialogForm}>
          {notYet(draft).map((line) => (
            <p key={line} className={styles.note}>
              {line}
            </p>
          ))}
          <section aria-labelledby={previewId} className={styles.preview}>
            <h3 id={previewId}>Preview</h3>
            {draft.kind ? (
              <AddedFieldPreview
                field={{
                  ...draft,
                  kind: draft.kind,
                  aboutRoleName: options.find((o) => o.id === draft.about)?.label,
                }}
              />
            ) : (
              <p className={styles.note}>Choose the kind of answer to see the field.</p>
            )}
          </section>
          {code === ProblemCodes.concurrency ? (
            <StatusMessage kind="error" title="Not saved: this field has changed since you opened it">
              What you typed is still here. Copy what you want to keep, close this, and open the field again to see it
              as it is now.
            </StatusMessage>
          ) : code === ProblemCodes.notFound && field ? (
            <StatusMessage kind="error" title="Not saved: this field is no longer there">
              What you typed is still here. Copy what you want to keep before you close this.
            </StatusMessage>
          ) : server ? (
            unplaced.length > 0 && (
              <StatusMessage kind="error" title="Could not save the field">
                {unplaced.map((m) => (
                  <p key={m}>{m}</p>
                ))}
              </StatusMessage>
            )
          ) : (
            problem !== undefined &&
            code !== addedFieldCodes.builtInName && <ProblemMessage error={problem} action="Could not save the field" />
          )}
        </div>
        <div className={styles.dialogActions}>
          <Button onPress={cancel} isDisabled={busy}>
            Cancel
          </Button>
          <Button type="submit" form={formId} variant="primary" isPending={busy}>
            {field ? 'Save' : 'Save, switched off'}
          </Button>
        </div>
      </FormDialog>
      <ConfirmDialog
        isOpen={asking === 'built-in'}
        title="The report already has this field"
        confirmLabel={field ? 'Use the name anyway' : 'Add mine as well'}
        cancelLabel="Go back"
        confirmVariant="primary"
        announceBody
        onCancel={() => setAsking(undefined)}
        onConfirm={() => void send(true)}
      >
        <p>{problem instanceof ApiProblem ? problem.problem.detail : undefined}</p>
        <p>With two fields for one thing, some answers end up in one and some in the other.</p>
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={asking === 'discard'}
        title="Close without saving?"
        confirmLabel="Discard"
        cancelLabel="Keep typing"
        onCancel={() => setAsking(undefined)}
        onConfirm={onCancel}
      >
        What you typed is not saved.
      </ConfirmDialog>
    </>
  );
}
