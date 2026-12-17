// The Texas sexual assault lines (DPS Segment 9; roadmap 1.2 PR 7b), as the classic TexasSexualAssaultPanel: shown only
// to a Texas agency, one line per victim and offender with its Texas sex offense codes. A line with 03, 06 or 08 carries
// its own victim and offender data (the extended block, T-935); blank fields there are filled from the matching NIBRS
// victim and offender when saved. The panel shows when the incident has 11A to 11D, 370 or 64A (the view's
// `offersSexualAssault`), already has a line, or is being edited; otherwise there is nothing to add for it, except a
// standalone 03 or 08 (T-942), which "Add a Texas sexual assault report" opens. Lines change while the report is edited
// under the user's lock, each saved by itself; the commands check every DPS rule, and this only asks. An open editor
// keeps what was typed if the lock lapses, and waits for Modify again, as the segment editors do.
import { useEffect, useState } from 'react';
import { Pencil, Plus, Trash2 } from 'lucide-react';
import type { AgencySettings } from '../../../api/agency';
import { Button } from '../../../components/Button';
import { TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import type { IncidentNibrs, NibrsCodeLists, NibrsTexasCodeLists, TexasSexOffenseLineItem } from './api';
import { EditorFrame, useEditor, WeaponColumn } from './NibrsEditors';
import { BoxSet, CodeSelect, RemovedMeanwhile, SlotColumn } from './NibrsFields';
import {
  extendedLineText,
  isExtendedLine,
  newSexOffenseLineForm,
  segmentAgeHint,
  sexOffenseCodesText,
  sexOffenseLineBlocked,
  sexOffenseLineFormFrom,
  sexOffenseLineSnapshot,
  sexOffenseNumbersHelp,
  type SegmentPerson,
  type SexOffenseLineForm,
} from './texas';
import styles from './nibrs.module.css';
import incidentStyles from '../incidents.module.css';

/** The editor open: `base` is the line as it was opened (empty for a new one), `form` what it opened with. */
type OpenLine = { key: string; base: string; form: SexOffenseLineForm };

export interface SexualAssaultPanelProps {
  nibrs: IncidentNibrs;
  lists: NibrsCodeLists;
  texas: NibrsTexasCodeLists;
  /** The report is edited under this user's lock and the NIBRS segments may change. */
  canWrite: boolean;
  /** No other change is being sent and no other editor of the section is open: the buttons are offered. */
  free: boolean;
  hotkeys: AgencySettings['hotkeys'] | undefined;
  onActivity: () => void;
  /** Sends the line (a new one when `form.lineId` is undefined) after checking nobody changed it since `base`. */
  saveLine: (form: SexOffenseLineForm, base: string) => Promise<void>;
  /** Asks before removing the line (the section's confirmation). */
  removeLine: (line: TexasSexOffenseLineItem) => void;
  /** Whether the editor is open, and whether it holds unsaved input: leaving asks first, and Submit waits for it. */
  onEditor: (open: boolean, hasInput: boolean) => void;
}

export function SexualAssaultPanel(props: SexualAssaultPanelProps) {
  const { nibrs, lists, texas, canWrite, free, onEditor } = props;
  const lines = nibrs.texas?.sexualAssault ?? [];
  const offers = nibrs.texas?.offersSexualAssault ?? false;
  const [open, setOpen] = useState<OpenLine>();
  const [typed, setTyped] = useState<SexOffenseLineForm>();
  const dirty = open !== undefined && typed !== undefined && JSON.stringify(typed) !== JSON.stringify(open.form);
  useEffect(() => {
    onEditor(open !== undefined, dirty);
  }, [open, dirty, onEditor]);
  useEffect(() => () => onEditor(false, false), [onEditor]);

  if (lines.length === 0 && !offers && !canWrite && !open) return null;
  const close = () => {
    setOpen(undefined);
    setTyped(undefined);
  };
  const start = (next: OpenLine) => {
    setTyped(undefined);
    setOpen(next);
  };
  /** The open editor; `moved` when it is shown away from its line (removed meanwhile), so it takes no focus. */
  const editor = (moved = false) =>
    open && (
      <LineEditor
        key={open.key}
        {...props}
        focusOnOpen={!moved}
        initial={typed ?? open.form}
        onForm={setTyped}
        onSave={async (form) => {
          await props.saveLine(form, open.base);
          close();
        }}
        onCancel={() => {
          close();
          focusWhenPresent(() => document.getElementById('nibrs-texas-sexual-assault'));
        }}
      />
    );
  // A line removed meanwhile keeps its editor, with what was typed, at the top, under a warning that says so.
  const orphan = open !== undefined && open.key !== 'new' && !lines.some((l) => l.id === open.key);
  return (
    <section className={styles.block} aria-labelledby="nibrs-texas-sexual-assault">
      <div className={styles.blockHead}>
        <h3
          id="nibrs-texas-sexual-assault"
          tabIndex={-1}
          className={[styles.blockTitle, incidentStyles.anchorTarget].join(' ')}
        >
          Sexual assault (Texas Segment 9)
        </h3>
        {canWrite && !open && (
          <div className={styles.actions}>
            <Button
              onPress={() => start({ key: 'new', base: '', form: newSexOffenseLineForm(nibrs, lines) })}
              isDisabled={!free}
            >
              <Plus aria-hidden="true" />
              {lines.length > 0 || offers ? 'Add a line' : 'Add a Texas sexual assault report'}
            </Button>
          </div>
        )}
      </div>
      {canWrite && lines.length === 0 && !offers && !open && (
        <p className={styles.muted}>
          For an indecency by exposure (03) or a Group B indecent assault (08) with no Group A offense.
        </p>
      )}
      {open?.key === 'new' && editor()}
      {orphan && <RemovedMeanwhile what="line">{editor(true)}</RemovedMeanwhile>}
      {lines.length > 0 ? (
        <ul className={styles.entries}>
          {lines.map((line) => (
            <li key={line.id} className={styles.entry}>
              <div className={styles.entryHead}>
                <h4 className={styles.entryTitle}>{line.label}</h4>
              </div>
              <p>{sexOffenseCodesText(line.line.codes, texas)}</p>
              {line.line.extended && <p className={styles.muted}>{extendedLineText(line.line.extended, lists)}</p>}
              {canWrite && !open && (
                <div className={styles.actions}>
                  <Button
                    variant="quiet"
                    isDisabled={!free}
                    onPress={() =>
                      start({ key: line.id, base: sexOffenseLineSnapshot(line), form: sexOffenseLineFormFrom(line) })
                    }
                  >
                    <Pencil aria-hidden="true" />
                    Edit <span className="sr-only">{line.label}</span>
                  </Button>
                  <Button variant="quiet" isDisabled={!free} onPress={() => props.removeLine(line)}>
                    <Trash2 aria-hidden="true" />
                    Remove <span className="sr-only">{line.label}</span>
                  </Button>
                </div>
              )}
              {open?.key === line.id && editor()}
            </li>
          ))}
        </ul>
      ) : (
        offers && (
          <p className={styles.muted}>No line yet. DPS expects one for each victim and offender of a sexual assault.</p>
        )
      )}
    </section>
  );
}

function LineEditor({
  nibrs,
  lists,
  texas,
  canWrite,
  hotkeys,
  onActivity,
  focusOnOpen,
  initial,
  onForm,
  onSave,
  onCancel,
}: SexualAssaultPanelProps & {
  focusOnOpen: boolean;
  initial: SexOffenseLineForm;
  onForm: (form: SexOffenseLineForm) => void;
  onSave: (form: SexOffenseLineForm) => Promise<void>;
  onCancel: () => void;
}) {
  const { form, update, problem, setProblem, saving, save } = useEditor({ initial, onSave, onActivity, onForm });
  const id = form.lineId ? `nibrs-seg9-${form.lineId}` : 'nibrs-seg9-new';
  const extended = isExtendedLine(form, texas);
  const sized = (list: NibrsCodeLists['injury'], max: number) => ({ ...list, maxValues: max });
  return (
    <EditorFrame
      id={id}
      title={form.lineId ? 'Edit the sexual assault line' : 'Add a sexual assault line'}
      canSave={canWrite}
      focusOnOpen={focusOnOpen}
      blocked={sexOffenseLineBlocked(form)}
      hotkeys={hotkeys}
      problem={problem}
      onDismissProblem={() => setProblem(undefined)}
      saving={saving}
      onSave={() => void save()}
      onCancel={onCancel}
    >
      <div className={styles.fieldGrid}>
        <TextField
          id={`${id}-victim`}
          label="Victim number"
          isRequired
          inputMode="numeric"
          maxLength={String(texas.maxVictimSequence).length}
          value={form.victim}
          onChange={(victim) => update({ victim })}
        />
        <TextField
          id={`${id}-offender`}
          label="Offender number"
          isRequired
          inputMode="numeric"
          maxLength={String(texas.maxOffenderSequence).length}
          value={form.offender}
          onChange={(offender) => update({ offender })}
        />
      </div>
      <p className={styles.muted}>{sexOffenseNumbersHelp(nibrs, texas)}</p>
      <BoxSet
        id={`${id}-codes`}
        legend="Texas sex offenses"
        list={texas.sexOffense}
        values={form.codes}
        onChange={(codes) => update({ codes })}
      />
      {extended && (
        <>
          <p className={styles.muted}>
            A line with {texas.extendedCodes.join(', ')} carries its own victim and offender data. Blank fields are
            filled from the matching NIBRS victim and offender when you save. Fields already filled are kept, even when
            you change the numbers: clear them to take the new victim's or offender's.
          </p>
          <SegmentPersonFields
            id={`${id}-victim-person`}
            who="Victim"
            person={form.victimPerson}
            lists={lists}
            victim
            onChange={(change) => update((f) => ({ ...f, victimPerson: { ...f.victimPerson, ...change } }))}
          />
          <SegmentPersonFields
            id={`${id}-offender-person`}
            who="Offender"
            person={form.offenderPerson}
            lists={lists}
            victim={false}
            onChange={(change) => update((f) => ({ ...f, offenderPerson: { ...f.offenderPerson, ...change } }))}
          />
          <div className={styles.fieldGrid}>
            <CodeSelect
              id={`${id}-relationship`}
              label="Relationship of the victim to the offender"
              list={lists.relationship}
              value={form.relationship}
              onChange={(relationship) => update({ relationship })}
            />
            <CodeSelect
              id={`${id}-location`}
              label="Location type"
              list={lists.locationType}
              value={form.locationType}
              onChange={(locationType) => update({ locationType })}
            />
          </div>
          <WeaponColumn
            id={`${id}-weapons`}
            legend="Weapons or force"
            lists={lists}
            max={texas.maxExtendedWeapons}
            weapons={form.weapons}
            notAllowed={[]}
            onChange={(weapons) => update({ weapons })}
          />
          <BoxSet
            id={`${id}-injuries`}
            legend="Injuries"
            list={sized(lists.injury, texas.maxExtendedInjuries)}
            values={form.injuries}
            onChange={(injuries) => update({ injuries })}
          />
          <BoxSet
            id={`${id}-using`}
            legend="Offender suspected of using"
            list={sized(lists.offenderSuspectedOfUsing, texas.maxExtendedSuspectedOfUsing)}
            values={form.using}
            onChange={(using) => update({ using })}
          />
          <SlotColumn
            id={`${id}-bias`}
            legend="Bias motivation"
            list={sized(lists.biasMotivation, texas.maxExtendedBias)}
            values={form.bias}
            onChange={(bias) => update({ bias })}
          />
        </>
      )}
    </EditorFrame>
  );
}

function SegmentPersonFields({
  id,
  who,
  person,
  lists,
  victim,
  onChange,
}: {
  id: string;
  who: string;
  person: SegmentPerson;
  lists: NibrsCodeLists;
  victim: boolean;
  onChange: (change: Partial<SegmentPerson>) => void;
}) {
  return (
    <fieldset className={styles.fieldset}>
      <legend>{who}</legend>
      <div className={styles.fieldGrid}>
        <TextField
          id={`${id}-age`}
          label={`${who} age`}
          value={person.age}
          onChange={(age) => onChange({ age })}
          // NibrsAge: two characters, or four for a range.
          maxLength={4}
          mono
          description={segmentAgeHint(lists, victim)}
        />
        <CodeSelect
          id={`${id}-sex`}
          label={`${who} sex`}
          list={lists.sex}
          value={person.sex}
          onChange={(sex) => onChange({ sex })}
        />
        <CodeSelect
          id={`${id}-race`}
          label={`${who} race`}
          list={lists.race}
          value={person.race}
          onChange={(race) => onChange({ race })}
        />
        <CodeSelect
          id={`${id}-ethnicity`}
          label={`${who} ethnicity`}
          list={lists.ethnicity}
          value={person.ethnicity}
          onChange={(ethnicity) => onChange({ ethnicity })}
        />
      </div>
    </fieldset>
  );
}
