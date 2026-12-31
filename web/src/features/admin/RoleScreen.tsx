// One role of the agency (roadmap 1.3R PR 6): what it grants, what that lets somebody do, how it stands to its default, and its
// name. A change is gathered on the screen and saved whole, against the version it was made on: a role somebody else changed
// meanwhile is never written over unseen (R6). Before a save that takes away what the editor could not give back it says so,
// naming who could (R19); one that opens restricted access asks (R10). Beside it, who holds the role (PR 7). The server decides
// everything else, and words it. Whoever reviews access, and edits no role, reads it on RoleReview.tsx.
import { useEffect, useMemo, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { Archive, ArchiveRestore, Pencil, Save, Undo2 } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StickyActions } from '../../components/StickyActions';
import { focusIfLost } from '../../components/focusAfterDialog';
import { StatusMessage } from '../../components/StatusMessage';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { NotFoundScreen } from '../../layout/NotFoundScreen';
import {
  acceptRoleDefaults,
  allRolesQuery,
  permissionCatalogQuery,
  refreshRoles,
  reinstateRole,
  resetRole,
  retireRole,
  roleSettingsQuery,
  setRoleGrants,
  type AgencyRole,
  type PermissionEntry,
} from './api';
import { CannotGiveBack } from './CannotGiveBack';
import { notConfirmed, useConfirmedChange } from './ConfirmRestrictedAccessDialog';
import { listOf } from './ModulesScreen';
import { PendingDefaults } from './PendingDefaults';
import { DifferenceLists, RoleComparison } from './RoleComparison';
import { RoleDetailsDialog } from './RoleDetailsDialog';
import {
  adminRole,
  cannotGiveBack,
  changesOver,
  differences,
  edited,
  grantsOf,
  isCustom,
  stillChanging,
  toGrantList,
  type GrantChanges,
  type Lost,
} from './roleEditor';
import { RoleGrantEditor } from './RoleGrantEditor';
import { RoleBadges, RolesBreadcrumb } from './RoleBadges';
import { RoleHolders } from './RoleHolders';
import { RolePreview } from './RolePreview';
import { RoleReview } from './RoleReview';
import { count, describe } from './roleWords';
import './roleNotice';
import styles from './roles.module.css';

export function RoleScreen({ roleKey }: { roleKey: string }) {
  const user = useCurrentUser();
  return !hasPermission(user, Permissions.adminRoles) && hasPermission(user, Permissions.auditRead) ? (
    <RoleReview roleKey={roleKey} />
  ) : (
    <EditedRole roleKey={roleKey} />
  );
}

function EditedRole({ roleKey }: { roleKey: string }) {
  const roles = useQuery(allRolesQuery);
  const catalog = useQuery(permissionCatalogQuery);
  const role = roles.data?.roles.find((r) => r.name === roleKey);
  const title = role?.displayName ?? 'Role';

  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  if (roles.data && !role) return <NotFoundScreen />;
  if (role && roles.data && catalog.data)
    return <RoleEditor role={role} roles={roles.data.roles} catalog={catalog.data} />;
  const error = roles.error ?? catalog.error;
  return (
    <>
      <RolesBreadcrumb>{title}</RolesBreadcrumb>
      <PageHeader eyebrow="Administration" title={title} />
      {error ? <ProblemMessage error={error} action="Could not load the role" /> : <p role="status">Loading the role…</p>}
    </>
  );
}

/** A question asked before a change, about the role at a `version`: what it says is true of that one only. */
type Question =
  | { kind: 'save'; version: number; lost: Lost[] }
  | { kind: 'reset'; version: number; lost: Lost[] }
  | { kind: 'retire'; version: number };

