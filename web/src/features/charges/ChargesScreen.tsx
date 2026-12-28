// The agency's charge catalog (classic retirement B5b, in place of the classic Charges page): every row by name, every
// state's included, found by offense, statute, DPS code, NIBRS code or level, with the inactive rows (on by default, as the
// page had it) and for a Texas agency the rows a later DPS list closed. A row of another state's law is marked, and the
// list says what to do about such rows. A holder of admin.charges adds and saves agency-defined rows (a row imported from
// the state's list is read-only), switches any row off and on, deletes an agency-defined row no record holds, and in Texas
// imports the DPS offense code list and the UCR Offense Code Table. Anyone else the route admits (charge.seed, a
// Supervisor) browses it, with charge.read as the list needs. The state and its levels need only config.read, so a role
// holding admin.charges without charge.read still adds charges and imports. The route answers "Page not found" to a
// caller with neither permission, and the server refuses each request itself. "Shorthand and order" opens what the
// agency set for finding a charge in the pickers (ChargeSearchPanel, post-MVP item 11), for whoever holds charge.read.
import { useEffect, useId, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ListOrdered, Pencil, Plus, Power, PowerOff, Trash2, Upload } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { CheckboxField, FileField, SelectField, TextField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useDebounced } from '../../components/useDebounced';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import {
  addCharge,
  catalogLimit,
  chargeCatalogQuery,
  chargeKeys,
  chargeStatesQuery,
  deleteCharge,
  importNibrsMapping,
  importOffenseCodes,
  saveCharge,
  setChargeActive,
  type Charge,
  type ChargeStates,
  type NibrsMappingImportResult,
  type OffenseCodeImportResult,
} from './api';
import {
  bodyOf,
  checkCharge,
  emptyFields,
  fieldsOf,
  isOtherState,
  isRetired,
  levelsFor,
  offenseNameMax,
  otherStates,
  showDpsColumn,
  sourceOf,
  stateName,
  statuteAsStored,
  type ChargeFieldErrors,
  type ChargeFields,
} from './chargeForm';
import { ChargeSearchPanel } from './ChargeSearchPanel';
import styles from './charges.module.css';

/** How many of an import's rows not applied, or its notes, are listed; the rest are counted. */
export const importLinesShown = 20;

/** The workbooks the imports take (the DPS files are .xls and .xlsx). */
const workbookTypes = [
  '.xls',
  '.xlsx',
  'application/vnd.ms-excel',
  'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
] as const;

export function ChargesScreen() {
  useEffect(() => {
    document.title = 'Charges — Authority Records';
  }, []);
  const states = useQuery(chargeStatesQuery);
  if (states.error) return <ProblemMessage error={states.error} action="Could not load the charge catalog" />;
  if (!states.data) return <p role="status">Loading the charge catalog…</p>;
  return <Catalog states={states.data} />;
}

type Editing = { kind: 'new' } | { kind: 'change'; charge: Charge };

