// The incident's Administrative Segment, as IncidentNibrsSection.razor's Administrative block: the agency's ORI (DE 1),
// cargo theft (DE 2A) where the agency reports it and an offense uses it, "cleared by arrest" (derived from the
// arrestees), and the exceptional clearance (DE 4, DE 5) with its reason and the four conditions. Cargo theft follows
// the segments' lock rules; the clearance takes no lock, needs incident.clear, and is offered only where the incident's
// case allows it (the view's refusals, CaseClearance's rule), never on a voided, archived or deleted report.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import type { AgencySettings } from '../../../api/agency';
import { ApiProblem } from '../../../api/problems';
import { Button } from '../../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { StatusMessage } from '../../../components/StatusMessage';
import { useContainHotkeys } from '../../../layout/containHotkeys';
import { formatCalendarDate } from '../people';
import type { NibrsAdministrative, NibrsCodeLists } from './api';
import { CodeSelect, SaveProblem } from './NibrsFields';
import { useHold, type HoldReporter } from './NibrsPart';
import styles from './nibrs.module.css';
import { Dd, StandIn } from '../../../components/Value';

export interface AdministrativePanelProps {
  admin: NibrsAdministrative;
  /** Beside the cargo theft answer, that the entry page filled it in (E16). */
  cargoMark?: ReactNode;
  lists: NibrsCodeLists;
  /** The segment answers may change: the report is edited under this user's lock. */
  canWrite: boolean;
  /** incident.clear, on a report whose clearance may still change (not voided, archived or deleted). */
  canClear: boolean;
  /** admin.config: where to set the agency's ORI. */
  canConfigure: boolean;
  /** Whether this user is editing the report: a lock refusal is then the banner's to show. */
  editing: boolean;
  /** The agency's date today, yyyy-mm-dd: a clearance is not dated after it. */
  today: string;
  setCargoTheft: (value: boolean | null) => Promise<void>;
  setClearance: (code: string, date: string, conditionsConfirmed: boolean, reason: string) => Promise<void>;
  removeClearance: (reason: string) => Promise<void>;
  onActivity: () => void;
  /** The report's hotkeys, kept out of the clearance form: Save there saves the clearance, Escape releases nothing. */
  hotkeys?: AgencySettings['hotkeys'] | undefined;
  /** Whether the clearance form holds input that is not saved: leaving asks first. */
  onDraft?: (hasInput: boolean) => void;
  /** Whether the panel holds a form, an answer being sent or a refusal: the section then stays open. */
  onHold?: HoldReporter;
}

/** Why the incident's case refuses changing the exceptional clearance here, for whoever may change it; null when it does not. */
export const clearanceRefusal = (admin: NibrsAdministrative) =>
  admin.clearanceSetRefusal &&
  admin.clearanceRemoveRefusal &&
  admin.clearanceRemoveRefusal !== admin.clearanceSetRefusal
    ? `${admin.clearanceSetRefusal} ${admin.clearanceRemoveRefusal}`
    : (admin.clearanceSetRefusal ?? (admin.exceptionalClearance ? admin.clearanceRemoveRefusal : null));

type Form =
  { kind: 'set'; code: string; date: string; confirmed: boolean; reason: string } | { kind: 'remove'; reason: string };

const cargoOptions = [
  { id: '', label: 'Not answered' },
  { id: 'Y', label: 'Yes' },
  { id: 'N', label: 'No' },
];

