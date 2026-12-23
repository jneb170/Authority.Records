// The agency's storage locations (roadmap 1.11 PR 10a, D10; /api/v1/evidence-locations): the tree beside the location chosen in
// it. With evidence.manage a location is added, changed, moved with all beneath it, taken out of use and put back; with
// records.print too, its barcode label is printed. The server holds every rule: a code once used is fixed, a location that holds
// items is neither moved nor taken out of use, and one being counted is not moved; its refusals are shown as it words them. A
// change refused reads the locations again, since it may have lost to someone else's, and keeps what was typed.
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { unsavedChanges, useUnsavedGuard } from '../../components/useUnsavedGuard';
import {
  addEvidenceDefaults,
  allLocationsQuery,
  createLocation,
  deactivateLocation,
  evidenceKeys,
  maxPageSize,
  moveLocation,
  reactivateLocation,
  updateLocation,
  type EvidenceLocation,
  type LocationKind,
} from './api';
import { locationLabel } from './display';
import { EvidencePrintPointer } from './EvidenceParts';
import { LocationLabelsButton } from './EvidencePrints';
import { asFieldErrors, placeServerErrors, without, type Errors } from './formErrors';
import { facilityKind, locationKindLabels } from './labels';
import { childrenOf, fieldsOf, maxLevels, mergeFields, moveTargets, type LocationFields } from './locationTree';
import styles from './evidence.module.css';

/** What the panel beside the tree shows: a location, a new one under a parent (null: at the top), or nothing yet. */
type Panel = { kind: 'location'; id: string } | { kind: 'new'; parentId: string | null } | undefined;

/** Reads the locations again and answers with them as they are now. */
async function reload(queryClient: QueryClient) {
  await queryClient.invalidateQueries({ queryKey: evidenceKeys.locations });
  return queryClient.getQueryData<EvidenceLocation[]>(evidenceKeys.allLocations) ?? [];
}

