// The form of a narrative template, whoever it is for: a name, the offense codes it is offered for (none: every report), the
// kind of narrative it starts (post-MVP item 12; none: the form's own) and its text. The agency's screen, the region's and a person's own on My settings each say what comes above the fields, what to ask
// before saving, and which route saves (roadmap 3.11, D32). A change sends the edition it was made from, so that nobody writes
// over what they never saw: refused, what was typed stays here, and the list is read again so that opening the template once more
// shows the newer one.
import { useId, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { Button } from './Button';
import { ConfirmDialog } from './ConfirmDialog';
import { useQuery } from '@tanstack/react-query';
import { picklistQuery } from '../api/lookups';
import { Permissions } from '../auth/permissions';
import { hasPermission, useSession } from '../auth/session';
import { SelectField, TextField } from './fields';
import { narrativeKindPicklist } from './NarrativeKind';
import { FormDialog } from './FormDialog';
import { checkTemplate, parseCodes, templateLimits } from './narrativeTemplateForm';
import { ProblemMessage } from './ProblemMessage';
import { StatusMessage } from './StatusMessage';
import { useFocusFirstInvalid } from './useFocusFirstInvalid';
import styles from './NarrativeTemplates.module.css';

export interface NarrativeTemplateBody {
  name: string;
  offenseCodes: string[];
  text: string;
  /**
   * The kind of narrative it starts, as the value of an item of the "Narrative Kind" list (never an item's id: a region's
   * template serves agencies that each have their own items); null or left out for none.
   */
  kind?: string | null | undefined;
}

/**
 * The kinds a template may name: "No kind", the active items of the list of the agency the user works in (by value), and
 * the one the template names when it is not among them (another agency's, or one switched off here).
 */
export function templateKindOptions(items: readonly { label: string; value: string }[] | undefined, stored: string) {
  const options = [{ id: '', label: 'No kind' }, ...(items ?? []).map((i) => ({ id: i.value, label: i.label }))];
  if (stored && !options.some((o) => o.id.toLowerCase() === stored.toLowerCase()))
    // Only a list that was read says that the kind is not in it.
    options.push({ id: stored, label: items ? `${stored} (not in your agency's list)` : stored });
  return options;
}

export interface NarrativeTemplateDialogProps {
  title: string;
  /** The template to change; none for a new one. */
  template?: (NarrativeTemplateBody & { edition: number }) | undefined;
  /** What to know before typing: above the fields, and read with the title as the dialog opens. */
  children: ReactNode;
  /** What else the form asks, after the name, which takes the focus: before it, somebody at a keyboard would pass it by. */
  afterName?: ReactNode;
  /** Asked once what was typed is complete, before it is sent; nothing where a save needs no question. */
  confirm?: ((name: string) => { title: string; confirmLabel: string; body: ReactNode }) | undefined;
  /** Something else the form asks was changed, so closing it loses that too. */
  isChanged?: boolean;
  save: (body: NarrativeTemplateBody, edition: number | undefined) => Promise<unknown>;
  onCancel: () => void;
  /** Somebody else saved it first, or it is gone: the list is read again. */
  onChangedMeanwhile: () => Promise<unknown>;
  onSaved: (name: string) => Promise<void> | void;
}

const fields = { Name: 'name', OffenseCodes: 'codes', Text: 'text', Kind: 'kind' } as const;
type Field = (typeof fields)[keyof typeof fields];
type FieldErrors = Partial<Record<Field, string>>;

/** A 400 `validation` by field (the validator's property names, `OffenseCodes[0]` among them); what fits none is `other`. */
function serverErrors(problem: unknown): { fields: FieldErrors; other: string[] } | undefined {
  if (!(problem instanceof ApiProblem) || problem.code !== ProblemCodes.validation) return undefined;
  const found: FieldErrors = {};
  const other: string[] = [];
  for (const [key, messages] of Object.entries(problem.problem.errors ?? {})) {
    const field = fields[key.replace(/\[.*$/, '') as keyof typeof fields] as Field | undefined;
    if (field) found[field] ??= messages[0];
    else other.push(...messages);
  }
  return { fields: found, other };
}

export function NarrativeTemplateDialog({
  title,
  template,
  children,
  afterName,
  confirm,
  isChanged = false,
  save,
  onCancel,
  onChangedMeanwhile,
  onSaved,
}: NarrativeTemplateDialogProps) {
  const noteId = useId();
  const form = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(form);
  const [original] = useState({
    name: template?.name ?? '',
    codes: (template?.offenseCodes ?? []).join(', '),
    text: template?.text ?? '',
    kind: template?.kind ?? '',
  });
  const [{ name, codes, text, kind }, setValues] = useState(original);
  // The kinds to choose from are a picklist of the agency the user works in; without the permission to read it, or when
  // the read fails, the template keeps the kind it has.
  const mayReadKinds = hasPermission(useSession().data, Permissions.picklistRead);
  const kinds = useQuery({ ...picklistQuery(narrativeKindPicklist), enabled: mayReadKinds }).data;
  const kindOptions = templateKindOptions(kinds, original.kind);
  // The stored kind is shown as the item it names, whatever its letters' case.
  const kindKey = kindOptions.find((o) => o.id.toLowerCase() === kind.toLowerCase())?.id ?? kind;
  const set = (field: Field) => (value: string) => setValues((v) => ({ ...v, [field]: value }));
  const [errors, setErrors] = useState<FieldErrors>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [asking, setAsking] = useState<'save' | 'discard'>();

  const server = serverErrors(problem);
  const code = problem instanceof ApiProblem ? problem.code : undefined;
  const typed =
    isChanged || name !== original.name || codes !== original.codes || text !== original.text || kind !== original.kind;

  const cancel = () => {
    if (busy) return;
    if (typed) setAsking('discard');
    else onCancel();
  };

  const send = async () => {
    setAsking(undefined);
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      const body = { name: name.trim(), offenseCodes: parseCodes(codes), text, kind: kind || null };
      await save(body, template?.edition);
      await onSaved(body.name);
    } catch (err) {
      setProblem(err);
      if (serverErrors(err)) focusFirstInvalid();
      if (err instanceof ApiProblem && (err.code === ProblemCodes.concurrency || err.code === ProblemCodes.notFound))
        await onChangedMeanwhile();
    } finally {
      setBusy(false);
    }
  };

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkTemplate({ name, codes, text });
    setErrors(found);
    if (Object.keys(found).length) {
      focusFirstInvalid();
      return;
    }
    if (confirm) setAsking('save');
    else void send();
  };

  const question = asking === 'save' ? confirm?.(name.trim()) : undefined;
  return (
    <>
      <FormDialog isOpen title={title} onCancel={cancel} describedBy={noteId}>
        <form ref={form} onSubmit={submit} noValidate className={styles.dialogForm}>
          <div id={noteId} className={styles.dialogNotes}>
            {children}
          </div>
          <TextField
            label="Name"
            isRequired
            // The dialog opens to ask for the name (the dialog pattern), so the field takes the focus.
            // eslint-disable-next-line jsx-a11y/no-autofocus
            autoFocus
            value={name}
            onChange={set('name')}
            maxLength={templateLimits.name}
            error={errors.name ?? server?.fields.name}
          />
          {afterName}
          <TextField
            label="Offense codes"
            help="NIBRS offense codes of an incident report, separated by commas or one to a line (220, 13A). Leave empty to offer it for every report."
            multiline
            rows={2}
            mono
            value={codes}
            onChange={set('codes')}
            error={errors.codes ?? server?.fields.codes}
          />
          {kinds === undefined && original.kind && !server?.fields.kind ? (
            <TextField label="Kind" value={original.kind} isReadOnly />
          ) : (
            (kindOptions.length > 1 || server?.fields.kind) && (
              <SelectField
                label="Kind"
                help="A narrative started from this template is given this kind, unless its writer has chosen one. Where an agency does not offer the kind, the template changes nothing."
                options={kindOptions}
                selectedKey={kindKey}
                onSelectionChange={set('kind')}
                error={server?.fields.kind}
              />
            )
          )}
          <TextField
            label="Text"
            isRequired
            description={`${text.length.toLocaleString('en-US')} of ${templateLimits.text.toLocaleString('en-US')} characters`}
            multiline
            rows={12}
            value={text}
            onChange={set('text')}
            error={errors.text ?? server?.fields.text}
          />
          {code === ProblemCodes.concurrency ? (
            <StatusMessage kind="error" title="Not saved: this template has changed since you opened it">
              What you typed is still here. Copy what you want to keep, close this, and open the template again to see
              it as it is now.
            </StatusMessage>
          ) : code === ProblemCodes.notFound && template ? (
            <StatusMessage kind="error" title="Not saved: this template is no longer there">
              What you typed is still here. Copy what you want to keep before you close this.
            </StatusMessage>
          ) : server ? (
            server.other.length > 0 && (
              <StatusMessage kind="error" title="Could not save the template">
                {server.other.map((m) => (
                  <p key={m}>{m}</p>
                ))}
              </StatusMessage>
            )
          ) : (
            problem !== undefined && <ProblemMessage error={problem} action="Could not save the template" />
          )}
          <div className={styles.dialogActions}>
            <Button onPress={cancel} isDisabled={busy}>
              Cancel
            </Button>
            <Button type="submit" variant="primary" isPending={busy}>
              Save
            </Button>
          </div>
        </form>
      </FormDialog>
      {question && (
        <ConfirmDialog
          isOpen
          title={question.title}
          confirmLabel={question.confirmLabel}
          confirmVariant="primary"
          onCancel={() => setAsking(undefined)}
          onConfirm={() => void send()}
        >
          {question.body}
        </ConfirmDialog>
      )}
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
