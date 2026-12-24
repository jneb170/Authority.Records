// A role of the agency's own (roadmap 1.3R PR 6, R1 and R3): a name, and what it starts with, usually a copy of a role there is.
// A copy is a grant: what the editor doesn't hold cannot be copied, so the screen asks the server which that is and offers the
// copy without it. The permissions themselves are edited on the role's own screen, once it is made.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { SelectField, TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { allRolesQuery, createRole, permissionCatalogQuery, refreshRoles, rolePreviewQuery } from './api';
import { notConfirmed, useConfirmedChange } from './ConfirmRestrictedAccessDialog';
import { roleServerFields } from './RoleDetailsDialog';
import { copyWithout, descriptionError, grantsOf, nameError, roleLimits, scopeName, toGrantList } from './roleEditor';
import { Breadcrumb } from './RoleScreen';
import { describe } from './roleWords';
import { serverErrors, type FieldErrors } from './structureForms';
import './roleNotice';
import styles from './roles.module.css';

/** The choice for a role that starts with nothing; no role has this key. */
const nothing = '-';

export function RoleNewScreen() {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const roles = useQuery(allRolesQuery);
  const catalog = useQuery(permissionCatalogQuery);
  const confirmed = useConfirmedChange(
    'The role opens restricted access, or a part of the system that is limited to some units. Whoever is given it will be able to:',
  );
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [from, setFrom] = useState<string>();
  const [errors, setErrors] = useState<FieldErrors<'name' | 'description' | 'from'>>({});
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const form = useRef<HTMLFormElement>(null);
  const focusInvalid = useFocusFirstInvalid(form);
  const done = useRef(false);
  const entered = name.trim() !== '' || description.trim() !== '' || from !== undefined;
  const blocker = useUnsavedGuard(entered, { shouldBlock: () => entered && !done.current });

  useEffect(() => {
    document.title = 'New role — Authority Records';
  }, []);

  const active = roles.data?.roles.filter((r) => !r.isRetired) ?? [];
  const source = active.find((r) => r.name === from);
  // Retired since it was chosen: a role is never made without what it was to start with.
  const gone = roles.data !== undefined && from !== undefined && from !== nothing && !source;
  // For no role yet, so the answer names everything the editor could not give, not only what it would widen.
  const preview = useQuery({
    ...rolePreviewQuery(null, source?.version ?? 0, source?.grants ?? []),
    enabled: source !== undefined,
  });
  const copy =
    source && catalog.data && preview.data ? copyWithout(catalog.data, grantsOf(source.grants), preview.data.cannotGrant) : undefined;
  const partial = copy !== undefined && copy.left.length + copy.narrowed.length > 0;

  const create = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = {
      name: nameError(name, false),
      description: descriptionError(description),
      from: from === undefined || gone ? 'Choose what the role starts with.' : undefined,
    };
    setErrors(found);
    setProblem(undefined);
    if (found.name ?? found.description ?? found.from) return focusInvalid();
    // Not before the screen could say what the copy leaves out.
    if (source && !copy) return;
    setBusy(true);
    try {
      const made = await confirmed.run((confirmRestrictedAccess) =>
        createRole({
          name: name.trim(),
          description: description.trim() || null,
          copyFrom: source?.name ?? null,
          // What the screen showed, not what the role copied may hold by now: a permission added to it meanwhile was seen by nobody.
          grants: copy ? toGrantList(copy.grants) : null,
          confirmRestrictedAccess,
        }),
      );
      if (made === notConfirmed) return;
      done.current = true;
      await refreshRoles(queryClient);
      await navigate({
        to: '/admin/roles/$role',
        params: { role: made.role },
        state: { roleNotice: `${name.trim()} is made. Nobody holds it, and it cannot be given to people yet: that comes with a later update.` },
      });
    } catch (err) {
      const refused = serverErrors(err, roleServerFields);
      if (refused && refused.other.length === 0) {
        setErrors(refused.fields);
        focusInvalid();
      } else setProblem(err);
      void refreshRoles(queryClient);
    } finally {
      setBusy(false);
    }
  };

  const loadError = roles.error ?? catalog.error;
  return (
    <>
      <Breadcrumb>New role</Breadcrumb>
      <PageHeader eyebrow="Administration" title="New role" meta="A role of the agency’s own" />
      {loadError ? (
        <ProblemMessage error={loadError} action="Could not load the roles" />
      ) : !roles.data || !catalog.data ? (
        <p role="status">Loading the roles…</p>
      ) : (
        <form ref={form} aria-label="New role" onSubmit={(e) => void create(e)} noValidate className={styles.form}>
          <TextField
            label="Name"
            isRequired
            value={name}
            onChange={setName}
            maxLength={roleLimits.name}
            error={errors.name}
          />
          <TextField
            label="Description"
            description="Optional."
            help="What the role is for. It shows wherever roles are listed or given."
            multiline
            rows={3}
            value={description}
            onChange={setDescription}
            maxLength={roleLimits.description}
            error={errors.description}
          />
          <SelectField
            label="Starts with"
            isRequired
            help="A copy starts with what that role grants now, and does not follow it afterwards. You choose its permissions once it is made."
            placeholder="Choose"
            options={[
              { id: nothing, label: 'Nothing' },
              ...active.map((r) => ({ id: r.name, label: `What ${r.displayName} grants` })),
            ]}
            selectedKey={from ?? null}
            onSelectionChange={setFrom}
            error={gone ? 'That role is not in use any more. Choose again.' : errors.from}
          />
          {preview.error && (
            <ProblemMessage error={preview.error} action="Could not work out what of that role you may copy" />
          )}
          {source && !copy && !preview.error && <p role="status">Checking what of {source.displayName} you may copy…</p>}
          {partial && (
            <StatusMessage kind="warning" title="The copy leaves something out">
              <p>
                You may give a role only what you hold yourself, with everything it needs, and not what one role alone may
                hold. The rest of {source?.displayName} is copied.
              </p>
              {copy.left.length > 0 && (
                <>
                  <p>Left out:</p>
                  <ul className={styles.bullets}>
                    {copy.left.map((p) => (
                      <li key={p}>{describe(catalog.data, p)}</li>
                    ))}
                  </ul>
                </>
              )}
              {copy.narrowed.length > 0 && (
                <>
                  <p>Copied with your own, narrower reach:</p>
                  <ul className={styles.bullets}>
                    {copy.narrowed.map((p) => (
                      <li key={p}>
                        {describe(catalog.data, p)} ({scopeName(copy.grants[p] ?? '').toLowerCase()})
                      </li>
                    ))}
                  </ul>
                </>
              )}
            </StatusMessage>
          )}
          {problem !== undefined && <ProblemMessage error={problem} action="Could not make the role" />}
          <div className={styles.actions}>
            <Button type="submit" variant="primary" isPending={busy} isDisabled={source !== undefined && !copy}>
              <Plus aria-hidden="true" />
              {partial ? 'Make the role without them' : 'Make the role'}
            </Button>
            <Button isDisabled={busy} onPress={() => void navigate({ to: '/admin/roles' })}>
              Cancel
            </Button>
          </div>
        </form>
      )}
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        The role is not made yet. Leaving discards what you entered.
      </ConfirmDialog>
      {confirmed.dialog}
    </>
  );
}
