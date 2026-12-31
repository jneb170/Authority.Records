// An agency's "What happened?" list (roadmap 4.13, entry by type; Documents/specs/4.13-entry-by-type.md, E1 to E3 and E6): the
// types an officer starts a report from, in the agency's order and its two groups, each a name on one of the product's patterns.
// An administrator renames a type, rewords its hint, moves it between the groups, reorders, switches one off or on, adds one on a
// pattern, and sets what the pattern lets it choose and its charges. Nothing is deleted: off is the end state. The screen reads
// the agency's types and nothing of a report (E5). Names and hints are typed by administrators and shown as plain text. The
// server is the authority on every rule.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ArrowDownUp, Pencil, Plus, Power, PowerOff } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { patternLabel } from '../../components/entryWords';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { toLocalInput } from '../../time/zonedTime';
import { patternsWithPage } from '../incidents/entry/patterns';
import { EntryTypeDialog } from './EntryTypeDialog';
import { EntryTypeOrderDialog } from './EntryTypeOrderDialog';
import { entryTypeCodes, entryTypesQuery, entryTypesRoot, setEntryTypeActive, type EntryType } from './api';
import { chargeName, chargeNotes, chargeRule, factsOf, groups } from './entryTypes';
import styles from './entryTypes.module.css';

/** The patterns whose types open a page of their own, as the officer's list reads them: a page that is built is named here by itself. */
const withPage = patternsWithPage.map((pattern) => `“${patternLabel(pattern)}”`);

/** `type` is the one the dialog was opened on, as it was then: the edition it saves over must not move under what was entered. */
type Open = { kind: 'new' | 'order' } | { kind: 'change'; type: EntryType };

/** The requirement's code (IncidentReportRequirements) of an agency that asks for a charge on every report. */
const chargeRequired = 'Charge';

/** The agency's date now, which the server reads a type's charges on. */
const agencyDate = (timeZone: string) => toLocalInput(Date.now(), timeZone).slice(0, 10);

/** What a saved type's charges still need a look for, said with the save. */
function savedNotice(type: EntryType, added: boolean) {
  const notOffered = type.charges.filter((c) => c.status !== 'Offered').length;
  const outside = type.charges.filter((c) => c.outsidePattern).length;
  const count = (n: number) => (n === 1 ? 'One of its charges' : `${n} of its charges`);
  return [
    added ? `“${type.name}” is added, switched on.` : `“${type.name}” is saved.`,
    notOffered > 0 ? `${count(notOffered)} ${notOffered === 1 ? 'is' : 'are'} not offered to officers today.` : '',
    outside > 0 ? `${count(outside)} ${outside === 1 ? 'fills' : 'fill'} in no offense for the state report.` : '',
  ]
    .filter(Boolean)
    .join(' ');
}