export function LocationsScreen() {
  const user = useCurrentUser();
  const { data: all, error } = useQuery(allLocationsQuery);
  const canManage = hasPermission(user, Permissions.evidenceManage);
  const [showInactive, setShowInactive] = useState(false);
  const [panel, setPanel] = useState<Panel>();
  // Where to go once the user agrees to drop what they typed.
  const [leavingFor, setLeavingFor] = useState<Panel>();
  const [done, setDone] = useState<string>();
  const doneRef = useRef<HTMLDivElement>(null);
  const panelTitle = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    document.title = 'Storage locations — Authority Records';
  }, []);

  const chosen = panel?.kind === 'location' ? all?.find((l) => l.id === panel.id) : undefined;

  const show = (next: Panel) => {
    setPanel(next);
    setLeavingFor(undefined);
    setDone(undefined);
    requestAnimationFrame(() => panelTitle.current?.focus());
  };
  const open = (next: Panel) => {
    if (next?.kind === 'location' && next.id === chosen?.id) return;
    // Already adding one there: what is typed stays.
    if (next?.kind === 'new' && panel?.kind === 'new' && next.parentId === panel.parentId) return;
    if (unsavedChanges.any()) setLeavingFor(next);
    else show(next);
  };
  const recorded = (text: string) => {
    setDone(text);
    requestAnimationFrame(() => doneRef.current?.focus());
  };

  const inUse = (all ?? []).filter((l) => l.isActive);
  // The one open in the panel stays in the tree, also when it has just been taken out of use.
  const shown = showInactive ? (all ?? []) : (all ?? []).filter((l) => l.isActive || l.id === chosen?.id);

  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Evidence"
        title="Storage locations"
        meta={
          all
            ? `${inUse.length.toLocaleString()} ${inUse.length === 1 ? 'location' : 'locations'} in use`
            : 'Where the agency keeps evidence'
        }
        actions={
          <div className={styles.headerActions}>
            <Link className={styles.secondaryLink} to="/evidence" search={{}}>
              All evidence
            </Link>
            {canManage && all && (
              <Button variant="primary" onPress={() => open({ kind: 'new', parentId: null })}>
                <Plus aria-hidden="true" />
                Add at the top
              </Button>
            )}
          </div>
        }
      />
      <div ref={doneRef} tabIndex={-1}>
        {done && (
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done}
          </StatusMessage>
        )}
      </div>
      {error && !all ? (
        <ProblemMessage error={error} action="Could not load the storage locations" />
      ) : !all ? (
        <p aria-busy="true" className={styles.muted}>
          Loading the locations…
        </p>
      ) : (
        <div className={styles.scanLayout}>
          <section className={styles.card} aria-labelledby="locations-title">
            <h2 id="locations-title" className={styles.cardTitle}>
              Locations
            </h2>
            {all.some((l) => !l.isActive) && (
              <CheckboxField label="Show those no longer in use" isSelected={showInactive} onChange={setShowInactive} />
            )}
            {all.length === 0 ? (
              <NoLocations canManage={canManage} onAdded={recorded} />
            ) : shown.length === 0 ? (
              <p className={styles.muted}>No location is in use.</p>
            ) : (
              <Branch
                parentId={null}
                all={shown}
                chosenId={chosen?.id}
                onChoose={(id) => open({ kind: 'location', id })}
              />
            )}
            <LocationLabelsButton
              user={user}
              locationIds={inUse.slice(0, maxPageSize).map((l) => l.id)}
              label={
                inUse.length > maxPageSize
                  ? `Print the first ${maxPageSize} labels`
                  : inUse.length === 1
                    ? 'Print its label'
                    : `Print all ${inUse.length} labels`
              }
            />
          </section>
          <section className={styles.card} aria-labelledby="location-panel-title">
            <h2 id="location-panel-title" ref={panelTitle} tabIndex={-1} className={styles.cardTitle}>
              {panel?.kind === 'new'
                ? 'Add a location'
                : chosen
                  ? `${chosen.name} (${chosen.code})`
                  : 'Location details'}
            </h2>
            {panel?.kind === 'new' ? (
              <LocationForm
                key={`new-${panel.parentId ?? 'top'}`}
                all={all}
                parentId={panel.parentId}
                onSaved={(text, id) => {
                  setPanel(id ? { kind: 'location', id } : undefined);
                  recorded(text);
                }}
                onCancel={() => show(panel.parentId === null ? undefined : { kind: 'location', id: panel.parentId })}
              />
            ) : chosen ? (
              <LocationPanel
                key={chosen.id}
                user={user}
                location={chosen}
                all={all}
                canManage={canManage}
                onDone={recorded}
                onAddInside={() => open({ kind: 'new', parentId: chosen.id })}
              />
            ) : (
              <p className={styles.muted}>
                Choose a location to see what it is{canManage ? ', and to change it' : ''}.
              </p>
            )}
          </section>
        </div>
      )}
      <ConfirmDialog
        isOpen={leavingFor !== undefined}
        title="Leave without saving?"
        confirmLabel="Discard what I typed"
        cancelLabel="Keep editing"
        onConfirm={() => show(leavingFor)}
        onCancel={() => setLeavingFor(undefined)}
      >
        The location you are editing has changes that are not saved.
      </ConfirmDialog>
    </>
  );
}

