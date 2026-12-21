// The offense, victim and offender editors of the NIBRS section, as IncidentNibrsSection.razor's forms: a field appears
// only where the offense, the victim's type or its offenses use it, and every value offered comes from the server's
// code lists (forms.ts). Each editor is saved by itself while the report is edited under its lock; the report's
// hotkeys stop inside it (Save saves the editor, Release does nothing). If the lock lapses or is lost, the editor keeps
// what was typed and waits for Modify again: typed values are never thrown away by the screen.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import type { AgencySettings } from '../../../api/agency';
import { ApiProblem } from '../../../api/problems';
import { Button } from '../../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { useContainHotkeys } from '../../../layout/containHotkeys';
import type { ReportPersons } from '../people';
import type { IncidentNibrs, NibrsCodeLists } from './api';
import { Building2 } from 'lucide-react';
import { BoxSet, CodeSelect, NameLink, OrganizationLink, PersonFields, SaveProblem, SlotColumn } from './NibrsFields';
import {
  fieldsOf,
  meaningOf,
  offenseLabel,
  premisesNumber,
  relatableOffenders,
  relationshipsFull,
  setSlot,
  slotCount,
  slotOptions,
  usesPremisesEntered,
  victimFields,
  victimTypeOptions,
  withName,
  withOrganization,
  type OffenderForm,
  type OffenseForm,
  type VictimForm,
} from './forms';
import { reportPersonChoices } from './reportPeople';
import styles from './nibrs.module.css';

export interface EditorProps<T> {
  initial: T;
  nibrs: IncidentNibrs;
  lists: NibrsCodeLists;
  /** Whether the report is being edited under this user's lock: Save waits for it. */
  canSave: boolean;
  hotkeys: AgencySettings['hotkeys'] | undefined;
  canSearchNames: boolean;
  canCreateNames: boolean;
  /** The people on the report (GET /incidents/{id}/persons), offered first where a person is linked; none until read. */
  reportPeople?: ReportPersons | undefined;
  onSave: (form: T) => Promise<void>;
  onCancel: () => void;
  /** Input in the editor is activity on the report, renewing its lock. */
  onActivity: () => void;
  /** Whether the first control takes the focus when the editor appears (not when it moves, its entry removed). */
  focusOnOpen?: boolean;
  /** What the editor holds now, after each change: the section keeps it (leaving asks first, Submit waits for it). */
  onForm?: (form: T) => void;
}

/**
 * The frame every editor shares: its heading, the refusal, Save and Cancel, the hotkeys kept inside, the first focus.
 * The Texas panels' editors use it too (SexualAssaultPanel, DrugSeizurePanel).
 */
export function EditorFrame({
  id,
  title,
  canSave,
  blocked,
  hotkeys,
  problem,
  onDismissProblem,
  saving,
  onSave,
  onCancel,
  focusOnOpen = true,
  children,
}: {
  id: string;
  title: string;
  canSave: boolean;
  focusOnOpen?: boolean | undefined;
  /** Why Save is not offered yet, when the form itself is not complete. */
  blocked: string | undefined;
  hotkeys: AgencySettings['hotkeys'] | undefined;
  problem: unknown;
  onDismissProblem: () => void;
  saving: boolean;
  onSave: () => void;
  onCancel: () => void;
  children: ReactNode;
}) {
  const ref = useRef<HTMLElement>(null);
  useContainHotkeys(
    ref,
    hotkeys,
    () => {
      if (canSave && !blocked && !saving) onSave();
    },
    // The note below asks for Modify while the report is not being edited: the key reaches the screen from here.
    !canSave,
  );
  // A refused save takes the focus, at the editor's top, so a keyboard or screen reader user hears why.
  const problemRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (problem !== undefined) focusWhenPresent(() => problemRef.current);
  }, [problem]);
  useEffect(() => {
    // The first control takes the focus when the editor opens.
    if (focusOnOpen)
      focusWhenPresent(() => ref.current?.querySelector<HTMLElement>('input, textarea, button:not([data-info-tip])'));
    // eslint-disable-next-line react-hooks/exhaustive-deps -- on opening only
  }, []);
  return (
    <section ref={ref} className={styles.subform} aria-labelledby={`${id}-title`} id={id}>
      <h4 id={`${id}-title`}>{title}</h4>
      {problem !== undefined && (
        <div ref={problemRef} tabIndex={-1}>
          <SaveProblem error={problem} action="Could not save" onDismiss={onDismissProblem} />
        </div>
      )}
      {children}
      {!canSave && (
        <p className={styles.muted}>
          The report is not being edited by you now, so this cannot be saved. What you typed stays here: where Modify is
          offered, press it to save this.
        </p>
      )}
      {canSave && blocked && <p className={styles.muted}>{blocked}</p>}
      <div className={styles.actions}>
        <Button variant="primary" onPress={onSave} isDisabled={!canSave || Boolean(blocked) || saving}>
          {saving ? 'Saving…' : 'Save'}
        </Button>
        <Button onPress={onCancel} isDisabled={saving}>
          Cancel
        </Button>
      </div>
    </section>
  );
}

