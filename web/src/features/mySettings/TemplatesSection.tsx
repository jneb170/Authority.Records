// A person's own narrative templates (roadmap 3.11 PR 13b, D32): theirs to add, change and delete, offered to nobody else, and the
// ones they are given by their roles, their agency and its region, which they can take off their own list. For whoever writes
// records; anyone else has no narrative to start and is shown nothing. A template of one's own is where facts of a real report are
// likeliest to be pasted, and no court order's search reaches one, so the form says so.
import { useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Eye, EyeOff, Pencil, Plus, Trash2 } from 'lucide-react';
import { narrativeTemplatesRoot } from '../../api/narrativeTemplates';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { NarrativeTemplateDialog } from '../../components/NarrativeTemplateDialog';
import { NarrativeTemplateItem } from '../../components/NarrativeTemplateItem';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import templateStyles from '../../components/NarrativeTemplates.module.css';
import {
  createMyNarrativeTemplate,
  deleteMyNarrativeTemplate,
  hideNarrativeTemplateFromMe,
  myNarrativeTemplatesQuery,
  updateMyNarrativeTemplate,
  type MyNarrativeTemplate,
} from './templatesApi';
import styles from './mySettings.module.css';

const isGone = (e: unknown) => e instanceof ApiProblem && e.code === ProblemCodes.notFound;

function whose({ from, roleName }: MyNarrativeTemplate) {
  if (from === 'Role') return roleName ? `From your role ${roleName}` : 'From your role';
  return from === 'Region' ? 'From the region' : 'From your agency';
}

