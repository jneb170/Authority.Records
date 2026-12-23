// An agency's narrative templates (roadmap 2.4): a name, the offense codes it is offered for (none: every report) and
// its text. A writer starting a narrative on a report is offered the templates for the report's offense codes and
// inserts one (components/NarrativeTemplatePicker.tsx). Managed by holders of admin.picklists, as the agency's picklists
// are: the agency's own, those it gives the people of one role, and the region's, which it can hide and not change (roadmap
// 3.11, D32). A template holds headings or prompts for the writer to replace, never facts of a record, and its text is shown
// here as plain text. The server is the authority on every rule.
import { useEffect, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Eye, EyeOff, Pencil, Plus, Power, PowerOff, Users } from 'lucide-react';
import { narrativeTemplatesRoot } from '../../api/narrativeTemplates';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { NarrativeTemplateDialog } from '../../components/NarrativeTemplateDialog';
import { NarrativeTemplateItem } from '../../components/NarrativeTemplateItem';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import styles from '../../components/NarrativeTemplates.module.css';
import {
  createNarrativeTemplate,
  narrativeTemplatesQuery,
  setNarrativeTemplateActive,
  setNarrativeTemplateHidden,
  templateRolesQuery,
  updateNarrativeTemplate,
  type NarrativeTemplate,
  type TemplateRole,
} from './api';

/** The option for a template for the whole agency; no role's key is spelt so. */
const everybody = '-';

type Open = { kind: 'new' } | { kind: 'change' | 'roles'; template: NarrativeTemplate };