/** The editor's state and its save: a refusal stays beside the form, with what was typed; a lock refusal is the banner's. */
export function useEditor<T>({
  initial,
  onSave,
  onActivity,
  onForm,
}: Pick<EditorProps<T>, 'initial' | 'onSave' | 'onActivity' | 'onForm'>) {
  const [form, setForm] = useState<T>(initial);
  useEffect(() => {
    onForm?.(form);
  }, [form, onForm]);
  const [problem, setProblem] = useState<unknown>();
  const [saving, setSaving] = useState(false);
  const update = (change: Partial<T> | ((f: T) => T)) => {
    onActivity();
    setForm((f) => (typeof change === 'function' ? change(f) : { ...f, ...change }));
  };
  const save = async () => {
    if (saving) return;
    setSaving(true);
    setProblem(undefined);
    try {
      await onSave(form);
    } catch (e) {
      if (!(e instanceof ApiProblem && e.isLockConflict)) setProblem(e);
    } finally {
      setSaving(false);
    }
  };
  return { form, update, problem, setProblem, saving, save };
}

// ---------------------------------------------------------------------------------------------------------------

export function OffenseEditor(props: EditorProps<OffenseForm>) {
  const { nibrs, lists, canSave, hotkeys, onCancel } = props;
  const { form, update, problem, setProblem, saving, save } = useEditor(props);
  const id = form.id ? `nibrs-offense-${form.id}` : 'nibrs-offense-new';
  const fields = fieldsOf(lists, form.code);
  const rules = lists.rules;
  // One offense segment per code (error 262): a code already on the incident is not offered again.
  const taken = new Set(nibrs.offenses.filter((o) => o.id !== form.id).map((o) => o.offenseCode));
  const suggested = [...new Set(nibrs.charges.flatMap((c) => c.groupACandidates.map((g) => g.code)))].filter(
    (code) => !taken.has(code) && fieldsOf(lists, code),
  );
  const offenseOptions = [
    { id: '', label: 'Choose the offense' },
    ...suggested.map((code) => ({ id: code, label: `${offenseLabel(lists, code)} (suggested by the charges)` })),
    ...lists.offenses
      .filter((o) => !suggested.includes(o.code) && (!taken.has(o.code) || o.code === form.code))
      .map((o) => ({ id: o.code, label: `${o.code} ${o.name} (against ${o.crimeAgainst.toLowerCase()})` })),
    // A saved code the lists no longer hold stays on screen as it is.
    ...(form.code && !fieldsOf(lists, form.code) ? [{ id: form.code, label: form.code }] : []),
  ];
  const premises = usesPremisesEntered(fields, form.locationType);
  const premisesError =
    premises && premisesNumber(form.premisesEntered) === undefined ? 'Enter a whole number.' : undefined;
  const notAllowedWeapons = fields?.weaponsNotAllowed ?? [];
  return (
    <EditorFrame
      id={id}
      title={form.id ? `Edit offense ${offenseLabel(lists, form.code)}` : 'Add an offense'}
      canSave={canSave}
      focusOnOpen={props.focusOnOpen}
      blocked={!form.code ? 'Choose the offense to save it.' : premisesError}
      hotkeys={hotkeys}
      problem={problem}
      onDismissProblem={() => setProblem(undefined)}
      saving={saving}
      onSave={() => void save()}
      onCancel={onCancel}
    >
      <div className={styles.fieldGrid}>
        <SelectField
          id={`${id}-code`}
          label="Offense (DE 6)"
          isRequired
          options={offenseOptions}
          selectedKey={form.code}
          onSelectionChange={(code) => update({ code })}
          description={
            form.id ? 'A different offense reclassifies this one; its victims stay connected to it.' : undefined
          }
        />
        <CodeSelect
          id={`${id}-ac`}
          label="Attempted or completed (DE 7)"
          list={lists.attemptedCompleted}
          value={form.attemptedCompleted}
          onChange={(attemptedCompleted) => update({ attemptedCompleted })}
          description={fields?.mustBeCompleted ? 'This offense is always reported as completed (edit 256).' : undefined}
        />
        <CodeSelect
          id={`${id}-location`}
          label="Location type (DE 9)"
          list={lists.locationType}
          value={form.locationType}
          onChange={(locationType) => update({ locationType })}
          // Cyberspace only for an offense that allows it (edit 205).
          keep={(code) => code !== rules.cyberspaceLocationType || !fields || fields.allowsCyberspace}
        />
        {fields?.usesMethodOfEntry && (
          <CodeSelect
            id={`${id}-entry`}
            label="Method of entry (DE 11)"
            list={lists.methodOfEntry}
            value={form.methodOfEntry}
            onChange={(methodOfEntry) => update({ methodOfEntry })}
          />
        )}
        {premises && (
          <TextField
            id={`${id}-premises`}
            label="Rooms or units entered (DE 10)"
            value={form.premisesEntered}
            onChange={(premisesEntered) => update({ premisesEntered })}
            maxLength={String(rules.maxPremisesEntered).length}
            description={`1 to ${rules.maxPremisesEntered}.`}
            error={premisesError}
          />
        )}
      </div>
      <BoxSet
        id={`${id}-using`}
        legend="Offender suspected of using (DE 8)"
        list={lists.offenderSuspectedOfUsing}
        values={form.using}
        onChange={(using) => update({ using })}
      />
      <SlotColumn
        id={`${id}-bias`}
        legend="Bias motivation (DE 8A)"
        list={lists.biasMotivation}
        values={form.bias}
        onChange={(bias) => update({ bias })}
        allowed={fields && fields.onlyBiasMotivations.length > 0 ? fields.onlyBiasMotivations : undefined}
      />
      {fields?.usesWeapons && (
        <WeaponColumn
          id={`${id}-weapons`}
          lists={lists}
          weapons={form.weapons}
          notAllowed={notAllowedWeapons}
          onChange={(weapons) => update({ weapons })}
        />
      )}
      {fields && fields.criminalActivities.length > 0 && (
        <SlotColumn
          id={`${id}-activities`}
          legend={`Criminal activity or gang information (DE 12)${fields.requiresCriminalActivity ? '' : ', if any'}`}
          list={lists.criminalActivity}
          values={form.activities}
          onChange={(activities) => update({ activities })}
          allowed={fields.criminalActivities}
        />
      )}
    </EditorFrame>
  );
}

