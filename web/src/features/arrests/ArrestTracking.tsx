// The numbers that follow an arrest to the jail, the state and the court (post-MVP item 5): its booking number, state
// tracking number, the person's state ID number and each charge's own number. They come after the report is written, and
// are no part of it: the section saves by itself, without the arrest's lock, also on a closed or approved arrest and while
// the arrest is being edited (Documents/specs/arrest-to-court.md, D4). What the numbers are called, and what one looks
// like, is the server's to say for the agency's state (a TRN and a TRS in Texas), so no state's words are here.
// What a connected system, such as the jail's, says of the arrest (roadmap 1G.0, D24) stands under them with whose word it is
// and since when. It is never copied into the agency's own numbers: a person who wants it there types it.
import { Fragment, useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Pencil } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { useContainHotkeys } from '../../layout/containHotkeys';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  arrestChargesQuery,
  arrestKeys,
  arrestTrackingQuery,
  saveArrestTracking,
  unlessDeleted,
  type ArrestTrackingNumbers,
} from './api';
import type { ChargeLine } from './chargeLines';
import { formatWallDate } from './wallClock';
import styles from './arrests.module.css';
import { Dd } from '../../components/Value';

const formId = 'arrest-numbers';
const headingId = 'arrest-sec-numbers';

export interface ArrestTrackingProps {
  arrestId: string;
  /** The saved charge lines, in the arrest's order; undefined while they are not known, or for a role that may not read them. */
  lines: ChargeLine[] | undefined;
  /** arrest.write, on an arrest that is not archived. */
  mayChange: boolean;
  settings: AgencySettings;
}

export function ArrestTracking({ arrestId, lines, mayChange, settings }: ArrestTrackingProps) {
  const queryClient = useQueryClient();
  const { data, error } = useQuery({
    ...arrestTrackingQuery(arrestId),
    enabled: unlessDeleted(queryClient, arrestId),
  });
  const [open, setOpen] = useState(false);
  const [saved, setSaved] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);
  // What had the keyboard focus goes with the form: the focus stays in the section, not on the page.
  const close = () => {
    setOpen(false);
    focusAfterDialog(() => heading.current);
  };
  const numbered = (lines ?? []).flatMap((line, i) => {
    const own = data?.chargeNumbers?.find((n) => n.lineId === line.lineId)?.numbers ?? [];
    return own.length > 0 ? [{ line, place: i + 1, own }] : [];
  });

  return (
    <section className={styles.card} aria-labelledby={headingId}>
      <h2 ref={heading} id={headingId} className={styles.cardTitle} tabIndex={-1}>
        Booking and tracking numbers
      </h2>
      {error && <ProblemMessage error={error} action="Could not load the numbers" />}
      {!data && !error && <p aria-busy="true">Loading the numbers…</p>}
      {saved && (
        <StatusMessage kind="success" dismissible onDismiss={() => setSaved(false)}>
          The numbers are saved.
        </StatusMessage>
      )}
      {data?.missingDueOn && !open && (
        <StatusMessage kind="warning">
          {data.labels.stateTrackingNumber} missing. The arrest report is due at the state by{' '}
          {formatWallDate(data.missingDueOn)}.
        </StatusMessage>
      )}
      {data && data.sameNumber.length > 0 && !open && (
        <StatusMessage kind="warning">
          {data.sameNumber.length === 1 ? 'Another arrest has' : 'Other arrests have'} the same{' '}
          {data.labels.shortStateTrackingNumber}. Check which it belongs to:{' '}
          {data.sameNumber.map((s, i) => (
            <span key={s.arrestId}>
              {i > 0 && ', '}
              <Link to="/arrests/$arrestId" params={{ arrestId: s.arrestId }}>
                {s.arrestNum || `Arrest #${s.recordNumber}`}
              </Link>
            </span>
          ))}
          .
        </StatusMessage>
      )}
      {data && !open && (
        <dl className={styles.facts}>
          <dt>Booking number</dt>
          <Dd className={styles.mono}>{data.bookingNumber ?? 'Not recorded'}</Dd>
          <dt>{data.labels.stateTrackingNumber}</dt>
          <Dd className={styles.mono}>{data.stateTrackingNumber ?? 'Not recorded'}</Dd>
          <dt>{data.labels.stateIdNumber}</dt>
          <Dd className={styles.mono}>{data.stateIdNumber ?? 'Not recorded'}</Dd>
          {/* A role that may not read charges is not told there are none. */}
          {data.chargeNumbers && lines && lines.length > 0 && (
            <>
              <dt>{data.labels.chargeNumber}</dt>
              <Dd>
                {numbered.length === 0 ? (
                  'Not recorded'
                ) : (
                  <ul className={styles.plainList}>
                    {numbered.map(({ line, place, own }) => (
                      <li key={line.key}>
                        <span className={styles.mono}>{own.join(', ')}</span> on charge {place},{' '}
                        {line.charge.offenseName}
                      </li>
                    ))}
                  </ul>
                )}
              </Dd>
            </>
          )}
        </dl>
      )}
      {/* Beside the form too: a person who types the jail's number reads it here. */}
      {data && <SaidByOthers said={data.saidByOthers} settings={settings} />}
      {data && !open && mayChange && (
        <div className={styles.linkRow}>
          <Button
            onPress={() => {
              setSaved(false);
              setOpen(true);
            }}
          >
            <Pencil aria-hidden="true" />
            Edit the numbers
          </Button>
        </div>
      )}
      {data && open && (
        <NumbersForm
          arrestId={arrestId}
          newest={data}
          lines={lines}
          settings={settings}
          onCancel={close}
          onSaved={() => {
            close();
            setSaved(true);
          }}
        />
      )}
    </section>
  );
}