export function TemplatesSection() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const writes = hasPermission(user, Permissions.recordsWrite);
  const { data, error } = useQuery({ ...myNarrativeTemplatesQuery, enabled: writes });
  const [editing, setEditing] = useState<MyNarrativeTemplate | 'new'>();
  const [deleting, setDeleting] = useState<MyNarrativeTemplate>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const [busy, setBusy] = useState<string>();
  const heading = useRef<HTMLHeadingElement>(null);
  if (!writes) return null;

  const refresh = () => queryClient.invalidateQueries({ queryKey: narrativeTemplatesRoot });
  const edit = (template: MyNarrativeTemplate | 'new') => {
    setNotice(undefined);
    setProblem(undefined);
    setEditing(template);
  };
  /** Whether the list is now as was asked, by this change or by one before it. */
  const run = async (t: MyNarrativeTemplate, change: () => Promise<unknown>, done: string, gone: string, action: string) => {
    if (busy) return false;
    setNotice(undefined);
    setProblem(undefined);
    setBusy(t.id);
    try {
      await change();
      await refresh();
      setNotice(done);
      return true;
    } catch (e) {
      if (isGone(e)) {
        await refresh();
        setNotice(gone);
        return true;
      }
      setProblem({ error: e, action });
      return false;
    } finally {
      setBusy(undefined);
    }
  };
  const remove = async (t: MyNarrativeTemplate) => {
    setDeleting(undefined);
    const isGoneNow = await run(
      t,
      () => deleteMyNarrativeTemplate(t.id),
      `"${t.name}" is deleted.`,
      `"${t.name}" was deleted already.`,
      'Could not delete the template',
    );
    // The button that asked went with the template; after a failure both are still there, and the focus is back on the button.
    if (isGoneNow) focusAfterDialog(() => heading.current);
  };
  const hide = (t: MyNarrativeTemplate) =>
    run(
      t,
      () => hideNarrativeTemplateFromMe(t.id, !t.hidden),
      t.hidden ? `"${t.name}" is back on your list.` : `"${t.name}" is off your list. Everybody else keeps it.`,
      `You are no longer given "${t.name}".`,
      'Could not change your list',
    );

  // One change at a time: a press that would be dropped is not offered.
  const isOtherBusy = (t: MyNarrativeTemplate) => busy !== undefined && busy !== t.id;

  const own = data?.templates.filter((t) => t.from === 'User') ?? [];
  const given = data?.templates.filter((t) => t.from !== 'User') ?? [];
  const hiddenCount = given.filter((t) => t.hidden).length;
  const canKeep = data !== undefined && data.ownAllowed && data.canSave;
  // Without it the writer's list is refused whole, their own with it.
  const isOffered = hasPermission(user, Permissions.picklistRead);
  const changing = editing === 'new' ? undefined : editing;

  return (
    <section aria-labelledby="my-templates" className={styles.section}>
      <h2 id="my-templates" ref={heading} tabIndex={-1}>
        Narrative templates
      </h2>
      <p className={styles.note}>
        Headings and prompts you can start a narrative from. Your own are offered to you alone, in every agency you work in that
        allows them.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem && (
        <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
      )}
      {!data ? (
        error ? (
          <ProblemMessage error={error} action="Could not load your narrative templates" />
        ) : (
          <p role="status">Loading your narrative templates…</p>
        )
      ) : (
        <>
          {!data.canSave ? (
            <p className={styles.note}>
              This demo account is shared by several visitors, so it keeps no templates of its own and hides none.
            </p>
          ) : !data.ownAllowed ? (
            <p className={styles.note}>
              Your agency does not let people keep templates of their own.
              {own.length > 0 && ' Those you have are kept and not offered here. You can read and delete them.'}
            </p>
          ) : (
            !isOffered && (
              <p className={styles.note}>Your role is offered no templates in this agency, so yours are not offered here either.</p>
            )
          )}
          {own.length > 0 ? (
            <ul className={templateStyles.list} aria-label="Your own templates">
              {own.map((t) => (
                <NarrativeTemplateItem
                  key={t.id}
                  template={t}
                  state={data.ownAllowed && isOffered ? 'Yours' : 'Yours, not offered here'}
                  headingLevel={3}
                >
                  {canKeep && (
                    <Button onPress={() => edit(t)}>
                      <Pencil aria-hidden="true" />
                      Change <span className="sr-only">{t.name}</span>
                    </Button>
                  )}
                  {data.canSave && (
                    <Button onPress={() => setDeleting(t)} isPending={busy === t.id} isDisabled={isOtherBusy(t)}>
                      <Trash2 aria-hidden="true" />
                      Delete <span className="sr-only">{t.name}</span>
                    </Button>
                  )}
                </NarrativeTemplateItem>
              ))}
            </ul>
          ) : (
            canKeep && <p className={styles.note}>You have no templates of your own yet.</p>
          )}
          {canKeep && (
            <div className={styles.actions}>
              <Button onPress={() => edit('new')}>
                <Plus aria-hidden="true" />
                New template
              </Button>
            </div>
          )}
          {given.length > 0 && (
            <details className={templateStyles.given}>
              <summary>
                Templates you are given ({given.length}
                {hiddenCount > 0 && `, ${hiddenCount} hidden`})
              </summary>
              <p className={styles.note}>
                Hiding one takes it off your own list only. You can bring it back here.
              </p>
              <ul className={templateStyles.list} aria-label="Templates you are given">
                {given.map((t) => (
                  <NarrativeTemplateItem
                    key={t.id}
                    template={t}
                    whose={whose(t)}
                    state={t.hidden ? 'Hidden from your list' : 'Offered to you'}
                    headingLevel={3}
                  >
                    {data.canSave && (
                      <Button onPress={() => void hide(t)} isPending={busy === t.id} isDisabled={isOtherBusy(t)}>
                        {t.hidden ? <Eye aria-hidden="true" /> : <EyeOff aria-hidden="true" />}
                        {t.hidden ? 'Show' : 'Hide'} <span className="sr-only">{t.name}</span>
                      </Button>
                    )}
                  </NarrativeTemplateItem>
                ))}
              </ul>
            </details>
          )}
        </>
      )}
      {editing && (
        <NarrativeTemplateDialog
          title={changing ? `Change "${changing.name}"` : 'New template of your own'}
          // One's own always comes with its edition; only the ones given have none.
          template={changing && { ...changing, edition: changing.edition ?? 0 }}
          save={(body, edition) =>
            changing ? updateMyNarrativeTemplate(changing.id, { ...body, edition }) : createMyNarrativeTemplate(body)
          }
          onCancel={() => setEditing(undefined)}
          onChangedMeanwhile={refresh}
          onSaved={async (name) => {
            setEditing(undefined);
            await refresh();
            setNotice(`"${name}" is saved.`);
          }}
        >
          <StatusMessage kind="warning" title="No facts of a real report">
            Write headings and prompts only, such as [how entry was made]. Leave out names, dates of birth, addresses, plates and
            case numbers. If a court orders a record sealed or destroyed, nobody looks for it here.
          </StatusMessage>
        </NarrativeTemplateDialog>
      )}
      <ConfirmDialog
        isOpen={deleting !== undefined}
        title="Delete this template?"
        confirmLabel="Delete"
        onCancel={() => setDeleting(undefined)}
        onConfirm={() => deleting && void remove(deleting)}
      >
        {deleting && `"${deleting.name}" is deleted for good. Narratives already written from it do not change.`}
      </ConfirmDialog>
    </section>
  );
}
