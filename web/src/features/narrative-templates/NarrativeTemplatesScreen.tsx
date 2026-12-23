// An agency's narrative templates (roadmap 2.4): a name, the offense codes it is offered for (none: every report) and
// its text. A writer starting a narrative on a report is offered the templates for the report's offense codes and
// inserts one (components/NarrativeTemplatePicker.tsx). Managed by holders of admin.picklists, as the agency's picklists
// are. A template holds headings or prompts for the writer to replace, never facts of a record, and its text is shown
// here as plain text: React puts it in the page as text, never as markup. The server is the authority on every rule.
import { useEffect, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Pencil, Plus, Power, PowerOff } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { FormDialog } from '../../components/FormDialog';
import { TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import {
  createNarrativeTemplate,
  narrativeTemplateKeys,
  narrativeTemplatesQuery,
  setNarrativeTemplateActive,
  updateNarrativeTemplate,
  type NarrativeTemplate,
} from './api';
import { checkTemplate, parseCodes, preview, templateLimits } from './templateForm';
import styles from './narrativeTemplates.module.css';

export function NarrativeTemplatesScreen() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canManage = hasPermission(user, Permissions.adminPicklists);
  const { data, error } = useQuery({ ...narrativeTemplatesQuery, enabled: canManage });
  const [editing, setEditing] = useState<NarrativeTemplate | 'new' | null>(null);
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();

  useEffect(() => {
    document.title = 'Narrative templates — Authority Records';
  }, []);

  const refresh = () => queryClient.invalidateQueries({ queryKey: narrativeTemplateKeys.root });
  const toggle = async (t: NarrativeTemplate) => {
    setProblem(undefined);
    try {
      await setNarrativeTemplateActive(t.id, !t.isActive);
      await refresh();
      setNotice(t.isActive ? `"${t.name}" is switched off: writers are no longer offered it.` : `"${t.name}" is switched on.`);
    } catch (e) {
      setProblem(e);
    }
  };

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Narrative templates"
        meta="Headings and prompts offered to a writer starting a narrative"
        actions={
          canManage && (
            <Button variant="primary" onPress={() => setEditing('new')}>
              <Plus aria-hidden="true" />
              New template
            </Button>
          )
        }
      />
      <p className={styles.note}>
        A template holds headings or prompts the writer replaces, never facts of a record. It is offered when the report has
        one of its offense codes, or for every report when it lists none. Narratives already written from it do not change.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not change the template" onDismiss={() => setProblem(undefined)} />
      )}
      {!canManage ? (
        <p className={styles.note}>Your role cannot manage narrative templates.</p>
      ) : error ? (
        <ProblemMessage error={error} action="Could not load the narrative templates" />
      ) : !data ? (
        <p role="status">Loading the narrative templates…</p>
      ) : data.length === 0 ? (
        <p className={styles.note}>The agency has no narrative templates yet.</p>
      ) : (
        <ul className={styles.list} aria-label="Narrative templates">
          {data.map((t) => (
            <li key={t.id} className={styles.item}>
              <h2 className={styles.name}>{t.name}</h2>
              <p className={styles.codes}>
                <strong>{t.isActive ? 'On' : 'Off'}</strong> ·{' '}
                {t.offenseCodes.length > 0 ? `Offense codes: ${t.offenseCodes.join(', ')}` : 'Offered for every report'}
              </p>
              <p className={styles.preview}>{preview(t.text)}</p>
              <div className={styles.actions}>
                <Button onPress={() => setEditing(t)}>
                  <Pencil aria-hidden="true" />
                  Change <span className="sr-only">{t.name}</span>
                </Button>
                <Button onPress={() => void toggle(t)}>
                  {t.isActive ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
                  {t.isActive ? 'Switch off' : 'Switch on'} <span className="sr-only">{t.name}</span>
                </Button>
              </div>
            </li>
          ))}
        </ul>
      )}
      {editing !== null && (
        <TemplateDialog
          template={editing === 'new' ? undefined : editing}
          onCancel={() => setEditing(null)}
          onChangedMeanwhile={refresh}
          onSaved={async (name) => {
            setEditing(null);
            await refresh();
            setNotice(`"${name}" is saved.`);
          }}
        />
      )}
    </>
  );
}

function TemplateDialog({
  template,
  onCancel,
  onChangedMeanwhile,
  onSaved,
}: {
  template: NarrativeTemplate | undefined;
  onCancel: () => void;
  /** Somebody else saved it first: the list is read again, so that opening it again shows theirs. */
  onChangedMeanwhile: () => Promise<void>;
  onSaved: (name: string) => Promise<void>;
}) {
  const [name, setName] = useState(template?.name ?? '');
  const [codes, setCodes] = useState((template?.offenseCodes ?? []).join(', '));
  const [text, setText] = useState(template?.text ?? '');
  const [errors, setErrors] = useState<ReturnType<typeof checkTemplate>>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  // A 400 `validation` puts each message on its field (the validator's property names); anything else is a message.
  const server =
    problem instanceof ApiProblem && problem.problem.code === ProblemCodes.validation ? problem.problem.errors : undefined;
  const serverError = (key: string) => server?.[key]?.[0] ?? Object.entries(server ?? {}).find(([k]) => k.startsWith(`${key}[`))?.[1][0];

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkTemplate({ name, codes, text });
    setErrors(found);
    if (Object.keys(found).length) return;
    setBusy(true);
    setProblem(undefined);
    try {
      const body = { name: name.trim(), offenseCodes: parseCodes(codes), text };
      await (template ? updateNarrativeTemplate(template.id, { ...body, edition: template.edition }) : createNarrativeTemplate(body));
      await onSaved(body.name);
    } catch (err) {
      setProblem(err);
      if (err instanceof ApiProblem && err.code === ProblemCodes.concurrency) await onChangedMeanwhile();
    } finally {
      setBusy(false);
    }
  };
  const fieldError = { name: errors.name ?? serverError('Name'), codes: errors.codes ?? serverError('OffenseCodes'), text: errors.text ?? serverError('Text') };
  const other = problem !== undefined && !server ? problem : undefined;

  return (
    <FormDialog isOpen title={template ? `Change "${template.name}"` : 'New narrative template'} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <p className={styles.note}>
          Write headings and prompts in square brackets for the writer to replace. Do not put names, numbers or other facts of a
          real record in a template.
        </p>
        <TextField
          label="Name"
          isRequired
          // The dialog opens to ask for the name (the dialog pattern), so the field takes the focus.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          value={name}
          onChange={setName}
          maxLength={templateLimits.name}
          error={fieldError.name}
        />
        <TextField
          label="Offense codes"
          help="NIBRS offense codes of an incident report, separated by commas or one to a line (220, 13A). Leave empty to offer it for every report."
          multiline
          rows={2}
          mono
          value={codes}
          onChange={setCodes}
          error={fieldError.codes}
        />
        <TextField
          label="Text"
          isRequired
          description={`${text.length.toLocaleString('en-US')} of ${templateLimits.text.toLocaleString('en-US')} characters`}
          multiline
          rows={12}
          value={text}
          onChange={setText}
          error={fieldError.text}
        />
        {other !== undefined && <ProblemMessage error={other} action="Could not save the template" />}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy}>
            Save
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