const saidLabels: Record<ArrestTrackingNumbers['saidByOthers'][number]['kind'], string> = {
  BookingNumber: 'booking number',
  CustodyStatus: 'custody status',
};

/** What other systems say of the arrest, each with its source: to read, never to edit. */
function SaidByOthers({ said, settings }: { said: ArrestTrackingNumbers['saidByOthers']; settings: AgencySettings }) {
  if (said.length === 0) return null;
  return (
    <>
      <h3 className={styles.subTitle}>From other systems</h3>
      <dl className={styles.facts}>
        {said.map((s, i) => (
          // Two connections can have the same other party, so its name and the kind do not tell one from another.
          <Fragment key={i}>
            <dt>
              {s.source}: {saidLabels[s.kind]}
            </dt>
            <Dd>
              <span className={s.kind === 'BookingNumber' ? styles.mono : undefined}>{s.value}</span>, since{' '}
              {formatInstant(utcInstant(s.asOfUtc), settings.timeZoneId, settings.timeDisplayFormat)}
            </Dd>
          </Fragment>
        ))}
      </dl>
    </>
  );
}

interface Typed {
  bookingNumber: string;
  stateTrackingNumber: string;
  stateIdNumber: string;
  /** By line id. */
  charges: Record<string, string>;
}

const typedFrom = (n: ArrestTrackingNumbers): Typed => ({
  bookingNumber: n.bookingNumber ?? '',
  stateTrackingNumber: n.stateTrackingNumber ?? '',
  stateIdNumber: n.stateIdNumber ?? '',
  charges: Object.fromEntries((n.chargeNumbers ?? []).map((c) => [c.lineId, c.numbers.join(', ')])),
});

/** The numbers typed in one field, apart by commas or spaces; "A 001" is one number, as the server reads it. */
const split = (text: string) =>
  text
    .replace(/(^|[\s,;])([a-z])\s+(?=\d)/gi, '$1$2')
    .split(/[\s,;]+/)
    .filter(Boolean);

/** The field each refusal is about; one about the charges' numbers says which number itself. */
const refusedField: Record<string, string> = {
  'arrest.tracking.booking-number': 'bookingNumber',
  'arrest.tracking.number': 'stateTrackingNumber',
  'arrest.tracking.state-id': 'stateIdNumber',
};