/** One level of the tree, with the levels beneath it: a list in a list, so a screen reader says how deep it is. */
function Branch({
  parentId,
  all,
  chosenId,
  onChoose,
}: {
  parentId: string | null;
  all: EvidenceLocation[];
  chosenId: string | undefined;
  onChoose: (id: string) => void;
}) {
  const here = childrenOf(parentId, all);
  if (here.length === 0) return null;
  return (
    <ul className={parentId === null ? styles.tree : `${styles.tree} ${styles.treeInside}`}>
      {here.map((l) => (
        <li key={l.id}>
          <Button
            variant="quiet"
            className={l.id === chosenId ? `${styles.treeItem} ${styles.treeChosen}` : styles.treeItem}
            aria-current={l.id === chosenId ? 'true' : undefined}
            onPress={() => onChoose(l.id)}
          >
            <span>{l.name}</span>
            <span className={styles.muted}>{l.code}</span>
            {l.isTemporary && <span className={`${styles.badge} ${styles.badgeNeutral}`}>Drop locker</span>}
            {!l.isActive && <span className={`${styles.badge} ${styles.badgeWarning}`}>Not in use</span>}
          </Button>
          <Branch parentId={l.id} all={all} chosenId={chosenId} onChoose={onChoose} />
        </li>
      ))}
    </ul>
  );
}

/** An agency with no location yet: the starter ones, or its own from the top. */
function NoLocations({ canManage, onAdded }: { canManage: boolean; onAdded: (text: string) => void }) {
  const queryClient = useQueryClient();
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const add = async () => {
    setBusy(true);
    setProblem(undefined);
    try {
      const added = await addEvidenceDefaults();
      // The picklists the evidence screens read may have been given their default items as well.
      await Promise.all([reload(queryClient), queryClient.invalidateQueries({ queryKey: ['picklists'] })]);
      onAdded(
        `${added.locationsCreated} starter locations added. Rename, move or add to them as your property room is.`,
      );
    } catch (e) {
      setProblem(e);
    } finally {
      setBusy(false);
    }
  };
  if (!canManage) return <p className={styles.muted}>Your agency has no storage locations yet.</p>;
  return (
    <>
      <p>
        Your agency has no storage locations yet. Start from a common property room’s, and change them to match yours,
        or add your own.
      </p>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Nothing was added" onDismiss={() => setProblem(undefined)} />
      )}
      <div className={styles.actions}>
        <Button onPress={() => void add()} isPending={busy} isDisabled={busy}>
          Add the starter locations
        </Button>
      </div>
    </>
  );
}

function LocationPanel({
  user,
  location,
  all,
  canManage,
  onDone,
  onAddInside,
}: {
  user: CurrentUser;
  location: EvidenceLocation;
  all: EvidenceLocation[];
  canManage: boolean;
  onDone: (text: string) => void;
  onAddInside: () => void;
}) {
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  // The version an act of the user's own on this page left it at, which the details being typed follow.
  const [ownVersion, setOwnVersion] = useState<number>();
  const name = `${location.name} (${location.code})`;
  const setInUse = async (inUse: boolean) => {
    setAsking(false);
    setBusy(true);
    setProblem(undefined);
    try {
      await (inUse ? reactivateLocation(location.id) : deactivateLocation(location.id));
      const now = await reload(queryClient);
      setOwnVersion(now.find((l) => l.id === location.id)?.version);
      onDone(inUse ? `${name} is in use again.` : `${name} is no longer in use.`);
    } catch (e) {
      setProblem(e);
    } finally {
      setBusy(false);
    }
  };
  return (
    <div className={styles.stack}>
      <dl className={styles.facts}>
        <div className={`${styles.fact} ${styles.factWide}`}>
          <dt>Where</dt>
          <dd>{locationLabel(location, all)}</dd>
        </div>
        <div className={styles.fact}>
          <dt>Kind</dt>
          <dd>{locationKindLabels[location.kind] ?? 'Other'}</dd>
        </div>
        <div className={styles.fact}>
          <dt>Used for</dt>
          <dd>{location.isTemporary ? 'Dropping evidence off (a drop locker)' : 'Storing evidence'}</dd>
        </div>
        {location.address && (
          <div className={`${styles.fact} ${styles.factWide}`}>
            <dt>Address</dt>
            <dd>{location.address}</dd>
          </div>
        )}
        {!location.isActive && (
          <div className={styles.fact}>
            <dt>In use</dt>
            <dd>No. History keeps it, and nothing can be put in it.</dd>
          </div>
        )}
      </dl>
      <Link className={styles.targetLink} to="/evidence" search={{ location: location.id }}>
        See the evidence here
      </Link>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Nothing was changed" onDismiss={() => setProblem(undefined)} />
      )}
      {location.isActive && <LocationLabelsButton user={user} locationIds={[location.id]} label="Print its label" />}
      {canManage && (
        <>
          <div className={styles.actions}>
            {location.isActive ? (
              <>
                {location.depth + 1 < maxLevels && (
                  <Button onPress={onAddInside} isDisabled={busy}>
                    <Plus aria-hidden="true" />
                    Add one inside it
                  </Button>
                )}
                <Button onPress={() => setAsking(true)} isPending={busy} isDisabled={busy}>
                  Take it out of use
                </Button>
              </>
            ) : (
              <Button onPress={() => void setInUse(true)} isPending={busy} isDisabled={busy}>
                Put it back in use
              </Button>
            )}
          </div>
          <LocationForm
            location={location}
            ownVersion={ownVersion}
            all={all}
            parentId={location.parentId}
            onSaved={onDone}
          />
          <MoveForm
            location={location}
            all={all}
            onMoved={(text, version) => {
              setOwnVersion(version);
              onDone(text);
            }}
          />
        </>
      )}
      <ConfirmDialog
        isOpen={asking}
        title={`Take ${name} out of use?`}
        confirmLabel="Take it out of use"
        onConfirm={() => void setInUse(false)}
        onCancel={() => setAsking(false)}
      >
        Nothing more can be put in it. It must be empty, and so must every location inside it be out of use. You can put
        it back in use later.
      </ConfirmDialog>
    </div>
  );
}

