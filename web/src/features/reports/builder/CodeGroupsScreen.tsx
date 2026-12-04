// Agency code groups (D26; spec "The custom report builder (1.28)"): a named list of NIBRS offense codes ("Our Part 1",
// "Quality of life") or, in Texas, of DPS offense codes, that a custom report's code group filter and rows use. They
// never change a standard report. Shared like reports: private by default, with units, or with the agency. The owner
// (reports.build) changes, shares and deletes a group; an administrator (admin.config) may make any group private or
// delete it. The codes are checked by the server (Review "PR 7", item 8): a code it does not know is a 400 under Codes.
import { useEffect, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ArrowLeft, Pencil, Plus, Share2, Trash2 } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { ApiProblem, ProblemCodes } from '../../../api/problems';
import { displayNamesQuery } from '../../../api/users';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { FormDialog } from '../../../components/FormDialog';
import { SelectField, TextField } from '../../../components/fields';
import { PageHeader } from '../../../components/PageHeader';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { reportCatalogQuery } from '../api';
import { unitsQuery } from '../StandardReportScreen';
import {
  builderKeys,
  codeGroupsQuery,
  createCodeGroup,
  deleteCodeGroup,
  shareCodeGroup,
  updateCodeGroup,
  type CodeGroup,
  type CodeGroupKind,
} from './api';
import { changedOn, describeSharing } from './BuilderScreen';
import { limits, typedValues } from './definition';
import { ShareDialog } from './dialogs';
import styles from './builder.module.css';
import reportStyles from '../reports.module.css';

/** ReportCodeGroups (Modules.Records.Domain/Common/SavedReports.cs): a group's name and codes. */
const groupLimits = { nameMaxLength: 100, maxCodes: 150 } as const;

const kindLabels: Record<CodeGroupKind, string> = {
  Nibrs: 'NIBRS offense codes',
  DpsOffense: 'Texas DPS offense codes',
};