function NumbersForm({
  arrestId,
  newest,
  lines,
  settings,
  onCancel,
  onSaved,
}: {
  arrestId: string;
  /** The numbers as last read, which a save by someone else changes under the form. */
  newest: ArrestTrackingNumbers;
  lines: ChargeLine[] | undefined;
  settings: AgencySettings;
  onCancel: () => void;
  onSaved: () => void;
}) {
  const queryClient = useQueryClient();
  // The numbers the form began from: their version goes with the save, whatever is read meanwhile.
  const [base, setBase] = useState(newest);
  const [typed, setTyped] = useState(() => typedFrom(newest));
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [other, setOther] = useState<string[]>([]);
  const [failed, setFailed] = useState(0);
  const [failure, setFailure] = useState<unknown>();
  const [conflict, setConflict] = useState(false);
  const [sending, setSending] = useState(false);
  const sendingRef = useRef(false);
  const labels = newest.labels;
  // A role that may not read charges sends none back (null leaves them); nor does a save while the lines are not known.
  const withCharges = base.chargeNumbers !== null && lines !== undefined;
  const savedLines = withCharges ? lines.filter((l) => l.lineId !== null) : [];
  const said = (t: Typed) =>
    JSON.stringify([
      t.bookingNumber.trim(),
      t.stateTrackingNumber.trim(),
      t.stateIdNumber.trim(),
      ...savedLines.map((l) => split(t.charges[l.key] ?? '')),
    ]);
  const changed = said(typed) !== said(typedFrom(base));
  const done = useRef(false);
  const blocker = useUnsavedGuard(changed, {
    shouldBlock: () => changed && !done.current,
    beforeUnload: () => changed && !done.current,
  });
  const [discarding, setDiscarding] = useState(false);
  // The button that opened the form is gone: its first field takes the focus.
  useEffect(() => document.getElementById(fieldId(formId, 'bookingNumber'))?.focus(), []);

  const set = (field: keyof Omit<Typed, 'charges'>) => (value: string) => {
    setTyped((t) => ({ ...t, [field]: value }));
    setErrors((e) => without(e, field));
  };

  const submit = async () => {
    if (sendingRef.current || conflict) return;
    const next: Record<string, string> = {};
    const seen = new Set<string>();
    for (const l of savedLines) {
      const own = split(typed.charges[l.key] ?? '').map((n) => n.toUpperCase());
      const counts = Number(l.counts);
      if (own.length > counts)
        next[l.key] =
          counts === 1
            ? 'A charge of one count has one number.'
            : `A charge of ${counts} counts has at most ${counts}.`;
      const twice = own.find((n, i) => seen.has(n) || own.indexOf(n) !== i);
      if (twice) next[l.key] = `${twice} is on this arrest twice. Each charge has its own.`;
      own.forEach((n) => seen.add(n));
    }
    setErrors(next);
    setOther([]);
    setFailure(undefined);
    if (Object.keys(next).length > 0) {
      setFailed((n) => n + 1);
      return;
    }
    sendingRef.current = true;
    setSending(true);
    try {
      // A number on a charge that has no field here (someone added it since the charges were read) goes back as it was read:
      // left out, it would be cleared unseen. Where the charge is gone, its numbers went with it.
      let unseen = withCharges
        ? (base.chargeNumbers ?? []).filter((n) => n.numbers.length > 0 && !savedLines.some((l) => l.key === n.lineId))
        : [];
      if (unseen.length > 0) {
        const now = await queryClient.fetchQuery({ ...arrestChargesQuery(arrestId), staleTime: 0 });
        unseen = unseen.filter((n) => now.some((c) => c.arrestLine?.lineId === n.lineId));
      }
      await saveArrestTracking(arrestId, {
        expectedVersion: base.version,
        bookingNumber: typed.bookingNumber.trim() || null,
        stateTrackingNumber: typed.stateTrackingNumber.trim() || null,
        stateIdNumber: typed.stateIdNumber.trim() || null,
        chargeNumbers: withCharges
          ? [...savedLines.map((l) => ({ lineId: l.key, numbers: split(typed.charges[l.key] ?? '') })), ...unseen]
          : null,
      });
      done.current = true;
      // The arrest's own read and the list say whether the tracking number is missing.
      await queryClient.invalidateQueries({ queryKey: arrestKeys.all });
      onSaved();
    } catch (e) {
      const code = e instanceof ApiProblem ? (e.code ?? '') : '';
      if (code === ProblemCodes.concurrency) {
        setConflict(true);
        void queryClient.invalidateQueries({ queryKey: arrestKeys.all });
      } else if (e instanceof ApiProblem && refusedField[code]) {
        setErrors({ [refusedField[code]]: e.message });
        setFailed((n) => n + 1);
      } else if (e instanceof ApiProblem && code.startsWith('arrest.tracking.suffix')) {
        setOther([e.message]);
        setFailed((n) => n + 1);
        // The charges may have been changed since they were read: a line that is gone, or has fewer counts.
        void queryClient.invalidateQueries({ queryKey: arrestKeys.charges(arrestId) });
      } else setFailure(e);
    } finally {
      sendingRef.current = false;
      setSending(false);
    }
  };

  // The page's own hotkeys stop here: Save saves the numbers, never the arrest behind them.
  const section = useRef<HTMLDivElement>(null);
  useContainHotkeys(section, settings.hotkeys, () => void submit());

  const conflictMessage = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (conflict) conflictMessage.current?.focus();
  }, [conflict]);
  const showNewest = async () => {
    // Read again now: the read the refusal started may still be on its way.
    let read: ArrestTrackingNumbers;
    try {
      read = await queryClient.fetchQuery({ ...arrestTrackingQuery(arrestId), staleTime: 0 });
    } catch (e) {
      setFailure(e);
      return;
    }
    setBase(read);
    setTyped(typedFrom(read));
    setConflict(false);
    setErrors({});
    setFailure(undefined);
    document.getElementById(fieldId(formId, 'bookingNumber'))?.focus();
  };

  const chargeLabel = (line: ChargeLine, i: number) =>
    `${labels.shortChargeNumber}, charge ${i + 1}: ${line.charge.offenseName}`;
  return (
    <div ref={section}>
      <Form
        id={formId}
        label="Booking and tracking numbers"
        className={styles.numbersForm}
        onSubmit={(e) => {
          e.preventDefault();
          e.stopPropagation();
          void submit();
        }}
      >
        {conflict && (
          <div ref={conflictMessage} tabIndex={-1}>
            <StatusMessage kind="error" title="These numbers changed since you opened them">
              Yours are not saved. They stay below so you can copy them.{' '}
              <Button variant="quiet" onPress={() => void showNewest()}>
                Show the newest numbers
              </Button>
            </StatusMessage>
          </div>
        )}
        <ErrorSummary<Record<string, string>>
          formId={formId}
          errors={Object.fromEntries(Object.entries(errors).map(([k, message]) => [k, { message }])) as never}
          labels={{
            bookingNumber: 'Booking number',
            stateTrackingNumber: labels.stateTrackingNumber,
            stateIdNumber: labels.stateIdNumber,
            ...Object.fromEntries(savedLines.map((l, i) => [l.key, chargeLabel(l, i)])),
          }}
          other={other}
          submitCount={failed}
        />
        <div className={styles.lineFields}>
          <NumberField
            name="bookingNumber"
            label="Booking number"
            description="From the jail."
            maxLength={30}
            value={typed.bookingNumber}
            onChange={set('bookingNumber')}
            error={errors.bookingNumber}
            isReadOnly={conflict}
          />
          <NumberField
            name="stateTrackingNumber"
            label={labels.stateTrackingNumber}
            description={labels.stateTrackingNumberHint}
            maxLength={30}
            value={typed.stateTrackingNumber}
            onChange={set('stateTrackingNumber')}
            error={errors.stateTrackingNumber}
            isReadOnly={conflict}
          />
          <NumberField
            name="stateIdNumber"
            label={labels.stateIdNumber}
            description={labels.stateIdNumberHint}
            maxLength={30}
            value={typed.stateIdNumber}
            onChange={set('stateIdNumber')}
            error={errors.stateIdNumber}
            isReadOnly={conflict}
          />
        </div>
        {savedLines.length > 0 && (
          <div className={styles.lineFields} role="group" aria-label={labels.chargeNumber}>
            {savedLines.map((line, i) => (
              <NumberField
                key={line.key}
                name={line.key}
                label={chargeLabel(line, i)}
                description={[
                  labels.chargeNumberHint,
                  Number(line.counts) > 1 && `Up to ${line.counts}, one for each count, with commas between.`,
                ]
                  .filter(Boolean)
                  .join(' ')}
                value={typed.charges[line.key] ?? ''}
                onChange={(value) => {
                  setTyped((t) => ({ ...t, charges: { ...t.charges, [line.key]: value } }));
                  setErrors((e) => without(e, line.key));
                }}
                error={errors[line.key]}
                isReadOnly={conflict}
              />
            ))}
          </div>
        )}
        {failure !== undefined && (
          <ProblemMessage error={failure} action="Could not save the numbers" onDismiss={() => setFailure(undefined)} />
        )}
        <p className={styles.asideNote}>
          Saved by themselves, not with the arrest report. A charge just added has its field here once the report is
          saved.
        </p>
        <div className={styles.linkRow}>
          <Button type="submit" variant="primary" isDisabled={sending || conflict}>
            Save the numbers
          </Button>
          <Button variant="quiet" isDisabled={sending} onPress={() => (changed ? setDiscarding(true) : onCancel())}>
            Cancel
          </Button>
        </div>
        <ConfirmDialog
          isOpen={discarding || blocker.status === 'blocked'}
          title="Leave without saving the numbers?"
          confirmLabel="Discard"
          onCancel={() => {
            setDiscarding(false);
            blocker.reset?.();
          }}
          onConfirm={() => {
            if (blocker.status === 'blocked') blocker.proceed?.();
            else onCancel();
          }}
        >
          The numbers you typed are not saved.
        </ConfirmDialog>
      </Form>
    </div>
  );
}

const without = (errors: Record<string, string>, field: string) =>
  Object.fromEntries(Object.entries(errors).filter(([name]) => name !== field));

function NumberField({
  name,
  description,
  ...props
}: {
  name: string;
  label: string;
  description?: string | null;
  value: string;
  onChange: (value: string) => void;
  error: string | undefined;
  maxLength?: number;
  isReadOnly: boolean;
}) {
  return (
    <TextField
      {...props}
      id={fieldId(formId, name)}
      description={description || undefined}
      mono
      autoCapitalize="characters"
      spellCheck={false}
    />
  );
}