function Catalog({ states }: { states: ChargeStates }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canManage = hasPermission(user, Permissions.adminCharges);
  // The shorthand and the charges moved up are read with charge.read, as the pickers that use them.
  const canSeeSearch = hasPermission(user, Permissions.chargeRead);
  const dps = states.hasDpsOffenseCodeList;
  const [q, setQ] = useState('');
  const [includeInactive, setIncludeInactive] = useState(true);
  const [includeHistorical, setIncludeHistorical] = useState(false);
  const search = { q: useDebounced(q, 300), includeInactive, includeHistorical: dps && includeHistorical };
  const catalog = useQuery(chargeCatalogQuery(search));
  const [editing, setEditing] = useState<Editing>();
  const [deleting, setDeleting] = useState<Charge>();
  const [showImport, setShowImport] = useState(false);
  const [showSearch, setShowSearch] = useState(false);
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  // The row whose switch or delete is being sent, so only one change goes at a time.
  const [pending, setPending] = useState<string>();

  const bindings = useShortcuts({
    new: canManage && !editing ? () => setEditing({ kind: 'new' }) : undefined,
  });

  // Every charge read, the pickers' included, so a switched-off row leaves them and a new one joins.
  const refresh = () =>
    Promise.all(
      // The shorthand list too: it says how many charges each shorthand finds.
      [chargeKeys.catalogs, chargeKeys.searchList, ...chargeKeys.pickers].map((queryKey) =>
        queryClient.invalidateQueries({ queryKey }),
      ),
    );

  const run = async (key: string, action: string, change: () => Promise<unknown>, done: string) => {
    if (pending !== undefined) return;
    setPending(key);
    setProblem(undefined);
    setNotice(undefined);
    try {
      await change();
      setNotice(done);
    } catch (error) {
      setProblem({ error, action });
    } finally {
      await refresh();
      setPending(undefined);
    }
  };

  const toggle = (charge: Charge) =>
    run(
      charge.id,
      charge.isActive ? `Could not switch off ${charge.offenseName}` : `Could not switch on ${charge.offenseName}`,
      () => setChargeActive(charge.id, !charge.isActive),
      charge.isActive
        ? `“${charge.offenseName}” is switched off: the pickers no longer offer it, and the records that hold it keep it.`
        : `“${charge.offenseName}” is switched on: the pickers offer it again.`,
    );

  const remove = (charge: Charge) => {
    setDeleting(undefined);
    void run(
      charge.id,
      `Could not delete ${charge.offenseName}`,
      () => deleteCharge(charge.id),
      `“${charge.offenseName}” is deleted.`,
    );
  };

  const rows = catalog.data ?? [];
  const others = otherStates(states, rows);
  const agencyState = states.state ? states.stateName : 'this agency’s state';

  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Charges"
        meta={
          canManage
            ? 'The master charge catalog used by incidents, arrests and citations.'
            : 'The master charge catalog used by incidents, arrests and citations. Only administrators can change it.'
        }
        actions={
          (canManage || canSeeSearch) && (
            <>
              {canSeeSearch && (
                <Button onPress={() => setShowSearch((on) => !on)} aria-expanded={showSearch}>
                  <ListOrdered aria-hidden="true" />
                  Shorthand and order
                </Button>
              )}
              {canManage && dps && (
                <Button onPress={() => setShowImport((on) => !on)} aria-expanded={showImport}>
                  <Upload aria-hidden="true" />
                  Import DPS files
                </Button>
              )}
              {canManage && (
                <Button variant="primary" onPress={() => setEditing({ kind: 'new' })}>
                  <Plus aria-hidden="true" />
                  Add charge
                  {bindings?.new && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
                </Button>
              )}
            </>
          )
        }
      />
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem && (
        <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
      )}

      {showSearch && canSeeSearch && <ChargeSearchPanel canManage={canManage} />}
      {showImport && canManage && dps && <ImportPanel onImported={refresh} />}

      <div className={styles.filters}>
        <TextField
          label="Find a charge"
          type="search"
          help={
            dps
              ? 'By offense, statute (PC 30.02), DPS code, NIBRS code or level. Every word must match.'
              : 'By offense, statute, NIBRS code or level. Every word must match.'
          }
          value={q}
          onChange={setQ}
          enterKeyHint="search"
          spellCheck={false}
        />
        <div className={styles.switches}>
          <CheckboxField label="Include inactive" isSelected={includeInactive} onChange={setIncludeInactive} />
          {dps && (
            <CheckboxField
              label="Include superseded DPS rows"
              help="Rows a later DPS list closed. Records that hold them keep them."
              isSelected={includeHistorical}
              onChange={setIncludeHistorical}
            />
          )}
        </div>
      </div>

      {catalog.error ? (
        <ProblemMessage error={catalog.error} action="Could not load the charges" />
      ) : !catalog.data ? (
        <p role="status">Loading the charges…</p>
      ) : (
        <>
          <p className={styles.count} role="status">
            {rows.length === 0
              ? 'No charges found.'
              : rows.length >= catalogLimit
                ? `Showing the first ${catalogLimit} matches. Refine the search to see others.`
                : `${rows.length} ${rows.length === 1 ? 'charge' : 'charges'}.`}
          </p>
          {others.length > 0 && (
            <StatusMessage kind="warning" title={`Charges under another state’s law`}>
              <p>
                Charges marked with another state follow {others.map((c) => stateName(states, c)).join(' or ')} law, not{' '}
                {agencyState} law (this agency’s state). They are not offered for new incidents, arrests or citations.
                Records already linked to them keep them. Review each one: switch it off or delete it, and add the{' '}
                {agencyState} charge in its place.
              </p>
            </StatusMessage>
          )}
          {rows.length > 0 && (
            <ChargeTable
              states={states}
              charges={rows}
              canManage={canManage}
              pending={pending}
              onChange={(charge) => setEditing({ kind: 'change', charge })}
              onToggle={(charge) => void toggle(charge)}
              onDelete={setDeleting}
            />
          )}
        </>
      )}

      {editing && (
        <ChargeDialog
          states={states}
          charge={editing.kind === 'change' ? editing.charge : undefined}
          onCancel={() => setEditing(undefined)}
          onSaved={async (done) => {
            setEditing(undefined);
            setProblem(undefined);
            await refresh();
            setNotice(done);
          }}
        />
      )}
      <ConfirmDialog
        isOpen={deleting !== undefined}
        title={`Delete “${deleting?.offenseName ?? ''}”?`}
        confirmLabel="Delete"
        onConfirm={() => deleting && remove(deleting)}
        onCancel={() => setDeleting(undefined)}
      >
        <p>
          The charge leaves the catalog for good. A charge that any incident, arrest or citation holds cannot be
          deleted: switch it off instead.
        </p>
      </ConfirmDialog>
    </>
  );
}