/**
 * DE 13: a column of selects, each firearm with its "automatic" box (edit 255). A Texas Segment 9 line's weapons use it
 * with their own legend and limit (`max`, the list's own otherwise).
 */
export function WeaponColumn({
  id,
  lists,
  weapons,
  notAllowed,
  onChange,
  legend = 'Weapon or force (DE 13)',
  max,
}: {
  id: string;
  lists: NibrsCodeLists;
  weapons: { code: string; automatic: boolean }[];
  notAllowed: readonly string[];
  onChange: (weapons: { code: string; automatic: boolean }[]) => void;
  legend?: string;
  max?: number;
}) {
  const list = max === undefined ? lists.weaponForce : { ...lists.weaponForce, maxValues: max };
  const codes = weapons.map((w) => w.code);
  const allowed = list.codes.map((c) => c.code).filter((c) => !notAllowed.includes(c));
  const count = slotCount(codes, list);
  const set = (index: number, code: string) => {
    const next = setSlot(codes, index, code, list);
    onChange(next.map((c) => ({ code: c, automatic: weapons.find((w) => w.code === c)?.automatic ?? false })));
  };
  return (
    <fieldset className={styles.fieldset} id={id} tabIndex={-1}>
      <legend>{legend}</legend>
      {Array.from({ length: count }, (_, i) => (
        <div className={styles.slotRow} key={i}>
          <SelectField
            id={`${id}-${i}`}
            label={`Value ${i + 1}`}
            options={slotOptions(codes, i, list, allowed)}
            selectedKey={codes[i] ?? ''}
            onSelectionChange={(code) => set(i, code)}
          />
          {lists.rules.automaticWeapons.includes(codes[i] ?? '') && (
            <CheckboxField
              id={`${id}-${i}-automatic`}
              label="Automatic"
              isSelected={weapons[i]?.automatic ?? false}
              onChange={(automatic) => onChange(weapons.map((w, j) => (j === i ? { ...w, automatic } : w)))}
            />
          )}
        </div>
      ))}
      <p className={styles.muted}>Up to {list.maxValues} values.</p>
    </fieldset>
  );
}

