// The fields an agency adds to its incident reports (roadmap 4.11, Documents/specs/4.11-added-fields.md, D2 and D4): the
// administrator's list, in the order they show on a report, with add, change, order, preview, switch on or off, and delete. It
// holds no case information, and says what is not built yet: no report shows a field before a later release. Names and lines of help
// are typed by administrators and shown as plain text. The server is the authority on every rule.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowDownUp, Eye, Pencil, Plus, PowerOff, Trash2 } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog, focusWhenPresent } from '../../components/focusAfterDialog';
import { FormDialog } from '../../components/FormDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { AddedFieldDialog } from './AddedFieldDialog';
import { AddedFieldOrderDialog } from './AddedFieldOrderDialog';
import { AddedFieldPreview } from './AddedFieldPreview';
import { factsOf, notYet } from './addedFields';
import { addedFieldCodes, addedFieldsQuery, deleteAddedField, setAddedFieldActive, type AddedField } from './api';
import styles from './addedFields.module.css';

/** `field` is the one a dialog was opened on, as it was then: the list may have moved on, or lost it, since. */
type Open = { kind: 'new' | 'order' } | { kind: 'change' | 'preview' | 'delete'; field: AddedField };

export function AddedFieldsScreen() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canManage = hasPermission(user, Permissions.adminConfig);
  const { data, error } = useQuery({ ...addedFieldsQuery, enabled: canManage });
  const [open, setOpen] = useState<Open>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState<string>();
  const heading = useRef<HTMLHeadingElement>(null);
  const list = useRef<HTMLUListElement>(null);

  useEffect(() => {
    document.title = 'Added fields — Authority Records';
  }, []);

  const refresh = () => queryClient.invalidateQueries({ queryKey: addedFieldsQuery.queryKey });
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

  const switchOff = async (field: AddedField) => {
    if (busy) return;
    setNotice(undefined);
    setProblem(undefined);
    setBusy(field.id);
    try {
      await setAddedFieldActive(field, false);
      await refresh();
      setNotice(`“${field.name}” is switched off.`);
      // The button pressed is gone: the keyboard stays with the field.
      focusWhenPresent(() => list.current?.querySelector<HTMLElement>(`[data-preview="${field.id}"]`));
    } catch (e) {
      setProblem(e);
      await refresh();
    } finally {
      setBusy(undefined);
    }
  };

  const remove = async (field: AddedField) => {
    setOpen(undefined);
    setBusy(field.id);
    try {
      await deleteAddedField(field);
      await refresh();
      setNotice(`“${field.name}” is deleted.`);
      focusAfterDialog(() => heading.current);
    } catch (e) {
      setProblem(e);
      await refresh();
      // While it was tried every Delete button was off, so the dialog had none to give the focus back to.
      focusAfterDialog(
        () => list.current?.querySelector<HTMLElement>(`[data-preview="${field.id}"]`) ?? heading.current,
      );
    } finally {
      setBusy(undefined);
    }
  };

  const fields = data?.fields ?? [];
  const isUnavailable = error instanceof ApiProblem && error.code === addedFieldCodes.unavailable;
  const opened = open && 'field' in open ? open.field : undefined;
  // The field as it is now; none once somebody deleted it.
  const chosen = opened && fields.find((f) => f.id === opened.id);
  const closeOnField = () => {
    setOpen(undefined);
    // The button that opened the dialog went with the field.
    if (!chosen) focusAfterDialog(() => heading.current);
  };
  const switchedOn = fields.filter((f) => f.isActive).length;

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Added fields"
        meta="Fields your agency adds to its incident reports"
        actions={
          data && (
            <>
              {fields.length > 1 && (
                <Button onPress={() => openDialog({ kind: 'order' })}>
                  <ArrowDownUp aria-hidden="true" />
                  Change the order
                </Button>
              )}
              <Button variant="primary" onPress={() => openDialog({ kind: 'new' })}>
                <Plus aria-hidden="true" />
                Add a field
              </Button>
            </>
          )
        }
      />
      <div className={styles.page}>
        {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
        {problem instanceof ApiProblem && problem.code === ProblemCodes.concurrency ? (
          <StatusMessage
            kind="error"
            title="Nothing was changed: somebody changed this field first"
            dismissible
            onDismiss={() => setProblem(undefined)}
          >
            The list shows it as it is now.
          </StatusMessage>
        ) : (
          problem !== undefined && (
            <ProblemMessage
              error={problem}
              action="Could not change the field"
              onDismiss={() => setProblem(undefined)}
            />
          )
        )}
        {!canManage ? (
          <p className={styles.note}>Your role cannot manage added fields.</p>
        ) : isUnavailable ? (
          <StatusMessage kind="info" title="Not available for this agency yet">
            <p>Fields of your own come with a later release, once public copies of a report can handle them.</p>
          </StatusMessage>
        ) : !data ? (
          error ? (
            <ProblemMessage error={error} action="Could not load the added fields" />
          ) : (
            <p role="status">Loading the added fields…</p>
          )
        ) : (
          <>
            <StatusMessage kind="info" title="Officers can't fill these in yet">
              <p>
                Filling them in on a report comes with a later release. For now you can add a field, try it and switch
                it on here, and no report shows or prints it.
              </p>
            </StatusMessage>
            <ul className={styles.rules}>
              <li>Use a field the report already has when there is one: state and FBI reports read only those.</li>
              <li>A field you add never goes into a state or FBI report.</li>
              <li>It is left out of a public copy until a records clerk includes it.</li>
              <li>Never put a person&rsquo;s name in a field&rsquo;s name or its line of help.</li>
            </ul>
            <section aria-labelledby="added-fields" className={styles.section}>
              <h2 id="added-fields" ref={heading} tabIndex={-1}>
                On incident reports
              </h2>
              {fields.length === 0 ? (
                <p className={styles.note}>
                  Your agency has added no fields yet. Say a citizen&rsquo;s online report comes with the internet
                  address it was sent from, and the report has no place for it: add &ldquo;Reporter&rsquo;s IP
                  address&rdquo;, about the reporting party.
                </p>
              ) : (
                <>
                  <p className={styles.note}>
                    In the order they show on a report. {switchedOn} of {fields.length} switched on; an agency can have
                    up to {data.maxActive} on and {data.maxFields} in all.
                  </p>
                  <ul ref={list} className={styles.list} aria-label="Added fields">
                    {fields.map((f) => (
                      <li key={f.id} className={styles.item}>
                        <div className={styles.heading}>
                          <h3>{f.name}</h3>
                          <span className={styles.state}>{f.isActive ? 'On' : 'Off'}</span>
                        </div>
                        {f.help && <p className={styles.facts}>{f.help}</p>}
                        <p className={`${styles.facts} ${styles.note}`}>{factsOf(f).join(' · ')}</p>
                        <div className={styles.actions}>
                          <Button data-preview={f.id} onPress={() => openDialog({ kind: 'preview', field: f })}>
                            <Eye aria-hidden="true" />
                            {f.isActive ? 'Preview' : 'Preview and switch on'} <span className="sr-only">{f.name}</span>
                          </Button>
                          <Button onPress={() => openDialog({ kind: 'change', field: f })}>
                            <Pencil aria-hidden="true" />
                            Change <span className="sr-only">{f.name}</span>
                          </Button>
                          {f.isActive && (
                            <Button
                              onPress={() => void switchOff(f)}
                              isPending={busy === f.id}
                              isDisabled={busy !== undefined && busy !== f.id}
                            >
                              <PowerOff aria-hidden="true" />
                              Switch off <span className="sr-only">{f.name}</span>
                            </Button>
                          )}
                          <Button
                            onPress={() => openDialog({ kind: 'delete', field: f })}
                            isDisabled={busy !== undefined}
                          >
                            <Trash2 aria-hidden="true" />
                            Delete <span className="sr-only">{f.name}</span>
                          </Button>
                        </div>
                      </li>
                    ))}
                  </ul>
                </>
              )}
            </section>
          </>
        )}
      </div>
      {data && (open?.kind === 'new' || open?.kind === 'change') && (
        // The field as it was when the dialog opened, not as it is now: one read again meanwhile must not change the edition it
        // saves over, and one deleted meanwhile must not take what was typed with it.
        <AddedFieldDialog
          field={opened}
          roles={data.roles}
          onCancel={opened ? closeOnField : () => setOpen(undefined)}
          onChangedMeanwhile={refresh}
          onSaved={(f) =>
            saved(
              opened ? `“${f.name}” is saved.` : `“${f.name}” is saved, switched off. Preview it, then switch it on.`,
            )
          }
        />
      )}
      {open?.kind === 'order' && (
        <AddedFieldOrderDialog
          fields={fields}
          onCancel={() => setOpen(undefined)}
          onChangedMeanwhile={refresh}
          onSaved={() => saved('The order of the fields is saved.')}
        />
      )}
      {open?.kind === 'preview' && (
        <PreviewDialog
          field={chosen ?? open.field}
          isGone={!chosen}
          onClose={closeOnField}
          onChangedMeanwhile={refresh}
          onSwitchedOn={(name) => saved(`“${name}” is switched on.`)}
        />
      )}
      <ConfirmDialog
        isOpen={open?.kind === 'delete'}
        // The field as it was asked about: one changed meanwhile is refused, not deleted unseen.
        title={`Delete “${opened?.name ?? ''}” for good?`}
        confirmLabel="Delete"
        onCancel={() => setOpen(undefined)}
        onConfirm={() => opened && void remove(opened)}
      >
        Nothing brings it back, and its name can be used again. No report has an answer in it. To keep it for later,
        switch it off instead.
      </ConfirmDialog>
    </>
  );
}