function ChargeTable({
  states,
  charges,
  canManage,
  pending,
  onChange,
  onToggle,
  onDelete,
}: {
  states: ChargeStates;
  charges: Charge[];
  canManage: boolean;
  /** The change being sent: every other control waits, and the pressed one stays enabled so it keeps the focus. */
  pending: string | undefined;
  onChange: (charge: Charge) => void;
  onToggle: (charge: Charge) => void;
  onDelete: (charge: Charge) => void;
}) {
  // A row no longer offered is muted and says so in words (its Off badge, its Source dates), never by colour alone.
  const text = (c: Charge, value: string) => (
    <span className={isRetired(c) ? styles.inactive : undefined}>{value}</span>
  );
  const columns: DataColumn<Charge>[] = [
    {
      id: 'offense',
      header: 'Offense',
      width: 14,
      isRowHeader: true,
      phone: 'title',
      cell: (c) => (
        <>
          <span className={isRetired(c) ? styles.inactiveName : styles.name}>{c.offenseName}</span>
          {/* Whether it is on, and another state's law, said in words beside the name. */}
          {!c.isActive && <span className={styles.badgeOff}>Off</span>}
          {isOtherState(states, c) && <span className={styles.badgeWarn}>{stateName(states, c.state)} law</span>}
        </>
      ),
    },
    { id: 'statute', header: 'Statute', width: 8, cell: (c) => text(c, statuteAsStored(c) ?? '—') },
    { id: 'level', header: 'Level', width: 8, cell: (c) => text(c, c.levelLabel ?? '—') },
  ];
  if (showDpsColumn(states, charges)) {
    columns.push({
      id: 'dpsCode',
      header: 'DPS code',
      width: 6,
      cell: (c) => (c.dpsOffenseCode ? <code>{c.dpsOffenseCode}</code> : '—'),
    });
  }
  columns.push(
    {
      id: 'nibrs',
      header: 'NIBRS',
      width: 9,
      cell: (c) =>
        c.nibrsLabel ? (
          <code title={c.nibrsMappingKind != null ? 'Texas UCR Offense Code Table' : undefined}>{c.nibrsLabel}</code>
        ) : (
          '—'
        ),
    },
    { id: 'source', header: 'Source', width: 8, cell: (c) => text(c, sourceOf(c)) },
    { id: 'citation', header: 'Citation', width: 6, cell: (c) => text(c, c.isCitationEligible ? 'Eligible' : 'No') },
  );
  if (canManage) {
    columns.push({
      id: 'actions',
      header: 'Actions',
      // Its buttons wrap inside the column rather than being cut (1.23 D16).
      width: 14,
      wraps: true,
      cell: (c) => (
        <span className={styles.rowActions}>
          {/* A row imported from the state's list is read-only: it is switched off, never edited or deleted. */}
          {c.isAgencyDefined && (
            <Button onPress={() => onChange(c)} isDisabled={pending !== undefined}>
              <Pencil aria-hidden="true" />
              Change <span className="sr-only">{c.offenseName}</span>
            </Button>
          )}
          <Button
            onPress={() => onToggle(c)}
            isPending={pending === c.id}
            isDisabled={pending !== undefined && pending !== c.id}
          >
            {c.isActive ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
            {c.isActive ? 'Switch off' : 'Switch on'} <span className="sr-only">{c.offenseName}</span>
          </Button>
          {c.isAgencyDefined && (
            <Button onPress={() => onDelete(c)} isDisabled={pending !== undefined}>
              <Trash2 aria-hidden="true" />
              Delete <span className="sr-only">{c.offenseName}</span>
            </Button>
          )}
        </span>
      ),
    });
  }
  return <DataTable label="Charges" columns={columns} rows={charges} rowKey={(c) => c.id} />;
}

/** The fields the server's validator names, by the editor's field. */
const serverNames: Record<keyof Omit<ChargeFields, 'isCitationEligible' | 'isActive'>, string> = {
  offenseName: 'OffenseName',
  ucrCode: 'UcrCode',
  level: 'OffenseLevel',
  statuteCode: 'StatuteCode',
  statuteCitation: 'StatuteCitation',
  dpsOffenseCode: 'DpsOffenseCode',
  ucrCategory: 'UcrCategory',
  nibrsGroup: 'NibrsGroup',
  crimeAgainst: 'CrimeAgainst',
};
const fieldOrder = Object.keys(serverNames) as (keyof typeof serverNames)[];

function ChargeDialog({
  states,
  charge,
  onCancel,
  onSaved,
}: {
  states: ChargeStates;
  charge: Charge | undefined;
  onCancel: () => void;
  onSaved: (done: string) => Promise<void>;
}) {
  const dps = states.hasDpsOffenseCodeList;
  // A row is edited under its own state's law; a new row follows the agency's.
  const levels = levelsFor(states, charge ? charge.state : states.state);
  const [fields, setFields] = useState<ChargeFields>(() => (charge ? fieldsOf(states, charge) : emptyFields()));
  const [errors, setErrors] = useState<ChargeFieldErrors>({});
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [focusAttempt, setFocusAttempt] = useState(0);
  const id = useId();
  const fieldId = (key: keyof ChargeFields) => `${id}-${key}`;
  const set =
    <K extends keyof ChargeFields>(key: K) =>
    (value: ChargeFields[K]) =>
      setFields((f) => ({ ...f, [key]: value }));
  // A 400 `validation` puts each message on its field (the validator's property names); anything else is a message.
  const server =
    problem instanceof ApiProblem && problem.problem.code === ProblemCodes.validation
      ? problem.problem.errors
      : undefined;
  const fieldError = (key: keyof typeof serverNames) =>
    (errors as Record<string, string | undefined>)[key] ?? server?.[serverNames[key]]?.[0];
  const placed = new Set(Object.values(serverNames));
  const unplaced = server && Object.keys(server).some((k) => !placed.has(k));
  const other = problem !== undefined && (!server || unplaced) ? problem : undefined;

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    const found = checkCharge(fields);
    setErrors(found);
    if (Object.keys(found).length) {
      setFocusAttempt((n) => n + 1);
      return;
    }
    const body = bodyOf(fields);
    setBusy(true);
    setProblem(undefined);
    try {
      if (charge) {
        await saveCharge(charge.id, body);
        await onSaved(`“${body.offenseName}” is saved.`);
      } else {
        await addCharge(body);
        await onSaved(`“${body.offenseName}” is added to the catalog.`);
      }
    } catch (err) {
      setProblem(err);
      setFocusAttempt((n) => n + 1);
    } finally {
      setBusy(false);
    }
  };

  // After a refused Add or Save the focus goes to the first field marked invalid, once the errors are rendered.
  useEffect(() => {
    if (!focusAttempt) return;
    const first = fieldOrder.find((k) => fieldError(k));
    if (first) document.getElementById(fieldId(first))?.focus();
    // Only a new attempt moves the focus, never a render while the user types.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [focusAttempt]);

  return (
    <FormDialog isOpen title={charge ? `Change “${charge.offenseName}”` : 'Add a charge'} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {charge && charge.state !== states.state && states.state && (
          <p className={styles.note}>
            This row follows {stateName(states, charge.state)} law: only its levels are offered.
          </p>
        )}
        <TextField
          id={fieldId('offenseName')}
          label="Offense name"
          isRequired
          // The dialog opens to ask for the charge (the dialog pattern), so its first field takes the focus.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          maxLength={offenseNameMax}
          value={fields.offenseName}
          onChange={set('offenseName')}
          error={fieldError('offenseName')}
        />
        <div className={styles.fieldRow}>
          <SelectField
            id={fieldId('level')}
            label="Level / degree"
            isRequired
            placeholder="Choose…"
            options={levels}
            selectedKey={fields.level || undefined}
            onSelectionChange={set('level')}
            error={fieldError('level')}
          />
          <TextField
            id={fieldId('ucrCode')}
            label="NIBRS (UCR) code"
            help="Leave the four NIBRS fields blank for a charge NIBRS does not collect, such as a traffic offense other than DUI."
            mono
            spellCheck={false}
            autoCapitalize="characters"
            value={fields.ucrCode}
            onChange={set('ucrCode')}
            error={fieldError('ucrCode')}
          />
        </div>
        <div className={styles.fieldRow}>
          <TextField
            id={fieldId('statuteCode')}
            label="Statute"
            placeholder={dps ? 'PC' : 'Code'}
            spellCheck={false}
            autoCapitalize="characters"
            value={fields.statuteCode}
            onChange={set('statuteCode')}
            error={fieldError('statuteCode')}
          />
          <TextField
            id={fieldId('statuteCitation')}
            label="Citation"
            placeholder={dps ? '30.02(c)(2)' : 'Section'}
            spellCheck={false}
            value={fields.statuteCitation}
            onChange={set('statuteCitation')}
            error={fieldError('statuteCitation')}
          />
          {dps && (
            <TextField
              id={fieldId('dpsOffenseCode')}
              label="DPS offense code"
              description="8 digits, if any."
              inputMode="numeric"
              mono
              spellCheck={false}
              value={fields.dpsOffenseCode}
              onChange={set('dpsOffenseCode')}
              error={fieldError('dpsOffenseCode')}
            />
          )}
        </div>
        <div className={styles.fieldRow}>
          <TextField
            id={fieldId('ucrCategory')}
            label="UCR category"
            value={fields.ucrCategory}
            onChange={set('ucrCategory')}
            error={fieldError('ucrCategory')}
          />
          <TextField
            id={fieldId('nibrsGroup')}
            label="NIBRS group"
            spellCheck={false}
            value={fields.nibrsGroup}
            onChange={set('nibrsGroup')}
            error={fieldError('nibrsGroup')}
          />
          <TextField
            id={fieldId('crimeAgainst')}
            label="Crime against"
            value={fields.crimeAgainst}
            onChange={set('crimeAgainst')}
            error={fieldError('crimeAgainst')}
          />
        </div>
        <CheckboxField
          label="Citation eligible"
          description="A citation may carry this charge."
          isSelected={fields.isCitationEligible}
          onChange={set('isCitationEligible')}
        />
        <CheckboxField
          label="Active"
          description="The pickers offer it for new records."
          isSelected={fields.isActive}
          onChange={set('isActive')}
        />
        {other !== undefined && (
          <ProblemMessage error={other} action={charge ? 'Could not save the charge' : 'Could not add the charge'} />
        )}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={busy}>
            {charge ? 'Save' : 'Add'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

/** The two Texas DPS imports, each with its own file, button and result; one goes at a time. */
function ImportPanel({ onImported }: { onImported: () => Promise<unknown> }) {
  const [codesFile, setCodesFile] = useState<File>();
  const [effectiveFrom, setEffectiveFrom] = useState('');
  const [mappingFile, setMappingFile] = useState<File>();
  const [pending, setPending] = useState<'codes' | 'mapping'>();
  const [codesResult, setCodesResult] = useState<OffenseCodeImportResult>();
  const [mappingResult, setMappingResult] = useState<NibrsMappingImportResult>();
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  // A workbook chosen or a date typed and not yet imported is unsaved input (classic B0, D17).
  useReportUnsaved(
    Boolean((codesFile && !codesResult) || (effectiveFrom && !codesResult) || (mappingFile && !mappingResult)),
  );

  const run = async (key: 'codes' | 'mapping', action: string, send: () => Promise<void>) => {
    if (pending) return;
    setPending(key);
    setProblem(undefined);
    try {
      await send();
    } catch (error) {
      setProblem({ error, action });
    } finally {
      await onImported();
      setPending(undefined);
    }
  };

  return (
    <section className={styles.panel} aria-labelledby="dps-import-heading">
      <h2 id="dps-import-heading" className={styles.panelHeading}>
        Import the Texas DPS files
      </h2>
      {problem && (
        <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
      )}

      <h3 className={styles.subHeading}>The offense code list</h3>
      <p className={styles.note}>
        Download the offense code spreadsheet (for example <code>v20offensecodes.xls</code>) from the DPS “Appendix K -
        Offense Codes” page and upload it here. Imported rows are read-only. Codes a newer list changes or drops are
        closed the day before its effective date and stay on the records that use them. Importing the same file again
        changes nothing.
      </p>
      <div className={styles.fieldRow}>
        <FileField
          label="Offense code workbook (.xls)"
          acceptedFileTypes={workbookTypes}
          file={codesFile}
          onChange={(f) => {
            setCodesFile(f);
            setCodesResult(undefined);
          }}
          isDisabled={pending !== undefined}
        />
        <TextField
          label="Effective date"
          type="date"
          help="Leave blank for version 19 (2023-09-01) or 20 (2025-09-01)."
          value={effectiveFrom}
          onChange={setEffectiveFrom}
        />
      </div>
      <div className={styles.panelActions}>
        <Button
          variant="primary"
          isDisabled={!codesFile || (pending !== undefined && pending !== 'codes')}
          isPending={pending === 'codes'}
          onPress={() =>
            codesFile &&
            void run('codes', 'Could not import the DPS offense code list', async () => {
              setCodesResult(undefined);
              setCodesResult(await importOffenseCodes(codesFile, effectiveFrom || undefined));
            })
          }
        >
          Import
        </Button>
      </div>
      {codesResult && <OffenseCodeResult result={codesResult} />}

      <h3 className={styles.subHeading}>The UCR Offense Code Table (NIBRS mapping)</h3>
      <p className={styles.note}>
        Download <code>txucroffensecodetable.xlsx</code> from the DPS “NIBRS Technical Documentation” page and upload it
        after the offense code list. Each current DPS code gets the NIBRS code or codes DPS assigns to it. Where DPS
        lists several codes, the incident facts decide which applies; <code>999</code> is not reportable and{' '}
        <code>LAD</code> (Class C) is the agency’s decision. Importing the same table again changes nothing.
      </p>
      <FileField
        label="UCR offense code table (.xlsx)"
        acceptedFileTypes={workbookTypes}
        file={mappingFile}
        onChange={(f) => {
          setMappingFile(f);
          setMappingResult(undefined);
        }}
        isDisabled={pending !== undefined}
      />
      <div className={styles.panelActions}>
        <Button
          variant="primary"
          isDisabled={!mappingFile || (pending !== undefined && pending !== 'mapping')}
          isPending={pending === 'mapping'}
          onPress={() =>
            mappingFile &&
            void run('mapping', 'Could not import the UCR Offense Code Table', async () => {
              setMappingResult(undefined);
              setMappingResult(await importNibrsMapping(mappingFile));
            })
          }
        >
          Import mapping
        </Button>
      </div>
      {mappingResult && <MappingResult result={mappingResult} />}
    </section>
  );
}

function Lines({ title, lines }: { title: string; lines: string[] }) {
  if (lines.length === 0) return null;
  return (
    <>
      <p className={styles.resultTitle}>
        {lines.length} {title}
      </p>
      <ul className={styles.lines}>
        {lines.slice(0, importLinesShown).map((line, i) => (
          <li key={i}>{line}</li>
        ))}
        {lines.length > importLinesShown && <li>and {lines.length - importLinesShown} more</li>}
      </ul>
    </>
  );
}

function OffenseCodeResult({ result }: { result: OffenseCodeImportResult }) {
  return (
    <StatusMessage
      kind={result.conflicts.length > 0 ? 'warning' : 'success'}
      title={`DPS list version ${result.version}, effective ${result.effectiveFrom}: ${result.rowsRead} rows read, ${result.added} added, ${result.unchanged} unchanged, ${result.superseded} superseded, ${result.retired} retired.`}
    >
      <Lines
        title={result.conflicts.length === 1 ? 'row not applied:' : 'rows not applied:'}
        lines={result.conflicts}
      />
    </StatusMessage>
  );
}

function MappingResult({ result }: { result: NibrsMappingImportResult }) {
  const missing =
    result.catalogRowsWithoutMapping > 0
      ? ` ${result.catalogRowsWithoutMapping} current DPS ${result.catalogRowsWithoutMapping === 1 ? 'row is' : 'rows are'} not in the table.`
      : '';
  return (
    <StatusMessage
      kind={result.conflicts.length > 0 ? 'warning' : 'success'}
      title={`${result.sheetName}: ${result.rowsRead} rows read, ${result.mapped} mapped, ${result.unchanged} unchanged, ${result.notInCatalog} not in the catalog.${missing}`}
    >
      <Lines
        title={result.conflicts.length === 1 ? 'row not applied:' : 'rows not applied:'}
        lines={result.conflicts}
      />
      <Lines title={result.notes.length === 1 ? 'note:' : 'notes:'} lines={result.notes} />
    </StatusMessage>
  );
}