export function EntryTypesScreen() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canManage = hasPermission(user, Permissions.adminPicklists);
  const { data, error } = useQuery({ ...entryTypesQuery, enabled: canManage });
  const settings = useAgencySettings({ enabled: canManage });
  const [open, setOpen] = useState<Open>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState<string>();
  /** "Add a type" was pressed with as many on as can be: a new type is switched on, so the server would refuse the whole form. */
  const [full, setFull] = useState(false);

  useEffect(() => {
    document.title = 'Entry types — Authority Records';
  }, []);

  const refresh = () => queryClient.invalidateQueries({ queryKey: entryTypesRoot });
  const clearMessages = () => {
    setNotice(undefined);
    setProblem(undefined);
    setFull(false);
  };
  const openDialog = (next: Open) => {
    clearMessages();
    setOpen(next);
  };
  const saved = async (message: string) => {
    setOpen(undefined);
    await refresh();
    setNotice(message);
  };

  const toggle = async (type: EntryType) => {
    if (busy) return;
    clearMessages();
    setBusy(type.id);
    try {
      await setEntryTypeActive(type, !type.isActive);
      await refresh();
      setNotice(
        type.isActive
          ? `“${type.name}” is switched off: no new report starts from it.`
          : `“${type.name}” is switched on.`,
      );
    } catch (e) {
      setProblem(e);
      // Refused, what is shown may be out of date: somebody else changed the type or switched another on.
      await refresh();
    } finally {
      setBusy(undefined);
    }
  };

  const types = data?.types ?? [];
  const switchedOn = types.filter((t) => t.isActive).length;
  const add = () => {
    if (!data || switchedOn < data.maxActive) {
      openDialog({ kind: 'new' });
      return;
    }
    clearMessages();
    setFull(true);
    // Somebody else may have switched one off since the list was read.
    void refresh();
  };
  const patternOf = (type: EntryType) => data?.patterns.find((p) => p.name === type.pattern);
  const asksForCharge = settings.data?.incidentRequiredFields.includes(chargeRequired) ?? false;
  const problemCode = problem instanceof ApiProblem ? problem.code : undefined;

  const item = (t: EntryType) => {
    const offered = t.charges.filter((c) => c.status === 'Offered' && c.id != null).length;
    return (
      <li key={t.id} className={t.isActive ? styles.item : `${styles.item} ${styles.off}`}>
        <div className={styles.about}>
          <div className={styles.heading}>
            <h3>{t.name}</h3>
            {t.hint && <span className={styles.hint}>{t.hint}</span>}
            <span className={styles.state}>{t.isActive ? 'On' : 'Off'}</span>
          </div>
          <p className={`${styles.facts} ${styles.note}`}>
            {[
              ...factsOf(t, patternOf(t)),
              `${t.followsStateCharges && t.charges.length > 0 ? 'The usual charges for this state. ' : ''}${chargeRule(t.charges.length, offered)}`,
            ].join(' · ')}
          </p>
          {t.charges.length > 0 && (
            <ul className={styles.charges} aria-label={`Charges of ${t.name}`}>
              {t.charges.map((c, at) => (
                <li key={c.id ?? `${c.dpsOffenseCode} ${at}`}>
                  {chargeName(c)}
                  {chargeNotes(c).length > 0 && <span className={styles.caution}> ({chargeNotes(c).join(', ')})</span>}
                </li>
              ))}
            </ul>
          )}
        </div>
        <div className={styles.actions}>
          <Button onPress={() => openDialog({ kind: 'change', type: t })}>
            <Pencil aria-hidden="true" />
            Change <span className="sr-only">{t.name}</span>
          </Button>
          <Button
            onPress={() => void toggle(t)}
            isPending={busy === t.id}
            isDisabled={busy !== undefined && busy !== t.id}
          >
            {t.isActive ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
            {t.isActive ? 'Switch off' : 'Switch on'} <span className="sr-only">{t.name}</span>
          </Button>
        </div>
      </li>
    );
  };

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Entry types"
        meta="The “What happened?” list an officer starts a report from"
        actions={
          data && (
            <>
              {types.length > 1 && (
                <Button onPress={() => openDialog({ kind: 'order' })}>
                  <ArrowDownUp aria-hidden="true" />
                  Change the order
                </Button>
              )}
              <Button variant="primary" onPress={add}>
                <Plus aria-hidden="true" />
                Add a type
              </Button>
            </>
          )
        }
      />
      <div className={styles.page}>
        {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
        {full && data && switchedOn >= data.maxActive && (
          <StatusMessage
            kind="error"
            title={`${data.maxActive} types are on, the most there can be`}
            dismissible
            onDismiss={() => setFull(false)}
          >
            A new type is added switched on. Switch one off first.
          </StatusMessage>
        )}
        {problemCode === ProblemCodes.concurrency ? (
          <StatusMessage
            kind="error"
            title="Nothing was changed: somebody changed this type first"
            dismissible
            onDismiss={() => setProblem(undefined)}
          >
            The list shows it as it is now.
          </StatusMessage>
        ) : problemCode === entryTypeCodes.tooManyActive ? (
          <StatusMessage
            kind="error"
            title="Not switched on: no more types can be on at once"
            dismissible
            onDismiss={() => setProblem(undefined)}
          >
            Switch one off first.
          </StatusMessage>
        ) : (
          problem !== undefined && (
            <ProblemMessage
              error={problem}
              action="Could not change the type"
              onDismiss={() => setProblem(undefined)}
            />
          )
        )}
        {!canManage ? (
          <p className={styles.note}>Your role cannot manage entry types.</p>
        ) : !data ? (
          error ? (
            <ProblemMessage error={error} action="Could not load the entry types" />
          ) : (
            <p role="status">Loading the entry types…</p>
          )
        ) : (
          <>
            <StatusMessage kind="info" title="Officers start new reports from this list">
              <p>
                A type on the pattern {withPage.slice(0, -1).join(', ')} or {withPage.slice(-1)} opens a page of its
                own. A type on any other pattern opens the blank report until its page comes, and what you set up here
                is kept for it.
              </p>
            </StatusMessage>
            <p className={styles.note}>
              {switchedOn} of {types.length} on; at most {data.maxActive} can be on at once. A type is never deleted:
              switch it off.
            </p>
            {settings.error && !settings.data && (
              // The note under "No crime" depends on it: said, never guessed.
              <StatusMessage kind="error" title="Could not read whether your agency requires a charge on every report">
                {settings.error instanceof Error ? settings.error.message : ''}
              </StatusMessage>
            )}
            {groups.map((g) => {
              const ofGroup = types.filter((t) => t.group === g.id);
              return (
                <section key={g.id} aria-labelledby={`entry-types-${g.id}`} className={styles.section}>
                  <h2 id={`entry-types-${g.id}`}>{g.label}</h2>
                  {g.id === 'NoCrime' && asksForCharge && (
                    <p className={styles.note}>
                      Your agency requires a charge on every report, so a type that is no crime (a missing person, found
                      property, a welfare check, an information report) still asks the officer for one.
                    </p>
                  )}
                  {ofGroup.length === 0 ? (
                    <p className={styles.note}>No type is listed here.</p>
                  ) : (
                    <ul className={styles.list} aria-label={g.label}>
                      {ofGroup.map(item)}
                    </ul>
                  )}
                </section>
              );
            })}
          </>
        )}
      </div>
      {data && (open?.kind === 'new' || open?.kind === 'change') && (
        <EntryTypeDialog
          type={open.kind === 'change' ? open.type : undefined}
          patterns={data.patterns}
          today={settings.data && agencyDate(settings.data.timeZoneId)}
          onCancel={() => setOpen(undefined)}
          onChangedMeanwhile={refresh}
          onSaved={(t) => saved(savedNotice(t, open.kind === 'new'))}
        />
      )}
      {data && open?.kind === 'order' && (
        <EntryTypeOrderDialog
          types={types}
          orderEdition={data.orderEdition}
          onCancel={() => setOpen(undefined)}
          onChangedMeanwhile={async () => {
            await refresh();
            return queryClient.getQueryData(entryTypesQuery.queryKey)?.orderEdition;
          }}
          onSaved={() => saved('The order is saved.')}
        />
      )}
    </>
  );
}