/** A saved field, looked at before it is switched on: always the field as it is now, which is the edition switched on. */
function PreviewDialog({
  field,
  isGone,
  onClose,
  onChangedMeanwhile,
  onSwitchedOn,
}: {
  field: AddedField;
  /** Somebody deleted it since the dialog opened: `field` is what it was. */
  isGone: boolean;
  onClose: () => void;
  onChangedMeanwhile: () => Promise<unknown>;
  onSwitchedOn: (name: string) => Promise<void>;
}) {
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const isStale = problem instanceof ApiProblem && problem.code === ProblemCodes.concurrency;
  const refusal =
    problem instanceof ApiProblem && problem.code === ProblemCodes.validation
      ? Object.values(problem.problem.errors ?? {})[0]?.[0]
      : undefined;

  const switchOn = async () => {
    if (busy) return;
    setBusy(true);
    setProblem(undefined);
    try {
      await setAddedFieldActive(field, true);
      await onSwitchedOn(field.name);
    } catch (e) {
      setProblem(e);
      await onChangedMeanwhile();
    } finally {
      setBusy(false);
    }
  };

  return (
    <FormDialog isOpen title={`Preview “${field.name}”`} onCancel={() => !busy && onClose()}>
      <div className={styles.dialogForm}>
        <AddedFieldPreview
          field={{ ...field, aboutRoleName: field.aboutRole ? (field.aboutRoleName ?? field.aboutRole) : undefined }}
        />
        {notYet(field).map((line) => (
          <p key={line} className={styles.note}>
            {line}
          </p>
        ))}
        {isGone ? (
          <StatusMessage kind="error" title="This field is no longer there">
            Somebody deleted it, so it can&rsquo;t be switched on.
          </StatusMessage>
        ) : isStale ? (
          <StatusMessage kind="error" title="Not switched on: somebody changed this field">
            This is the field as it is now. Look at it again, then switch it on.
          </StatusMessage>
        ) : refusal ? (
          <StatusMessage kind="error" title="Not switched on">
            {refusal}
          </StatusMessage>
        ) : (
          problem !== undefined && <ProblemMessage error={problem} action="Could not switch the field on" />
        )}
      </div>
      <div className={styles.dialogActions}>
        <Button onPress={onClose} isDisabled={busy}>
          Close
        </Button>
        {!field.isActive && !isGone && (
          <Button variant="primary" onPress={() => void switchOn()} isPending={busy}>
            Switch on
          </Button>
        )}
      </div>
    </FormDialog>
  );
}