export function CodeGroupsScreen() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canBuild = hasPermission(user, Permissions.reportsBuild);
  const { data: settings } = useAgencySettings();
  const { data, error } = useQuery(codeGroupsQuery);
  const { data: catalog } = useQuery(reportCatalogQuery);
  const { data: unitList } = useQuery({ ...unitsQuery, enabled: hasPermission(user, Permissions.configRead) });
  const units = unitList?.map((u) => ({ id: u.id, label: u.name }));
  const others = [...(data?.sharedWithMe ?? []), ...(data?.others ?? [])];
  const { data: names } = useQuery({
    ...displayNamesQuery(others.map((g) => g.ownerUserId)),
    enabled: hasPermission(user, Permissions.recordsRead) && others.length > 0,
  });
  // DPS groups are offered where the catalog has a DPS field, i.e. a Texas agency (D44).
  const texas = !!catalog?.sources.some((s) => s.fields.some((f) => f.key === 'dps-code'));
  const [editing, setEditing] = useState<CodeGroup | 'new' | null>(null);
  const [sharing, setSharing] = useState<CodeGroup | null>(null);
  const [deleting, setDeleting] = useState<CodeGroup | null>(null);
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();

  useEffect(() => {
    document.title = 'Code groups — Authority Records';
  }, []);

  const refresh = () => queryClient.invalidateQueries({ queryKey: builderKeys.codeGroups });
  // A group changed meanwhile: its dialog closes, the refusal is said, and the list is read again, so a second try
  // starts from the newest version.
  const stale = async (e: unknown) => {
    setEditing(null);
    setSharing(null);
    setProblem(e);
    await refresh();
  };
  const remove = async (group: CodeGroup) => {
    setDeleting(null);
    setProblem(undefined);
    try {
      await deleteCodeGroup(group.id, group.version);
      await refresh();
      setNotice(`"${group.name}" was deleted. Reports that filter on it no longer run until it is taken out of them.`);
    } catch (e) {
      setProblem(e);
      if (isStale(e)) await refresh();
    }
  };

  const section = (id: string, heading: string, groups: CodeGroup[]) =>
    groups.length > 0 && (
      <section aria-labelledby={id}>
        <h2 id={id} className={reportStyles.sectionTitle}>
          {heading} <span className={reportStyles.count}>({groups.length})</span>
        </h2>
        <ul className={styles.groupList}>
          {groups.map((g) => (
            <li key={g.id} className={styles.groupItem}>
              <h3 className={styles.groupName}>{g.name}</h3>
              <p className={reportStyles.note}>
                {kindLabels[g.kind]} · {describeSharing(g, units)}
                {!g.isMine && ` · ${names?.[g.ownerUserId] ?? 'another user'}`} · changed{' '}
                {changedOn(g.lastChangedUtc, settings?.timeZoneId)}
              </p>
              <p className={styles.groupCodes}>{g.codes.join(', ')}</p>
              {(g.mayChange || g.mayUnshareOrDelete) && (
                <div className={styles.groupActions}>
                  {g.mayChange && (
                    <Button onPress={() => setEditing(g)}>
                      <Pencil aria-hidden="true" />
                      Change <span className="sr-only">{g.name}</span>
                    </Button>
                  )}
                  {(g.mayChange || (g.mayUnshareOrDelete && g.sharing !== 'Private')) && (
                    <Button onPress={() => setSharing(g)}>
                      <Share2 aria-hidden="true" />
                      {g.mayChange ? 'Share' : 'Make private'} <span className="sr-only">{g.name}</span>
                    </Button>
                  )}
                  {g.mayUnshareOrDelete && (
                    <Button variant="danger" onPress={() => setDeleting(g)}>
                      <Trash2 aria-hidden="true" />
                      Delete <span className="sr-only">{g.name}</span>
                    </Button>
                  )}
                </div>
              )}
            </li>
          ))}
        </ul>
      </section>
    );

  return (
    <>
      <PageHeader
        eyebrow="Reports"
        title="Code groups"
        meta="Named lists of offense codes that custom reports filter and group by"
        actions={
          canBuild && (
            <Button variant="primary" onPress={() => setEditing('new')}>
              <Plus aria-hidden="true" />
              New code group
            </Button>
          )
        }
      />
      <Link to="/reports" search={{}} className={reportStyles.backLink}>
        <ArrowLeft aria-hidden="true" />
        Back to the reports
      </Link>
      <p className={reportStyles.note}>
        A code group never changes a standard report. A custom report that uses a group counts the codes the group holds
        when it runs, and says which in its caption.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not change the code group"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      {error ? (
        <ProblemMessage error={error} action="Could not load the code groups" />
      ) : !data ? (
        <p role="status">Loading the code groups…</p>
      ) : data.mine.length + others.length === 0 ? (
        <p className={reportStyles.note}>There are no code groups you may use yet.</p>
      ) : (
        <>
          {section('groups-mine', 'Mine', data.mine)}
          {section('groups-shared', 'Shared with me', data.sharedWithMe)}
          {section('groups-others', "The agency's other groups", data.others)}
        </>
      )}
      {editing !== null && (
        <GroupDialog
          group={editing === 'new' ? undefined : editing}
          texas={texas}
          onCancel={() => setEditing(null)}
          onStale={stale}
          onSaved={async (name) => {
            setEditing(null);
            await refresh();
            setNotice(`"${name}" is saved.`);
          }}
        />
      )}
      {sharing && (
        <ShareDialog
          isOpen
          title={sharing.mayChange ? `Share "${sharing.name}"` : `Make "${sharing.name}" private`}
          sharing={sharing.sharing}
          unitIds={sharing.sharedUnitIds}
          units={units}
          privateOnly={!sharing.mayChange}
          onCancel={() => setSharing(null)}
          onShare={async (s, ids) => {
            try {
              await shareCodeGroup(sharing.id, {
                sharing: s,
                unitIds: s === 'Units' ? ids : null,
                expectedVersion: sharing.version,
              });
            } catch (e) {
              if (!isStale(e)) throw e;
              await stale(e);
              return;
            }
            setSharing(null);
            await refresh();
            setNotice(s === 'Private' ? `"${sharing.name}" is private.` : `The sharing of "${sharing.name}" is saved.`);
          }}
        />
      )}
      <ConfirmDialog
        isOpen={deleting !== null}
        title="Delete this code group?"
        confirmLabel="Delete the code group"
        onCancel={() => setDeleting(null)}
        onConfirm={() => deleting && void remove(deleting)}
      >
        A report that filters on it stops running until the group is taken out of it.
      </ConfirmDialog>
    </>
  );
}