export function AdministrativePanel(props: AdministrativePanelProps) {
  const { admin, lists, canWrite, canClear, canConfigure, editing, today } = props;
  const [form, setForm] = useState<Form>();
  const [problem, setProblem] = useState<unknown>();
  const [cargoProblem, setCargoProblem] = useState<unknown>();
  // How many answers are on their way: another can be picked before the first is back.
  const [cargoSending, setCargoSending] = useState(0);
  const [saving, setSaving] = useState(false);
  const [touched, setTouched] = useState(false);
  const lineRef = useRef<HTMLParagraphElement>(null);
  const problemRef = useRef<HTMLDivElement>(null);
  // A refused clearance takes the focus, at the form's top, so a keyboard or screen reader user hears why.
  useEffect(() => {
    if (problem !== undefined) focusWhenPresent(() => problemRef.current);
  }, [problem]);
  const rules = lists.rules;
  const { onDraft } = props;
  useEffect(() => {
    onDraft?.(form !== undefined && touched);
    return () => onDraft?.(false);
  }, [form, touched, onDraft]);
  useHold(props.onHold, 'administrative', form !== undefined || cargoProblem !== undefined || cargoSending > 0);

  // DE 2A is asked only where the agency reports it, for the offenses it applies to, or to clear an answer left from an
  // offense since removed (the classic page's rule, from the view's flags).
  const showCargoTheft = admin.reportsCargoTheft && (admin.usesCargoTheft || admin.cargoTheft != null);
  const cargoValue = admin.cargoTheft == null ? '' : admin.cargoTheft ? 'Y' : 'N';
  const refusal = clearanceRefusal(admin);

  const shown = (e: unknown) => !(editing && e instanceof ApiProblem && e.isLockConflict);
  const open = (next: Form) => {
    setProblem(undefined);
    setTouched(false);
    setForm(next);
    focusWhenPresent(() =>
      document.querySelector<HTMLElement>(
        '#nibrs-clearance-form input, #nibrs-clearance-form textarea, #nibrs-clearance-form button:not([data-info-tip])',
      ),
    );
  };
  const close = () => {
    setForm(undefined);
    setTouched(false);
    setProblem(undefined);
    focusWhenPresent(() => lineRef.current);
  };
  const send = async () => {
    if (!form || saving) return;
    setSaving(true);
    setProblem(undefined);
    try {
      if (form.kind === 'set') await props.setClearance(form.code, form.date, form.confirmed, form.reason);
      else await props.removeClearance(form.reason);
      // The section says it is saved, and that message takes the focus.
      setForm(undefined);
      setTouched(false);
    } catch (e) {
      if (shown(e)) setProblem(e);
    } finally {
      setSaving(false);
    }
  };
  const change = (next: Partial<Form>) => {
    props.onActivity();
    setTouched(true);
    setForm((f) => (f ? ({ ...f, ...next } as Form) : f));
  };

  return (
    <div className={styles.block}>
      <dl className={styles.facts}>
        <div className={styles.fact}>
          <dt>ORI (DE 1)</dt>
          <Dd>
            {admin.ori ? (
              <span className={styles.mono}>{admin.ori}</span>
            ) : canConfigure ? (
              <StandIn>
                Not set. Set the agency's ORI in <a href="/admin/configurations">Configuration</a>.
              </StandIn>
            ) : (
              <StandIn>Not set. Ask an administrator to set the agency’s ORI.</StandIn>
            )}
          </Dd>
        </div>
        {showCargoTheft && !canWrite && (
          <div className={styles.fact}>
            <dt>Cargo theft (DE 2A)</dt>
            <Dd>
              {cargoOptions.find((o) => o.id === cargoValue)?.label}
              {props.cargoMark}
            </Dd>
          </div>
        )}
        <div className={styles.fact}>
          <dt>Cleared</dt>
          <Dd>
            {admin.clearedByArrest && <span>By arrest: an arrestee is reported on this incident. </span>}
            {admin.exceptionalClearance
              ? `Exceptionally (DE 4): ${admin.exceptionalClearanceLabel ?? admin.exceptionalClearance}, on ${formatCalendarDate(admin.exceptionalClearanceDate) ?? '—'} (DE 5).`
              : !admin.clearedByArrest && <StandIn>Not cleared.</StandIn>}
          </Dd>
        </div>
      </dl>
      {showCargoTheft && canWrite && (
        <div className={styles.fieldGrid}>
          <SelectField
            id="nibrs-cargo-theft"
            label="Cargo theft (DE 2A)"
            options={cargoOptions}
            selectedKey={cargoValue}
            onSelectionChange={(key) => {
              setCargoProblem(undefined);
              setCargoSending((n) => n + 1);
              props
                .setCargoTheft(key === 'Y' ? true : key === 'N' ? false : null)
                .catch((e: unknown) => shown(e) && setCargoProblem(e))
                .finally(() => setCargoSending((n) => n - 1));
            }}
          />
          {props.cargoMark && <p className={styles.muted}>{props.cargoMark}</p>}
        </div>
      )}
      {cargoProblem !== undefined && (
        <SaveProblem
          error={cargoProblem}
          action="Could not save the cargo theft answer"
          onDismiss={() => setCargoProblem(undefined)}
        />
      )}

      {canClear && (
        <>
          <p ref={lineRef} tabIndex={-1} className={styles.chosen}>
            <span>
              {admin.exceptionalClearance
                ? 'The exceptional clearance can be changed or removed.'
                : 'Not cleared exceptionally.'}
            </span>
          </p>
          {refusal && <StatusMessage kind="info">{refusal}</StatusMessage>}
          {!form && (
            <div className={styles.actions}>
              {admin.clearanceSetRefusal == null && (
                <Button
                  onPress={() =>
                    open({
                      kind: 'set',
                      code: admin.exceptionalClearance ?? '',
                      date: admin.exceptionalClearanceDate ?? today,
                      confirmed: false,
                      reason: '',
                    })
                  }
                >
                  {admin.exceptionalClearance ? 'Change the exceptional clearance' : 'Clear exceptionally'}
                </Button>
              )}
              {admin.exceptionalClearance && admin.clearanceRemoveRefusal == null && (
                <Button variant="danger" onPress={() => open({ kind: 'remove', reason: '' })}>
                  Remove the exceptional clearance
                </Button>
              )}
            </div>
          )}
        </>
      )}

      {form && (
        <ClearanceFrame hotkeys={props.hotkeys} onSave={() => void send()}>
          <h4 id="nibrs-clearance-title">
            {form.kind === 'remove'
              ? 'Remove the exceptional clearance'
              : admin.exceptionalClearance
                ? 'Change the exceptional clearance'
                : 'Clear the incident by exceptional means'}
          </h4>
          {problem !== undefined && (
            <div ref={problemRef} tabIndex={-1}>
              <SaveProblem
                error={problem}
                action="Could not save the clearance"
                onDismiss={() => setProblem(undefined)}
              />
            </div>
          )}
          {form.kind === 'set' && (
            <>
              <div className={styles.fieldGrid}>
                <CodeSelect
                  id="nibrs-clearance-code"
                  label="Reason (DE 4)"
                  list={lists.clearedExceptionally}
                  value={form.code}
                  onChange={(code) => change({ code })}
                />
                <TextField
                  id="nibrs-clearance-date"
                  label="Cleared on (DE 5)"
                  type="date"
                  isRequired
                  value={form.date}
                  onChange={(date) => change({ date })}
                  description={`The agency's date, not after ${formatCalendarDate(today) ?? today}.`}
                />
              </div>
              <fieldset className={styles.fieldset}>
                <legend>The four conditions</legend>
                <ul>
                  {rules.exceptionalClearanceConditions.map((c) => (
                    <li key={c}>{c}</li>
                  ))}
                </ul>
                <CheckboxField
                  id="nibrs-clearance-conditions"
                  label="All four conditions are met"
                  isSelected={form.confirmed}
                  onChange={(confirmed) => change({ confirmed })}
                />
              </fieldset>
            </>
          )}
          <TextField
            id="nibrs-clearance-reason"
            label={
              form.kind === 'remove'
                ? 'Why the clearance is removed'
                : admin.exceptionalClearance
                  ? 'Why the clearance changes'
                  : 'What the conditions rest on'
            }
            isRequired
            multiline
            rows={3}
            value={form.reason}
            onChange={(reason) => change({ reason })}
            maxLength={rules.clearanceReasonMaxLength}
          />
          <div className={styles.actions}>
            <Button
              variant={form.kind === 'remove' ? 'danger' : 'primary'}
              onPress={() => void send()}
              isDisabled={saving}
            >
              {saving ? 'Saving…' : form.kind === 'remove' ? 'Remove the clearance' : 'Save the clearance'}
            </Button>
            <Button onPress={close} isDisabled={saving}>
              Cancel
            </Button>
          </div>
        </ClearanceFrame>
      )}
    </div>
  );
}

/** The clearance form's frame: the report's hotkeys stay out of it, as they do in the segment editors. */
function ClearanceFrame({
  hotkeys,
  onSave,
  children,
}: {
  hotkeys: AgencySettings['hotkeys'] | undefined;
  onSave: () => void;
  children: ReactNode;
}) {
  const ref = useRef<HTMLElement>(null);
  useContainHotkeys(ref, hotkeys, onSave);
  return (
    <section ref={ref} id="nibrs-clearance-form" className={styles.subform} aria-labelledby="nibrs-clearance-title">
      {children}
    </section>
  );
}