// ---------------------------------------------------------------------------------------------------------------

export function VictimEditor(props: EditorProps<VictimForm>) {
  const { nibrs, lists, canSave, hotkeys, onCancel, canSearchNames, canCreateNames, onActivity, reportPeople } = props;
  const { form, update, problem, setProblem, saving, save } = useEditor(props);
  const id = form.id ? `nibrs-victim-${form.id}` : 'nibrs-victim-new';
  const f = victimFields(form, lists);
  const offenders = relatableOffenders(nibrs);
  const full = relationshipsFull(form, lists);
  const types = victimTypeOptions(form, f, lists);
  // The officer type follows the offenses ticked (allowsOfficerVictim): say so where an offense here would allow it.
  const officerLater =
    !types.some((t) => t.id === lists.rules.officerVictimType) &&
    nibrs.offenses.some((o) => fieldsOf(lists, o.offenseCode)?.allowsOfficerVictim);
  // Roadmap 1.13, D17: the report's organizations, for an organization victim; and, while a new victim's type is still the
  // form's guess of an individual, one press links one of them and sets the type its own suggests.
  const organizations = canSearchNames
    ? reportPersonChoices(reportPeople, nibrs, 'victim', {
        entryId: form.id,
        linkedNameId: form.organizationId,
        organizations: true,
      })
    : [];
  const showOrganization = f.isOrganization || !form.type;
  const offerOrganizationFirst = !form.typeChosen && f.isPerson && organizations.length > 0;
  const linkOrganization = (organization: Parameters<typeof withOrganization>[1]) =>
    update((v) => withOrganization(v, organization, lists));
  return (
    <EditorFrame
      id={id}
      title={form.id ? 'Edit victim' : 'Add a victim'}
      canSave={canSave}
      focusOnOpen={props.focusOnOpen}
      blocked={!form.type ? 'Choose the type of victim to save it.' : undefined}
      hotkeys={hotkeys}
      problem={problem}
      onDismissProblem={() => setProblem(undefined)}
      saving={saving}
      onSave={() => void save()}
      onCancel={onCancel}
    >
      <div className={styles.fieldGrid}>
        <SelectField
          id={`${id}-type`}
          label="Type of victim (DE 25)"
          isRequired
          options={types}
          description={
            form.nameWithheld
              ? 'The name linked here is withheld from you, so the victim keeps its kind of type: only a user who may see the name can change it to another kind.'
              : officerLater
                ? `${meaningOf(lists.victimType, lists.rules.officerVictimType)} is offered once an offense that allows it is ticked below.`
                : undefined
          }
          selectedKey={form.type}
          onSelectionChange={(type) => update({ type, typeChosen: true })}
        />
      </div>
      {offerOrganizationFirst && (
        <fieldset className={styles.fieldset} id={`${id}-organization-first`}>
          <legend>Or the victim is an organization on this report</legend>
          <div className={styles.actions}>
            {organizations.map((o) => (
              <Button
                key={o.nameId}
                onPress={() => {
                  linkOrganization({ id: o.nameId, label: o.label, organizationType: o.organizationType });
                  focusWhenPresent(() => document.getElementById(`${id}-type`));
                }}
              >
                <Building2 aria-hidden="true" />
                <span className="sr-only">Link</span> {o.label} ({o.detail})
              </Button>
            ))}
          </div>
          <p className={styles.muted}>Linking one sets the type of victim its own type suggests.</p>
        </fieldset>
      )}
      <fieldset className={styles.fieldset} id={`${id}-offenses`} tabIndex={-1}>
        <legend>Offenses against this victim (DE 24)</legend>
        <div className={styles.boxes}>
          {nibrs.offenses.map((o) => (
            <CheckboxField
              key={o.id}
              id={`${id}-offense-${o.offenseCode}`}
              label={offenseLabel(lists, o.offenseCode)}
              isSelected={form.offenseCodes.includes(o.offenseCode)}
              onChange={(on) =>
                update((v) => ({
                  ...v,
                  offenseCodes: on
                    ? nibrs.offenses
                        .map((x) => x.offenseCode)
                        .filter((c) => c === o.offenseCode || v.offenseCodes.includes(c))
                    : v.offenseCodes.filter((c) => c !== o.offenseCode),
                }))
              }
            />
          ))}
        </div>
      </fieldset>
      {f.isPerson && (
        <>
          <NameLink
            idPrefix={id}
            form={form}
            canSearch={canSearchNames}
            canCreate={canCreateNames}
            fromReport={reportPersonChoices(reportPeople, nibrs, 'victim', {
              entryId: form.id,
              linkedNameId: form.nameId,
            })}
            onActivity={onActivity}
            onChange={(name) => update((v) => withName(v, name))}
          />
          <PersonFields idPrefix={id} form={form} lists={lists} victim onChange={(change) => update(change)} />
          <div className={styles.fieldGrid}>
            <CodeSelect
              id={`${id}-resident`}
              label="Resident status (DE 30)"
              list={lists.residentStatus}
              value={form.resident}
              onChange={(resident) => update({ resident })}
            />
          </div>
        </>
      )}
      {showOrganization && (
        <OrganizationLink
          idPrefix={id}
          organizationId={form.organizationId}
          organizationLabel={form.organizationLabel}
          nameWithheld={form.nameWithheld}
          canSearch={canSearchNames}
          suggests={!form.typeChosen}
          fromReport={organizations}
          onActivity={onActivity}
          onChange={linkOrganization}
        />
      )}
      {f.isOfficer && (
        <div className={styles.fieldGrid}>
          <CodeSelect
            id={`${id}-officer-activity`}
            label="Officer activity (DE 25A)"
            list={lists.officerActivity}
            value={form.officerActivity}
            onChange={(officerActivity) => update({ officerActivity })}
          />
          <CodeSelect
            id={`${id}-officer-assignment`}
            label="Officer assignment (DE 25B)"
            list={lists.officerAssignment}
            value={form.officerAssignment}
            onChange={(officerAssignment) => update({ officerAssignment })}
          />
          <TextField
            id={`${id}-officer-ori`}
            label="Officer's agency ORI, if not ours (DE 25C)"
            value={form.officerOri}
            onChange={(officerOri) => update({ officerOri })}
            maxLength={lists.rules.oriLength}
            mono
            description={`${lists.rules.oriLength} capital letters and digits.`}
          />
        </div>
      )}
      {f.circumstances.length > 0 && (
        <>
          <SlotColumn
            id={`${id}-circumstances`}
            legend="Circumstances (DE 31)"
            list={lists.circumstances}
            values={form.circumstances}
            onChange={(circumstances) => update({ circumstances })}
            allowed={f.circumstances}
          />
          {f.usesJustifiable && (
            <div className={styles.fieldGrid}>
              <CodeSelect
                id={`${id}-justifiable`}
                label="Justifiable homicide circumstance (DE 32)"
                list={lists.justifiableHomicideCircumstance}
                value={form.justifiable}
                onChange={(justifiable) => update({ justifiable })}
              />
            </div>
          )}
        </>
      )}
      {f.isPerson && f.usesInjury && (
        <BoxSet
          id={`${id}-injuries`}
          legend="Injury (DE 33)"
          list={lists.injury}
          values={form.injuries}
          onChange={(injuries) => update({ injuries })}
        />
      )}
      {f.isPerson && offenders.length > 0 && (
        <fieldset className={styles.fieldset} id={`${id}-relationships`} tabIndex={-1}>
          <legend>
            Relationship to each offender (DE 35){f.requiresRelationships ? '' : ', optional for these offenses'}
          </legend>
          {full && offenders.length > lists.rules.maxRelationships && (
            <p className={styles.muted}>
              A victim is related to at most {lists.rules.maxRelationships} offenders. Set one to "Not set" to relate
              another.
            </p>
          )}
          <div className={styles.fieldGrid}>
            {offenders.map((o) => (
              <CodeSelect
                key={o.id}
                id={`${id}-relationship-${o.sequenceNumber}`}
                label={`Offender ${o.sequenceLabel}${o.nameDisplay ? ` (${o.nameDisplay})` : ''}`}
                list={lists.relationship}
                keep={full && !form.relationships[o.sequenceNumber] ? () => false : undefined}
                value={form.relationships[o.sequenceNumber] ?? ''}
                onChange={(code) =>
                  update((v) => ({ ...v, relationships: { ...v.relationships, [o.sequenceNumber]: code } }))
                }
              />
            ))}
          </div>
        </fieldset>
      )}
    </EditorFrame>
  );
}