function GroupDialog({
  group,
  texas,
  onCancel,
  onSaved,
  onStale,
}: {
  group: CodeGroup | undefined;
  texas: boolean;
  onCancel: () => void;
  onSaved: (name: string) => Promise<void>;
  /** Someone changed the group meanwhile (409): the dialog closes and the list is read again. */
  onStale: (error: unknown) => Promise<void>;
}) {
  const [name, setName] = useState(group?.name ?? '');
  const [kind, setKind] = useState<CodeGroupKind>(group?.kind ?? 'Nibrs');
  const [codes, setCodes] = useState((group?.codes ?? []).join(', '));
  const [missing, setMissing] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const errors =
    problem instanceof ApiProblem && problem.problem.code === ProblemCodes.validation
      ? problem.problem.errors
      : undefined;
  // Codes one to a line read as well as codes separated by commas.
  const list = typedValues(kind === 'Nibrs' ? 'nibrs-code' : 'dps-code', codes.replace(/\s*\n\s*/g, ','));
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (!name.trim() || list.length === 0 || list.length > groupLimits.maxCodes) {
      setMissing(true);
      return;
    }
    setBusy(true);
    setProblem(undefined);
    try {
      const body = { name: name.trim(), kind, codes: list, expectedVersion: group?.version ?? null };
      await (group ? updateCodeGroup(group.id, body) : createCodeGroup(body));
      await onSaved(body.name);
    } catch (err) {
      if (isStale(err)) await onStale(err);
      else setProblem(err);
    } finally {
      setBusy(false);
    }
  };
  const codesError =
    missing && list.length === 0
      ? 'Enter at least one code.'
      : list.length > groupLimits.maxCodes
        ? `A group holds at most ${groupLimits.maxCodes} codes.`
        : (errors?.Codes?.[0] ?? Object.entries(errors ?? {}).find(([k]) => k.startsWith('Codes['))?.[1][0]);
  const nameError = missing && !name.trim() ? 'Enter a name.' : errors?.Name?.[0];
  // The kind is chosen only for a new group in Texas; a refusal of it otherwise (a DPS group of an agency no longer in
  // Texas) is said above the dialog's buttons.
  const kindShown = texas && !group;
  const kindError = !kindShown ? errors?.Kind?.[0] : undefined;
  const other = problem !== undefined && !codesError && !nameError && !errors?.Kind ? problem : undefined;
  return (
    <FormDialog isOpen title={group ? `Change "${group.name}"` : 'New code group'} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} className={styles.dialogForm}>
        <p className={styles.help}>Others who use the group will read its name. Do not name a person in it.</p>
        <TextField
          label="Name"
          isRequired
          // The dialog opens to ask for the name (the dialog pattern), so the field takes the focus.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          value={name}
          onChange={setName}
          maxLength={groupLimits.nameMaxLength}
          error={nameError}
        />
        {kindShown && (
          <SelectField
            label="Codes of"
            options={(Object.keys(kindLabels) as CodeGroupKind[]).map((k) => ({ id: k, label: kindLabels[k] }))}
            selectedKey={kind}
            onSelectionChange={(k) => setKind(k as CodeGroupKind)}
            error={errors?.Kind?.[0]}
          />
        )}
        <TextField
          label="Codes"
          isRequired
          description={
            kind === 'Nibrs'
              ? 'NIBRS offense codes, separated by commas or one to a line (13A, 13B, 220).'
              : 'Texas DPS offense codes of eight digits, separated by commas or one to a line.'
          }
          multiline
          rows={3}
          mono
          value={codes}
          onChange={setCodes}
          maxLength={limits.filterValueMaxLength * groupLimits.maxCodes}
          error={codesError}
        />
        {kindError && (
          <p className={styles.fieldError} role="alert">
            {kindError}
          </p>
        )}
        {other !== undefined && <ProblemMessage error={other} action="Could not save the code group" />}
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

const isStale = (e: unknown) => e instanceof ApiProblem && e.problem.code === ProblemCodes.concurrency;