function RoleEditor({
  role: latest,
  roles,
  catalog,
}: {
  /** The role as last read. */
  role: AgencyRole;
  roles: readonly AgencyRole[];
  catalog: readonly PermissionEntry[];
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const confirmed = useConfirmedChange(
    'This opens restricted access, or a part of the system that is limited to some units. Everyone who holds the role will be able to:',
  );
  const [changes, setChanges] = useState<GrantChanges>({});
  // The role the changes were begun on, kept while there are any: they are saved against its version, so what somebody else
  // saves meanwhile is never lost unseen.
  const [base, setBase] = useState<AgencyRole>();
  const [question, setQuestion] = useState<Question>();
  const [naming, setNaming] = useState(false);
  // The permissions somebody else changed too, whose change stands over the editor's own.
  const [overruled, setOverruled] = useState<string[]>([]);
  const [busy, setBusy] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  // Left by the new-role screen in the history entry's state: said once.
  const made = useRouterState({ select: (s) => s.location.state.roleNotice });
  const [notice, setNotice] = useState(made);
  useEffect(() => {
    if (made) void navigate({ to: '/admin/roles/$role', params: { role: latest.name }, state: {}, replace: true });
  }, [made, latest.name, navigate]);

  const role = base ?? latest;
  const saved = useMemo(() => grantsOf(role.grants), [role]);
  const unsaved = Object.keys(changes).length;
  const dirty = unsaved > 0;
  const now = useMemo(() => edited(saved, changes), [saved, changes]);
  const asPreviewed = useMemo(() => (dirty ? toGrantList(now) : null), [dirty, now]);
  const changedMeanwhile = busy === undefined && base !== undefined && latest.version !== base.version;
  // The role was saved meanwhile, so the question no longer says what would happen: it closes, and the screen says why.
  const overtaken = question !== undefined && question.version !== latest.version;
  const asking = overtaken ? undefined : question;
  // Somebody else's version is shown before anything more is asked of the role: the server would refuse it.
  const waits = busy !== undefined || changedMeanwhile;
  const custom = isCustom(role);
  const mine = user.roles.includes(role.name);
  const roleName = (key: string) => roles.find((r) => r.name === key)?.displayName ?? key;
  const blocker = useUnsavedGuard(dirty);

  /** Takes changes over the role they are made to; none left, and the screen follows the role as it is read again. */
  const change = (over: AgencyRole, next: GrantChanges) => {
    setBase(Object.keys(next).length > 0 ? over : undefined);
    setChanges(next);
  };

  /** The changes not saved, over the newest version, somebody else's. A role retired meanwhile takes no change. */
  const showNewest = () => {
    const over = changesOver(saved, grantsOf(latest.grants), changes);
    change(latest, latest.isRetired ? {} : over.changes);
    setOverruled(latest.isRetired ? [] : over.overruled);
    setQuestion(undefined);
    focusIfLost(() => document.querySelector<HTMLElement>('[data-page-heading]'));
  };

  /**
   * Makes a change to the role, and `after` it is made and the role is read again. The screen waits for both: until then the
   * role shown is behind, which is not somebody else's doing.
   */
  const run = async (
    what: string,
    action: string,
    send: (confirmRestrictedAccess: boolean) => Promise<{ version: number }>,
    after: (done: { version: number }) => string,
  ) => {
    if (busy) return;
    setQuestion(undefined);
    setOverruled([]);
    setNotice(undefined);
    setProblem(undefined);
    setBusy(what);
    try {
      const done = await confirmed.run(send);
      if (done === notConfirmed) return;
      await refreshRoles(queryClient);
      setNotice(after(done));
      // The button pressed often goes with what it changed; the notice is under the heading.
      focusIfLost(() => document.querySelector<HTMLElement>('[data-page-heading]'));
    } catch (error) {
      setProblem({ error, action });
      // What the screen shows may be why: somebody changed the role since it was read.
      void refreshRoles(queryClient);
    } finally {
      setBusy(undefined);
    }
  };

  /** After a change that is not the grants being edited: those stay, over the role as this change left it. */
  const keepEditing = ({ version }: { version: number }) => {
    const read = queryClient.getQueryData(allRolesQuery.queryKey)?.roles.find((r) => r.name === role.name);
    // Another version is somebody else's change: the warning says so, and the editor decides.
    if (dirty && !changedMeanwhile && read?.version === version) change(read, stillChanging(grantsOf(read.grants), changes));
  };

  const sendGrants = () =>
    run(
      'save',
      `Could not save ${role.displayName}`,
      (confirmRestrictedAccess) =>
        setRoleGrants(role.name, { grants: toGrantList(now), expectedVersion: role.version, confirmRestrictedAccess }),
      () => {
        change(role, {});
        return `${role.displayName} is saved. The change applies now to everyone who holds it.`;
      },
    );
  const save = () => {
    const lost = cannotGiveBack(catalog, roles, role, now);
    if (lost.length > 0) setQuestion({ kind: 'save', version: role.version, lost });
    else void sendGrants();
  };

  const defaults = grantsOf(role.defaultGrants);
  const reset = () =>
    run(
      'reset',
      `Could not reset ${role.displayName}`,
      (confirmRestrictedAccess) => resetRole(role.name, { expectedVersion: role.version, confirmRestrictedAccess }),
      () => {
        change(role, {});
        return custom
          ? `${role.displayName} has what the default gives.`
          : `${role.displayName} follows the default again.`;
      },
    );

  const accept = (permissions: string[]) =>
    run(
      'accept',
      'Could not accept what is new in the default',
      (confirmRestrictedAccess) =>
        acceptRoleDefaults(role.name, { permissions, expectedVersion: role.version, confirmRestrictedAccess }),
      (done) => {
        keepEditing(done);
        return `${role.displayName} now has ${listOf(permissions.map((p) => `“${describe(catalog, p)}”`))}.`;
      },
    );

  const retire = () =>
    run(
      'retire',
      `Could not retire ${role.displayName}`,
      () => retireRole(role.name, { expectedVersion: role.version }),
      () => {
        change(role, {});
        return `${role.displayName} is retired. It is kept, and can be reinstated.`;
      },
    );

  const reinstate = () =>
    run(
      'reinstate',
      `Could not reinstate ${role.displayName}`,
      (confirmRestrictedAccess) => reinstateRole(role.name, { expectedVersion: role.version, confirmRestrictedAccess }),
      () => `${role.displayName} is reinstated, with what it granted before.`,
    );

  return (
    <>
      <RolesBreadcrumb>{role.displayName}</RolesBreadcrumb>
      <PageHeader
        eyebrow="Administration"
        title={role.displayName}
        {...(role.description ? { meta: role.description } : {})}
        actions={
          <>
            <Button isDisabled={busy !== undefined} onPress={() => setNaming(true)}>
              <Pencil aria-hidden="true" />
              Name and description
            </Button>
            {role.isRetired ? (
              <Button isPending={busy === 'reinstate'} isDisabled={busy !== undefined} onPress={() => void reinstate()}>
                <ArchiveRestore aria-hidden="true" />
                Reinstate
              </Button>
            ) : (
              role.name !== adminRole && (
                <Button isDisabled={waits} onPress={() => setQuestion({ kind: 'retire', version: role.version })}>
                  <Archive aria-hidden="true" />
                  Retire
                </Button>
              )
            )}
          </>
        }
      />
      <div className={styles.sections}>
        <RoleBadges role={role} />
        {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
        {problem && (
          <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
        )}
        {role.isRetired && (
          <StatusMessage kind="info" title="This role is retired">
            It grants nothing and is offered nowhere. It keeps what it granted, which it has again once it is reinstated.
          </StatusMessage>
        )}
        {mine && !role.isRetired && (
          <StatusMessage kind="info">You hold this role, so a change here changes what you can do yourself.</StatusMessage>
        )}
        {latest.notice && <StatusMessage kind="warning">{latest.notice}</StatusMessage>}
        <UnopenedSettings role={role} />
        {changedMeanwhile && (
          <StatusMessage
            kind="warning"
            title={latest.isRetired ? 'Somebody else retired this role meanwhile' : 'Somebody else changed this role meanwhile'}
            actions={<Button onPress={showNewest}>Show the newest version</Button>}
          >
            {latest.isRetired
              ? 'A retired role takes no change, so the changes you have not saved are dropped once you show it.'
              : 'Your changes are kept, and are made to the newest version once you show it, except to a permission they changed too. Look them over before you save.'}
          </StatusMessage>
        )}
        {overtaken && !changedMeanwhile && (
          <StatusMessage
            kind="warning"
            title="Somebody else changed this role meanwhile"
            dismissible
            onDismiss={() => setQuestion(undefined)}
          >
            {question.kind === 'reset' ? 'It was not reset' : 'It was not retired'}. This is the role as they left it.
          </StatusMessage>
        )}
        {overruled.length > 0 && (
          <StatusMessage
            kind="warning"
            title="Somebody else’s change stands"
            dismissible
            onDismiss={() => setOverruled([])}
          >
            They changed {listOf(overruled.map((p) => `“${describe(catalog, p)}”`))} too, so yours is not among the changes any
            more. Make it again if it is still right.
          </StatusMessage>
        )}
        <div className={styles.columns}>
          <div className={styles.sections}>
            {!role.isRetired && (
              <PendingDefaults
                role={role}
                catalog={catalog}
                isBusy={waits}
                onAccept={(permissions) => void accept(permissions)}
              />
            )}
            {!role.isRetired && (
              <section aria-labelledby="role-grants" className={styles.panel}>
                <RoleGrantEditor
                  role={role}
                  catalog={catalog}
                  changes={changes}
                  roleName={roleName}
                  isDisabled={busy !== undefined}
                  onChange={(next) => {
                    setNotice(undefined);
                    change(role, next);
                  }}
                />
                {dirty && (
                  <StickyActions>
                    <div className={styles.saveBar}>
                      <p role="status">
                        {count(unsaved, 'change')} not saved.
                        {role.pending.length > 0 && ' Accept what is new in the default first: saving takes it off that list.'}
                      </p>
                      <Button
                        isDisabled={busy !== undefined}
                        onPress={() => {
                          change(role, {});
                          focusIfLost(() => document.getElementById('role-grants'));
                        }}
                      >
                        <Undo2 aria-hidden="true" />
                        Discard
                      </Button>
                      <Button
                        variant="primary"
                        isPending={busy === 'save'}
                        // Never over somebody else's change: the newest version is shown first.
                        isDisabled={waits}
                        onPress={save}
                      >
                        <Save aria-hidden="true" />
                        Save
                      </Button>
                    </div>
                  </StickyActions>
                )}
              </section>
            )}
            <RoleComparison
              role={role}
              catalog={catalog}
              baseName={role.basedOn === null ? undefined : roleName(role.basedOn)}
              isBusy={waits}
              {...(role.isRetired
                ? {}
                : {
                    onReset: () =>
                      setQuestion({
                        kind: 'reset',
                        version: role.version,
                        lost: cannotGiveBack(catalog, roles, role, defaults),
                      }),
                  })}
            />
          </div>
          <div className={styles.sections}>
            <RoleHolders roleKey={role.name} reader="manager" />
            <RolePreview role={role} grants={asPreviewed} catalog={catalog} />
          </div>
        </div>
      </div>

      <ConfirmDialog
        isOpen={asking?.kind === 'save'}
        title={`Take this away from ${role.displayName}?`}
        confirmLabel="Take it away and save"
        announceBody
        onCancel={() => setQuestion(undefined)}
        onConfirm={() => void sendGrants()}
      >
        {asking?.kind === 'save' && <CannotGiveBack role={role} lost={asking.lost} after={now} catalog={catalog} />}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={asking?.kind === 'reset'}
        title={`Reset ${role.displayName} to the default?`}
        confirmLabel="Reset"
        announceBody
        onCancel={() => setQuestion(undefined)}
        onConfirm={() => void reset()}
      >
        {asking?.kind === 'reset' && (
          <>
            <p>
              {custom
                ? 'The role is given what the default gives now. It still does not follow it.'
                : 'The role then follows the default again, and gets what an update adds to it.'}
              {dirty && ' The changes you have not saved are dropped.'}
            </p>
            <DifferenceLists
              catalog={catalog}
              changes={differences(catalog, saved, defaults)}
              words={{ added: 'It gets', removed: 'It loses', rescoped: 'Its reach changes' }}
            />
            {asking.lost.length > 0 && (
              <CannotGiveBack role={role} lost={asking.lost} after={defaults} catalog={catalog} />
            )}
          </>
        )}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={asking?.kind === 'retire'}
        title={`Retire ${role.displayName}?`}
        confirmLabel="Retire"
        onCancel={() => setQuestion(undefined)}
        onConfirm={() => void retire()}
      >
        <p>
          It then grants nothing and cannot be given to anybody. It is kept with its history, and can be reinstated. A role
          somebody still holds, or a setting still names, is not retired.
          {dirty && ' The changes you have not saved are dropped.'}
        </p>
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        The changes to this role are not saved. Leaving discards them.
      </ConfirmDialog>
      {naming && (
        <RoleDetailsDialog
          role={latest}
          onCancel={() => setNaming(false)}
          onRefused={() => void refreshRoles(queryClient)}
          onSaved={async (done) => {
            setProblem(undefined);
            // As `run` does: until the role is read again it is behind, which is nobody else's doing.
            setBusy('name');
            try {
              await refreshRoles(queryClient);
              keepEditing(done);
            } finally {
              setBusy(undefined);
            }
            setNaming(false);
            setNotice('The name and description are saved.');
          }}
        />
      )}
      {confirmed.dialog}
    </>
  );
}

/** A setting given to the role (Settings by role) that names a screen the role does not open, so it is passed over. */
function UnopenedSettings({ role }: { role: AgencyRole }) {
  const { data } = useQuery(roleSettingsQuery);
  if (role.isRetired) return null;
  const unopened = (data?.settings ?? []).flatMap((setting) => {
    const given = setting.roles.find((r) => r.role === role.name);
    if (!given?.ownValue || given.canOpen) return [];
    const label = setting.choices.find((c) => c.code === given.ownValue)?.label ?? given.ownValue;
    return [`${setting.title} (${label})`];
  });
  if (unopened.length === 0) return null;
  return (
    <StatusMessage kind="warning" title="A setting of this role is passed over">
      {listOf(unopened)} {unopened.length === 1 ? 'names a screen' : 'name screens'} this role does not open. Give it the
      permission, or change it on <Link to="/admin/roles/settings">Settings by role</Link>.
    </StatusMessage>
  );
}