const blankFields: LocationFields = { code: '', name: '', kind: '', use: 'storage', address: '', order: '0' };

/** A location's details, new or as they are. */
function LocationForm({
  location,
  ownVersion,
  all,
  parentId,
  onSaved,
  onCancel,
}: {
  location?: EvidenceLocation;
  /** The version it has since the user moved it, or took it out of use or put it back, while the details were typed. */
  ownVersion?: number | undefined;
  all: EvidenceLocation[];
  parentId: string | null;
  onSaved: (text: string, id?: string) => void;
  onCancel?: () => void;
}) {
  const formId = `location-${useId().replace(/:/g, '')}`;
  const queryClient = useQueryClient();
  // What the form started from, with its version: a save is against that, whatever has been read again since.
  const [base, setBase] = useState(() => ({
    fields: location ? fieldsOf(location) : blankFields,
    version: location?.version ?? 0,
  }));
  const [v, setV] = useState(base.fields);
  const [errors, setErrors] = useState<Errors>({});
  const [other, setOther] = useState<string[]>([]);
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const [submitCount, setSubmitCount] = useState(0);
  const changed = (Object.keys(v) as (keyof LocationFields)[]).some((k) => v[k] !== base.fields[k]);
  const leave = useUnsavedGuard(changed);
  // Nothing typed, or a new version the user made themselves: the form follows the location as it is read again, and what is
  // typed stays.
  if (location && location.version !== base.version && (!changed || location.version === ownVersion) && !busy) {
    const fields = fieldsOf(location);
    setBase({ fields, version: location.version });
    setV(mergeFields(v, base.fields, fields));
  }
  const set = (name: keyof LocationFields, value: string) => {
    setV((prev) => ({ ...prev, [name]: value }));
    setErrors((prev) => without(prev, name));
  };
  const isFacility = v.kind === String(facilityKind);
  const parent = all.find((l) => l.id === parentId);

  const check = () => {
    const e: Errors = {};
    if (!/^[A-Za-z0-9-]{1,20}$/.test(v.code.trim()))
      e.code = 'Use 1 to 20 letters, digits and dashes, such as MAIN-GEN.';
    if (!v.name.trim()) e.name = 'Give the location a name.';
    if (v.kind === '') e.kind = 'Choose what kind of place it is.';
    if (!/^\d{1,4}$/.test(v.order.trim())) e.order = 'Enter a whole number from 0 to 9999.';
    return e;
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setProblem(undefined);
    setOther([]);
    const found = check();
    setErrors(found);
    setSubmitCount((n) => n + 1);
    if (Object.keys(found).length > 0) return;
    setBusy(true);
    const body = {
      code: v.code.trim().toUpperCase(),
      name: v.name.trim(),
      kind: Number(v.kind) as LocationKind,
      isTemporary: v.use === 'locker',
      address: isFacility ? v.address.trim() || null : null,
      sortOrder: Number(v.order),
    };
    try {
      if (location) {
        const { version } = await updateLocation(location.id, { ...body, expectedVersion: base.version });
        const now = (await reload(queryClient)).find((l) => l.id === location.id);
        const fields = now ? fieldsOf(now) : v;
        setBase({ fields, version: now?.version ?? version });
        setV(fields);
        onSaved(`${body.name} (${body.code}) is saved.`);
      } else {
        const created = await createLocation({ ...body, parentId });
        await reload(queryClient);
        onSaved(`${body.name} (${body.code}) is added.`, created.id);
      }
    } catch (e) {
      const placed = placeServerErrors(
        e,
        (key) =>
          ({ code: 'code', name: 'name', kind: 'kind', address: 'address', sortorder: 'order', istemporary: 'use' })[
            key
          ],
        {
          'evidence-location.code': 'code',
          'evidence-location.code-taken': 'code',
          'evidence-location.code-used': 'code',
          'evidence-location.name': 'name',
          'evidence-location.kind': 'kind',
          'evidence-location.address': 'address',
          'evidence-location.sort-order': 'order',
          'evidence-location.holds-items': 'use',
        },
      );
      if (placed) {
        setErrors(placed.errors);
        setOther(placed.other);
      } else {
        // Someone else may have changed it meanwhile, which the server answers as any other refusal (422 `refused`): it is read
        // again, and when its version moved, what was typed stays and every field left alone takes the saved value, so saving
        // again is accepted and does not undo the other change.
        if (location) {
          const now = (await reload(queryClient)).find((l) => l.id === location.id);
          if (now && now.version !== base.version) {
            const fields = fieldsOf(now);
            setV((typed) => mergeFields(typed, base.fields, fields));
            setBase({ fields, version: now.version });
          }
        }
        setProblem(e);
      }
    } finally {
      setBusy(false);
    }
  };

  const id = (name: string) => fieldId(formId, name);
  return (
    <Form
      id={formId}
      label={location ? 'Location details' : 'Add a location'}
      onSubmit={(e) => void submit(e)}
      className={location ? styles.subform : styles.actForm}
    >
      {location ? (
        <h3 className={styles.subformTitle}>Change its details</h3>
      ) : (
        <p>{parent ? `Inside ${locationLabel(parent, all)}.` : 'At the top, inside no other location.'}</p>
      )}
      <ErrorSummary
        formId={formId}
        errors={asFieldErrors(errors)}
        labels={{ code: 'Code', name: 'Name', kind: 'Kind', use: 'Used for', address: 'Address', order: 'Order' }}
        other={other}
        submitCount={submitCount}
      />
      {problem !== undefined && (
        <ProblemMessage error={problem} action="The location was not saved" onDismiss={() => setProblem(undefined)} />
      )}
      <TextField
        id={id('code')}
        label="Code"
        isRequired
        help="Printed on its label as a barcode. Once a label is printed, or an act or a count records it, the code is fixed."
        value={v.code}
        onChange={(x) => set('code', x)}
        maxLength={20}
        mono
        autoCapitalize="characters"
        spellCheck={false}
        error={errors.code}
      />
      <TextField
        id={id('name')}
        label="Name"
        isRequired
        value={v.name}
        onChange={(x) => set('name', x)}
        maxLength={100}
        error={errors.name}
      />
      <SelectField
        id={id('kind')}
        label="Kind"
        isRequired
        options={locationKindLabels.map((label, i) => ({ id: String(i), label }))}
        selectedKey={v.kind || undefined}
        onSelectionChange={(key) => set('kind', key)}
        placeholder="Choose the kind"
        error={errors.kind}
      />
      <SelectField
        id={id('use')}
        label="Used for"
        isRequired
        options={[
          { id: 'storage', label: 'Storing evidence' },
          { id: 'locker', label: 'Dropping evidence off (a drop locker)' },
        ]}
        selectedKey={v.use}
        onSelectionChange={(key) => set('use', key)}
        error={errors.use}
      />
      {isFacility && (
        <TextField
          id={id('address')}
          label="Address"
          value={v.address}
          onChange={(x) => set('address', x)}
          maxLength={300}
          error={errors.address}
        />
      )}
      <TextField
        id={id('order')}
        label="Order"
        help="Where it stands among those beside it: the lowest number first, then by code."
        inputMode="numeric"
        value={v.order}
        onChange={(x) => set('order', x)}
        maxLength={4}
        error={errors.order}
      />
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isDisabled={busy || (Boolean(location) && !changed)} isPending={busy}>
          {location ? 'Save the location' : 'Add the location'}
        </Button>
        {onCancel && (
          <Button variant="quiet" onPress={onCancel} isDisabled={busy}>
            Cancel
          </Button>
        )}
      </div>
      <ConfirmDialog
        isOpen={leave.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Discard what I typed"
        cancelLabel="Keep editing"
        onConfirm={() => leave.proceed?.()}
        onCancel={() => leave.reset?.()}
      >
        The location you are editing has changes that are not saved.
      </ConfirmDialog>
    </Form>
  );
}

const top = 'top';

/** Moves a location, with everything inside it, under another one or to the top. */
function MoveForm({
  location,
  all,
  onMoved,
}: {
  location: EvidenceLocation;
  all: EvidenceLocation[];
  onMoved: (text: string, version: number | undefined) => void;
}) {
  const formId = `location-move-${useId().replace(/:/g, '')}`;
  const queryClient = useQueryClient();
  const [to, setTo] = useState('');
  const [error, setError] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const targets = [
    ...(location.parentId === null ? [] : [{ id: top, label: 'The top, inside no other location' }]),
    ...moveTargets(location, all).map((l) => ({ id: l.id, label: locationLabel(l, all) })),
  ];
  if (targets.length === 0) return null;
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setProblem(undefined);
    if (!to) return setError('Choose where it goes.');
    setBusy(true);
    try {
      await moveLocation(location.id, to === top ? null : to, location.version);
      const now = await reload(queryClient);
      const moved = now.find((l) => l.id === location.id);
      setTo('');
      onMoved(`Moved: it is now ${moved ? locationLabel(moved, now) : 'where you chose'}.`, moved?.version);
    } catch (e) {
      // It may have been changed meanwhile (422 `refused`): the next try sends the version it has now.
      await reload(queryClient);
      setProblem(e);
    } finally {
      setBusy(false);
    }
  };
  return (
    <Form id={formId} label="Move the location" onSubmit={(e) => void submit(e)} className={styles.subform}>
      <h3 className={styles.subformTitle}>Move it</h3>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="It was not moved" onDismiss={() => setProblem(undefined)} />
      )}
      <SelectField
        // A move done starts the choice afresh (a select keeps what it showed otherwise).
        key={location.parentId ?? top}
        label="Move to"
        isRequired
        help="With every location inside it. It must hold no evidence: an item’s own move is recorded in its chain of custody."
        options={targets}
        selectedKey={to || undefined}
        onSelectionChange={(key) => {
          setTo(key);
          setError(undefined);
        }}
        placeholder="Choose the location"
        error={error}
      />
      <div className={styles.formActions}>
        <Button type="submit" isDisabled={busy} isPending={busy}>
          Move it
        </Button>
      </div>
    </Form>
  );
}
