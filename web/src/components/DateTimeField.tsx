// One date-and-time field for every record screen (backlog-react-usability item 4): the date with the browser's date
// control, the time of day typed as 1430, 14:30 or 2:30p (time/typedTime.ts), and Now on the agency's clock. Its value
// is the one a datetime-local input gave ("2026-11-26T14:30", on the clock of `timeZone`), so the forms' checks and
// their questions about a repeated or skipped hour are unchanged; a half-entered value is kept as typed (see
// joinDateTime) and so is never read as a blank one. Beside the time stands the short name of the zone it is on ("CST"),
// read with the time by a screen reader, so no screen writes a sentence about the time zone under the field.
import { useId, useRef, useState, type ReactNode } from 'react';
import { Input, TextField as AriaTextField } from 'react-aria-components';
import { toLocalInput, zoneAbbreviationFor } from '../time/zonedTime';
import { joinDateTime, parseTypedTime, splitDateTime } from '../time/typedTime';
import { Button } from './Button';
import { LabelRow, RequiredMarker } from './fields';
import styles from './fields.module.css';

export const typedTimeHint = 'Type the time as 1430, 14:30 or 2:30p.';
const timeNotUnderstood = 'Type a time such as 1430, 14:30 or 2:30p.';

export interface DateTimeFieldProps {
  label: string;
  description?: ReactNode;
  /** Help, from an (i) beside the label (`InfoTip`), and read with both parts. */
  help?: ReactNode;
  /** A server or client error for this field. Marks both parts invalid and is announced with them. */
  error?: string | undefined;
  isRequired?: boolean;
  className?: string;
  /** The date part's id, for links to the field (an error summary) and focus. Generated when absent. */
  id?: string;
  /** "yyyy-mm-ddThh:mm", "" for none, or a half-entered value as typed. */
  value: string;
  onChange: (value: string) => void;
  onBlur?: () => void;
  /**
   * The zone whose clock the value is on: its short name stands beside the time ("CST", by the date entered), Now reads
   * it, and neither is there until it is known.
   */
  timeZone: string | undefined;
  /**
   * The short name of the zone a stored time was recorded in ("EST"), shown in place of `timeZone`'s own while the value
   * is still the stored one. A changed time is on `timeZone`'s clock again.
   */
  recordedIn?: { value: string; zone: string } | undefined;
  isReadOnly?: boolean;
  isDisabled?: boolean;
  /** Offer Now. False for a time that is never now (a court date). */
  showNow?: boolean;
  /** For React Hook Form (its field.ref): focus moves to the date part when the field is invalid. */
  inputRef?: (el: HTMLInputElement | null) => void;
}