// ---------------------------------------------------------------------------------------------------------------

export function OffenderEditor(props: EditorProps<OffenderForm>) {
  const { nibrs, lists, canSave, hotkeys, onCancel, canSearchNames, canCreateNames, onActivity, reportPeople } = props;
  const { form, update, problem, setProblem, saving, save } = useEditor(props);
  const id = form.id ? `nibrs-offender-${form.id}` : 'nibrs-offender-new';
  return (
    <EditorFrame
      id={id}
      title={form.id ? 'Edit offender' : 'Add an offender'}
      canSave={canSave}
      focusOnOpen={props.focusOnOpen}
      blocked={undefined}
      hotkeys={hotkeys}
      problem={problem}
      onDismissProblem={() => setProblem(undefined)}
      saving={saving}
      onSave={() => void save()}
      onCancel={onCancel}
    >
      <NameLink
        idPrefix={id}
        form={form}
        canSearch={canSearchNames}
        canCreate={canCreateNames}
        fromReport={reportPersonChoices(reportPeople, nibrs, 'offender', {
          entryId: form.id,
          linkedNameId: form.nameId,
        })}
        onActivity={onActivity}
        onChange={(name) => update((o) => withName(o, name))}
      />
      <PersonFields idPrefix={id} form={form} lists={lists} victim={false} onChange={(change) => update(change)} />
      <p className={styles.muted}>Enter what witnesses saw; choose Unknown for what they could not tell.</p>
    </EditorFrame>
  );
}