export function NarrativeTemplatesScreen() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canManage = hasPermission(user, Permissions.adminPicklists);
  const { data, error } = useQuery({ ...narrativeTemplatesQuery, enabled: canManage });
  const { data: roles, error: rolesError } = useQuery({ ...templateRolesQuery, enabled: canManage });
  const [open, setOpen] = useState<Open>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState<string>();

  useEffect(() => {
    document.title = 'Narrative templates — Authority Records';
  }, []);

  const refresh = () => queryClient.invalidateQueries({ queryKey: narrativeTemplatesRoot });
  const openDialog = (next: Open) => {
    setNotice(undefined);
    setProblem(undefined);
    setOpen(next);
  };
  const saved = async (message: string) => {
    setOpen(undefined);
    await refresh();
    setNotice(message);
  };
  const run = async (id: string, change: () => Promise<unknown>, done: string) => {
    if (busy) return;
    setNotice(undefined);
    setProblem(undefined);
    setBusy(id);
    try {
      await change();
      await refresh();
      setNotice(done);
    } catch (e) {
      setProblem(e);
      // Refused, what is shown may be out of date: the region switched it off, or a role was retired.
      await refresh();
    } finally {
      setBusy(undefined);
    }
  };
  const toggle = (t: NarrativeTemplate) =>
    run(
      t.id,
      () => setNarrativeTemplateActive(t.id, !t.isActive),
      t.isActive ? `"${t.name}" is switched off: writers are no longer offered it.` : `"${t.name}" is switched on.`,
    );
  const hide = (t: NarrativeTemplate) =>
    run(
      t.id,
      () => setNarrativeTemplateHidden(t.id, !t.hidden),
      t.hidden ? `"${t.name}" is offered in the agency again.` : `"${t.name}" is hidden from the agency's writers.`,
    );

  // One change at a time: a press that would be dropped is not offered.
  const isOtherBusy = (t: NarrativeTemplate) => busy !== undefined && busy !== t.id;

  const nameOf = (role: string) => roles?.find((r) => r.role === role)?.name ?? role;
  const hiddenFor = (t: NarrativeTemplate) =>
    t.hiddenForRoles.length > 0 && (
      <p className={styles.codes}>Hidden from: {t.hiddenForRoles.map(nameOf).join(', ')}</p>
    );
  const changeButtons = (t: NarrativeTemplate) => (
    <>
      <Button onPress={() => openDialog({ kind: 'change', template: t })}>
        <Pencil aria-hidden="true" />
        Change <span className="sr-only">{t.name}</span>
      </Button>
      <Button onPress={() => void toggle(t)} isPending={busy === t.id} isDisabled={isOtherBusy(t)}>
        {t.isActive ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
        {t.isActive ? 'Switch off' : 'Switch on'} <span className="sr-only">{t.name}</span>
      </Button>
    </>
  );
  const rolesButton = (t: NarrativeTemplate) =>
    roles && (
      <Button onPress={() => openDialog({ kind: 'roles', template: t })}>
        <Users aria-hidden="true" />
        Hide by role <span className="sr-only">{t.name}</span>
      </Button>
    );

  const own = data?.filter((t) => t.from === 'Agency') ?? [];
  const ofRoles = (data?.filter((t) => t.from === 'Role') ?? []).sort((a, b) =>
    (a.roleName ?? '').localeCompare(b.roleName ?? ''),
  );
  const regions = data?.filter((t) => t.from === 'Region') ?? [];

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Narrative templates"
        meta="Headings and prompts offered to a writer starting a narrative"
        actions={
          canManage && (
            <Button variant="primary" onPress={() => openDialog({ kind: 'new' })}>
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
      {canManage && !roles && rolesError && (
        <ProblemMessage error={rolesError} action="Could not load the roles a template can be for or be hidden from" />
      )}
      {!canManage ? (
        <p className={styles.note}>Your role cannot manage narrative templates.</p>
      ) : !data ? (
        error ? (
          <ProblemMessage error={error} action="Could not load the narrative templates" />
        ) : (
          <p role="status">Loading the narrative templates…</p>
        )
      ) : (
        <>
          <section aria-labelledby="templates-agency" className={styles.section}>
            <h2 id="templates-agency">For everybody in the agency</h2>
            {own.length === 0 ? (
              <p className={styles.note}>The agency has no narrative templates of its own yet.</p>
            ) : (
              <ul className={styles.list} aria-label="Templates for everybody in the agency">
                {own.map((t) => (
                  <NarrativeTemplateItem
                    key={t.id}
                    template={t}
                    state={t.isActive ? 'On' : 'Off'}
                    headingLevel={3}
                    notes={hiddenFor(t)}
                  >
                    {changeButtons(t)}
                    {rolesButton(t)}
                  </NarrativeTemplateItem>
                ))}
              </ul>
            )}
          </section>
          {ofRoles.length > 0 && (
            <section aria-labelledby="templates-roles" className={styles.section}>
              <h2 id="templates-roles">For one role</h2>
              <p className={styles.note}>
                Offered to the people of that role beside the agency&rsquo;s. Somebody with two roles has both roles&rsquo;
                templates.
              </p>
              <ul className={styles.list} aria-label="Templates for one role">
                {ofRoles.map((t) => (
                  <NarrativeTemplateItem
                    key={t.id}
                    template={t}
                    whose={`For ${t.roleName ?? t.role ?? 'a role'}`}
                    state={t.roleRetired ? 'Kept' : t.isActive ? 'On' : 'Off'}
                    headingLevel={3}
                    notes={
                      t.roleRetired && (
                        <p className={styles.codes}>
                          The role is retired. Nobody is offered this template, and it can&rsquo;t be changed until the role
                          is reinstated.
                        </p>
                      )
                    }
                  >
                    {!t.roleRetired && changeButtons(t)}
                  </NarrativeTemplateItem>
                ))}
              </ul>
            </section>
          )}
          {regions.length > 0 && (
            <section aria-labelledby="templates-region" className={styles.section}>
              <h2 id="templates-region">From the region</h2>
              <p className={styles.note}>
                The region writes these for all its agencies and may change them at any time. You can hide one here. The
                region&rsquo;s administrator sees that the agency hides it.
              </p>
              <ul className={styles.list} aria-label="Templates from the region">
                {regions.map((t) => (
                  <NarrativeTemplateItem
                    key={t.id}
                    template={t}
                    state={t.hidden ? 'Hidden from the agency' : 'Offered'}
                    headingLevel={3}
                    notes={!t.hidden && hiddenFor(t)}
                  >
                    <Button onPress={() => void hide(t)} isPending={busy === t.id} isDisabled={isOtherBusy(t)}>
                      {t.hidden ? <Eye aria-hidden="true" /> : <EyeOff aria-hidden="true" />}
                      {t.hidden ? 'Show' : 'Hide'} <span className="sr-only">{t.name}</span>
                    </Button>
                    {!t.hidden && rolesButton(t)}
                  </NarrativeTemplateItem>
                ))}
              </ul>
            </section>
          )}
        </>
      )}
      {(open?.kind === 'new' || open?.kind === 'change') && (
        <AgencyTemplateDialog
          template={open.kind === 'change' ? open.template : undefined}
          roles={roles}
          onCancel={() => setOpen(undefined)}
          onChangedMeanwhile={refresh}
          onSaved={(name) => saved(`"${name}" is saved.`)}
        />
      )}
      {open?.kind === 'roles' && roles && (
        <RolesDialog
          template={open.template}
          roles={roles}
          onCancel={() => setOpen(undefined)}
          onSaved={() => saved(`Who is offered "${open.template.name}" is saved.`)}
          onPartlySaved={refresh}
        />
      )}
    </>
  );
}

function AgencyTemplateDialog({
  template,
  roles,
  onCancel,
  onChangedMeanwhile,
  onSaved,
}: {
  template: NarrativeTemplate | undefined;
  /** Undefined while they load, or when they could not be read: then a new one is for everybody. */
  roles: TemplateRole[] | undefined;
  onCancel: () => void;
  onChangedMeanwhile: () => Promise<void>;
  onSaved: (name: string) => Promise<void>;
}) {
  const [role, setRole] = useState(everybody);
  return (
    <NarrativeTemplateDialog
      title={template ? `Change "${template.name}"` : 'New narrative template'}
      template={template}
      isChanged={role !== everybody}
      save={(body, edition) =>
        template
          ? updateNarrativeTemplate(template.id, { ...body, edition })
          : createNarrativeTemplate(role === everybody ? body : { ...body, role })
      }
      onCancel={onCancel}
      onChangedMeanwhile={onChangedMeanwhile}
      onSaved={onSaved}
      afterName={
        !template && (
          <SelectField
            label="For"
            help="Who is offered it."
            description="This can't be changed later."
            options={[
              { id: everybody, label: 'Everybody in the agency' },
              ...(roles ?? []).map((r) => ({ id: r.role, label: `The role ${r.name}` })),
            ]}
            selectedKey={role}
            onSelectionChange={setRole}
          />
        )
      }
    >
      <p className={styles.note}>
        Write headings and prompts in square brackets for the writer to replace. Do not put names, numbers or other facts of a
        real record in a template.
      </p>
      {template?.from === 'Role' && <p className={styles.note}>For the people of the role {template.roleName}.</p>}
    </NarrativeTemplateDialog>
  );
}

/** Which roles hide one template from their people. Each role is one change, so a failure part-way keeps those made. */
function RolesDialog({
  template,
  roles,
  onCancel,
  onSaved,
  onPartlySaved,
}: {
  template: NarrativeTemplate;
  roles: TemplateRole[];
  onCancel: () => void;
  onSaved: () => Promise<void>;
  onPartlySaved: () => Promise<void>;
}) {
  const [stored, setStored] = useState<string[]>(template.hiddenForRoles);
  const [hidden, setHidden] = useState<string[]>(template.hiddenForRoles);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const changed = roles.map((r) => r.role).filter((r) => stored.includes(r) !== hidden.includes(r));

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    if (changed.length === 0) {
      onCancel();
      return;
    }
    setBusy(true);
    setProblem(undefined);
    let now = stored;
    try {
      for (const role of changed) {
        const hide = hidden.includes(role);
        await setNarrativeTemplateHidden(template.id, hide, role);
        now = hide ? [...now, role] : now.filter((r) => r !== role);
      }
      await onSaved();
    } catch (err) {
      setStored(now);
      setProblem(err);
      await onPartlySaved();
    } finally {
      setBusy(false);
    }
  };

  return (
    <FormDialog isOpen title={`Hide "${template.name}" by role`} onCancel={() => !busy && onCancel()}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        <p className={styles.note}>
          Tick the roles whose people should not be offered it. Somebody with several roles is still offered it unless all of
          their roles hide it.
        </p>
        <fieldset className={styles.roles}>
          <legend>Hidden from</legend>
          {roles.map((r) => (
            <CheckboxField
              key={r.role}
              label={r.name}
              isSelected={hidden.includes(r.role)}
              onChange={(on) => setHidden((h) => (on ? [...h, r.role] : h.filter((x) => x !== r.role)))}
            />
          ))}
        </fieldset>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not save every role" />}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isPending={busy}>
            Save
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