export function DateTimeField({
  label,
  description,
  help,
  error,
  isRequired,
  className,
  id,
  value,
  onChange,
  onBlur,
  timeZone,
  recordedIn,
  isReadOnly,
  isDisabled,
  showNow = true,
  inputRef,
}: DateTimeFieldProps) {
  const baseId = useId();
  const labelId = `${baseId}-label`;
  const descriptionId = `${baseId}-description`;
  const hintId = `${baseId}-hint`;
  const helpId = `${baseId}-help`;
  const errorId = `${baseId}-error`;
  const zoneId = `${baseId}-zone`;
  const dateInput = useRef<HTMLInputElement | null>(null);
  const { date } = splitDateTime(value);

  // The time as typed ("1430"), so it is not rewritten under the keyboard; a value set from outside (a loaded record,
  // a reset, Now) replaces it. `seen` is the last value this field gave or was given.
  const [timeText, setTimeText] = useState(() => splitDateTime(value).time);
  const [seen, setSeen] = useState(value);
  const [dateHalfTyped, setDateHalfTyped] = useState(false);
  const [timeLeft, setTimeLeft] = useState(false);
  if (value !== seen) {
    setSeen(value);
    setTimeText(splitDateTime(value).time);
    setDateHalfTyped(false);
    setTimeLeft(false);
  }

  const emit = (next: string) => {
    setSeen(next);
    if (next !== value) onChange(next);
  };
  const halfTyped = () => Boolean(dateInput.current?.validity?.badInput);
  const onDate = (nextDate: string) => {
    const half = halfTyped();
    setDateHalfTyped(half);
    emit(joinDateTime(nextDate, timeText, half));
  };
  const onTime = (nextText: string) => {
    setTimeText(nextText);
    setTimeLeft(false);
    emit(joinDateTime(date, nextText, dateHalfTyped));
  };
  const leaveDate = () => {
    // A browser fires no change while a date is half typed: on leaving, a half-typed date is kept as entered.
    const half = halfTyped();
    if (half !== dateHalfTyped) {
      setDateHalfTyped(half);
      emit(joinDateTime(date, timeText, half));
    }
    onBlur?.();
  };
  const leaveTime = () => {
    const time = parseTypedTime(timeText);
    if (time) setTimeText(time);
    setTimeLeft(true);
    onBlur?.();
  };
  const now = (zone: string) => {
    const next = toLocalInput(Date.now(), zone);
    setTimeText(next.slice(11));
    setDateHalfTyped(false);
    setTimeLeft(false);
    emit(next);
  };

  const shownError = timeLeft && timeText.trim() && !parseTypedTime(timeText) ? timeNotUnderstood : error;
  const describedBy = [
    description ? descriptionId : undefined,
    help ? helpId : undefined,
    shownError ? errorId : undefined,
  ]
    .filter(Boolean)
    .join(' ');
  const setDateInput = (el: HTMLInputElement | null) => {
    dateInput.current = el;
    inputRef?.(el);
  };
  const editable = !isReadOnly && !isDisabled;
  return (
    <div
      role="group"
      aria-labelledby={labelId}
      className={[styles.field, className].filter(Boolean).join(' ')}
      data-invalid={shownError ? true : undefined}
    >
      <LabelRow label={label} help={help}>
        <span id={labelId} className={styles.label}>
          {label}
          <RequiredMarker isRequired={isRequired} />
        </span>
      </LabelRow>
      <div className={styles.dateTimeRow}>
        <AriaTextField
          type="date"
          aria-label={`${label}, date`}
          aria-describedby={describedBy || undefined}
          value={date}
          onChange={onDate}
          onBlur={leaveDate}
          isRequired={isRequired}
          isReadOnly={isReadOnly}
          isDisabled={isDisabled}
          isInvalid={Boolean(shownError)}
          validationBehavior="aria"
          className={styles.datePart}
        >
          <Input
            ref={setDateInput}
            id={id}
            className={styles.control}
            autoComplete="off"
            // The browser's own "mm/dd/yyyy" in an empty date is a prompt, not an entry (fields.module.css).
            data-empty={date || dateHalfTyped ? undefined : true}
          />
        </AriaTextField>
        <AriaTextField
          aria-label={`${label}, time`}
          aria-describedby={[timeZone ? zoneId : undefined, hintId, describedBy].filter(Boolean).join(' ')}
          value={timeText}
          onChange={onTime}
          onBlur={leaveTime}
          isRequired={isRequired}
          isReadOnly={isReadOnly}
          isDisabled={isDisabled}
          isInvalid={Boolean(shownError)}
          validationBehavior="aria"
          className={styles.timePart}
        >
          {/* The text keyboard, on purpose: a time may be typed 14:30 or 2:30p, which a digits keyboard cannot. */}
          <Input
            id={id && `${id}-time`}
            className={`${styles.control} ${styles.mono}`}
            placeholder="1430"
            autoComplete="off"
            autoCapitalize="none"
            spellCheck={false}
          />
        </AriaTextField>
        {timeZone && (
          <span id={zoneId} className={styles.zone}>
            {recordedIn && recordedIn.value === value ? recordedIn.zone : zoneAbbreviationFor(value, timeZone)}
          </span>
        )}
        {showNow && editable && timeZone && (
          <Button variant="quiet" aria-label={`${label}: now`} onPress={() => now(timeZone)}>
            Now
          </Button>
        )}
      </div>
      <span id={hintId} className="sr-only">
        {typedTimeHint}
      </span>
      {description && (
        <p id={descriptionId} className={styles.description}>
          {description}
        </p>
      )}
      {help && (
        <span id={helpId} className="sr-only">
          {help}
        </span>
      )}
      {shownError && (
        // The field's own "not understood" appears as the time is left, so it is announced; a form's error is announced
        // by its error summary, as TextField's is.
        <p
          // A new node when the message changes kind, so the alert is announced even where a form's error stood.
          key={shownError === timeNotUnderstood ? 'typed' : 'form'}
          id={errorId}
          className={styles.error}
          role={shownError === timeNotUnderstood ? 'alert' : undefined}
        >
          {shownError}
        </p>
      )}
    </div>
  );
}
