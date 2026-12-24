// A record's restrictions (roadmap 1.3R PR 10, R30), shared by the incident, arrest, citation, case and field contact
// screens: one small line in the page's header, and everything else in a dialog behind it. The line has the marks the
// record carries (Juvenile, Sensitive, Internal, a court order's) and one button, and nothing at all for a reader with no
// mark to be told of and none to put on. The dialog has why it is marked, who else may open it, and, for whoever may:
// marking, lifting and setting the list. Every rule is the server's. It says what this reader may do (`canRestrict`,
// `canLift`) and leaves out what their role does not open (`detailsWithheld`: whoever only took part in a record is told
// that it is marked, not why); nothing here works any of it out again. The dialog's read is logged as a view of the
// record, so it is asked for when the dialog opens, never for the line.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient, type QueryKey } from '@tanstack/react-query';
import { ShieldAlert } from 'lucide-react';
import { Button as AriaButton, Dialog, Heading, Modal } from 'react-aria-components';
import { useAgencySettings } from '../api/agency';
import { ProblemCodes, isProblem } from '../api/problems';
import {
  restrictionKeys,
  restrictionMarksQuery,
  restrictionsQuery,
  type RecordRestrictions,
  type RestrictableType,
  type RestrictionEntry,
} from '../api/restrictions';
import { Permissions } from '../auth/permissions';
import { hasPermission, useCurrentUser } from '../auth/session';
import { ModalOverlay } from '../layout/actionSlot';
import { formatInstant, utcInstant } from '../time/zonedTime';
import { Button } from './Button';
import { focusWhenPresent } from './focusAfterDialog';
import { ProblemMessage } from './ProblemMessage';
import { AccessListForm, LiftForm, MarkForm } from './RestrictionForms';
import { byHand, isByHand, markChoice, markLabel, markNames, whoOpens, whyCarried } from './restrictionText';
import { StatusMessage } from './StatusMessage';
import dialogStyles from './dialog.module.css';
import styles from './RestrictionsPanel.module.css';

export interface RestrictedRecord {
  /** The record's type and id in the restriction routes. */
  type: RestrictableType;
  id: string;
  /** What the record is called in a sentence: "incident", "field contact". */
  noun: string;
  /** The screen's own read of the record, asked again once this user can no longer open it. */
  recordKey: QueryKey;
}

export interface RestrictionsPanelProps extends RestrictedRecord {
  /** On the page of another record (a case shows its incident's): the line says whose restrictions they are. */
  onAnotherPage?: boolean;
}

/** For a `PageHeader`'s `meta`. Draws nothing where the record carries no mark and the reader may put none on. */
export function RestrictionsPanel({ onAnotherPage = false, ...record }: RestrictionsPanelProps) {
  const user = useCurrentUser();
  const allowed = hasPermission(user, Permissions.recordsRead);
  const marks = useQuery({ ...restrictionMarksQuery(record.type, record.id), enabled: allowed });
  const [open, setOpen] = useState(false);
  const queryClient = useQueryClient();
  const changed = useRef(false);
  const close = () => {
    setOpen(false);
    // However it is closed: the screen shows from here what a change did to the record behind (somebody's lock on it
    // released), or that this reader can no longer open it.
    const read = queryClient.getQueryState(restrictionKeys.details(record.type, record.id));
    if (changed.current || isProblem(read?.error, ProblemCodes.notFound))
      void queryClient.invalidateQueries({ queryKey: record.recordKey });
    changed.current = false;
  };

  if (!allowed) return null;
  // A record that is gone, or one this user may not open, is the screen's to say. Any other failure is said here, a later
  // check that failed after one that found no mark too: no mark shown would read as no mark carried.
  const unknown = marks.error !== null && !isProblem(marks.error, ProblemCodes.notFound);
  if (unknown && !open && !marks.data?.categories.length)
    return (
      <span className={styles.line}>
        <span>Could not check whether this {record.noun} is restricted.</span>
        <AriaButton className={styles.open ?? ''} onPress={() => void marks.refetch()}>
          Check again
        </AriaButton>
      </span>
    );
  if (!marks.data) return null;
  const { categories, canRestrict } = marks.data;
  if (categories.length === 0 && !canRestrict && !open) return null;
  const whose = onAnotherPage ? `the ${record.noun}` : 'this';
  return (
    <span className={styles.line}>
      {categories.length > 0 && (
        <>
          <span className="sr-only">{`Marks on the ${record.noun}:`}</span>
          {onAnotherPage && <span aria-hidden="true">{`${capital(record.noun)}:`}</span>}
        </>
      )}
      {categories.map((category) => (
        <Mark key={category} category={category} />
      ))}
      <AriaButton className={styles.open ?? ''} aria-haspopup="dialog" onPress={() => setOpen(true)}>
        {categories.length > 0 ? `Who can open ${whose}` : onAnotherPage ? `Restrict ${whose}` : 'Restrict'}
      </AriaButton>
      <RestrictionsDialog isOpen={open} onClose={close} onChanged={() => (changed.current = true)} record={record} />
    </span>
  );
}

const capital = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

function Mark({ category }: { category: string }) {
  return (
    <span className={styles.mark}>
      <ShieldAlert aria-hidden="true" />
      <span>{markLabel(category)}</span>
    </span>
  );
}

function RestrictionsDialog({
  isOpen,
  onClose,
  onChanged,
  record,
}: {
  isOpen: boolean;
  onClose: () => void;
  onChanged: () => void;
  record: RestrictedRecord;
}) {
  // While a change is on its way the dialog stays: its answer is said in it. A press outside never drops what is typed.
  const [busy, setBusy] = useState(false);
  const [typing, setTyping] = useState(false);
  return (
    <ModalOverlay
      isOpen={isOpen}
      onOpenChange={(open) => !open && !busy && onClose()}
      isDismissable={!busy && !typing}
      isKeyboardDismissDisabled={busy}
      className={dialogStyles.overlay}
    >
      <Modal className={`${dialogStyles.modal} ${dialogStyles.wide}`}>
        <Dialog className={dialogStyles.dialog}>
          <Restrictions record={record} onClose={onClose} onChanged={onChanged} onBusy={setBusy} onTyping={setTyping} />
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

type View =
  /** `back`: come back to from a form, so it is shown even where a record with no mark would open at its form. */
  | { name: 'overview'; back?: boolean }
  | { name: 'mark'; choices: readonly string[] }
  | { name: 'list' }
  | { name: 'lift'; category: string };

/** What the dialog holds: the overview, or one form in its place, so no dialog opens over another. */
function Restrictions({
  record,
  onClose,
  onChanged,
  onBusy,
  onTyping,
}: {
  record: RestrictedRecord;
  onClose: () => void;
  /** Once a change is saved. */
  onChanged: () => void;
  onBusy: (busy: boolean) => void;
  onTyping: (typing: boolean) => void;
}) {
  const queryClient = useQueryClient();
  const details = useQuery(restrictionsQuery(record.type, record.id));
  const [view, setView] = useState<View>({ name: 'overview' });
  // What the last change did, or why it was not made, said once the overview is back.
  const [notice, setNotice] = useState<{ kind: 'success' | 'warning'; text: string }>();
  const heading = useRef<HTMLHeadingElement>(null);

  // The line in the header says what this read found: somebody else may have marked or lifted since it was asked.
  const found = details.data;
  useEffect(() => {
    if (found)
      queryClient.setQueryData(restrictionMarksQuery(record.type, record.id).queryKey, {
        categories: found.categories,
        canRestrict: found.canRestrict,
      });
  }, [found, queryClient, record.type, record.id]);

  const backToOverview = (back = true) => {
    setView({ name: 'overview', back });
    focusWhenPresent(() => heading.current);
  };
  const show = (next: View) => {
    setNotice(undefined);
    setView(next);
    // Marking and lifting start on their own field.
    if (next.name === 'list') focusWhenPresent(() => heading.current);
  };
  const readAgain = async (said: typeof notice) => {
    await queryClient.invalidateQueries({ queryKey: restrictionKeys.record(record.type, record.id) });
    setNotice(said);
    backToOverview(said !== undefined);
  };
  const form = {
    record,
    onBusy,
    onTyping,
    onDone: (done: string) => {
      onChanged();
      return readAgain({ kind: 'success', text: done });
    },
    onOutdated: (why: string | undefined) => readAgain(why ? { kind: 'warning', text: why } : undefined),
  };
  const title = (text: string) => (
    <Heading slot="title" ref={heading} tabIndex={-1} className={dialogStyles.title}>
      {text}
    </Heading>
  );
  const close = (
    <div className={dialogStyles.actions}>
      <Button onPress={onClose}>Close</Button>
    </div>
  );

  const said = notice && <StatusMessage kind={notice.kind}>{notice.text}</StatusMessage>;

  if (details.error) {
    const lost = isProblem(details.error, ProblemCodes.notFound);
    return (
      <>
        {title(`Who can open this ${record.noun}`)}
        {said}
        {lost ? (
          <StatusMessage kind="warning">You can no longer open this {record.noun}.</StatusMessage>
        ) : (
          <ProblemMessage
            error={details.error}
            action={`Could not read who can open this ${record.noun}`}
            actions={<Button onPress={() => void details.refetch()}>Try again</Button>}
          />
        )}
        <div className={dialogStyles.actions}>
          <Button onPress={onClose}>Close</Button>
        </div>
      </>
    );
  }
  if (!details.data)
    return (
      <>
        {title(`Who can open this ${record.noun}`)}
        <p aria-busy="true">Loading…</p>
        {close}
      </>
    );

  const data = details.data;
  const marked = data.categories.filter(isByHand);
  const unmarked = byHand.filter((category) => !data.categories.includes(category));
  const past = data.ledger.filter((entry) => entry.liftedAtUtc);
  const marking = { carried: data.categories, opensByRole: data.opensByRole };

  if (view.name === 'lift')
    return (
      <>
        {title(`Lift ${markLabel(view.category)}`)}
        <LiftForm {...form} category={view.category} carried={data.categories} onCancel={backToOverview} />
      </>
    );
  if (view.name === 'list')
    return (
      <>
        {title(`Who else can open this ${record.noun}`)}
        <AccessListForm
          {...form}
          carried={data.categories}
          users={data.users}
          units={data.units}
          onCancel={backToOverview}
        />
      </>
    );
  if (view.name === 'mark')
    return (
      <>
        {title(`Mark this ${record.noun} ${markChoice(view.choices)}`)}
        <MarkForm {...form} {...marking} choices={view.choices} cancelLabel="Back" onCancel={backToOverview} />
      </>
    );

  const carried = data.categories.length > 0 && (
    <ul className={styles.marks}>
      {data.categories.map((category) => (
        <CarriedMark
          key={category}
          category={category}
          entry={data.ledger.find((e) => e.category === category && !e.liftedAtUtc)}
          onLift={data.canLift.includes(category) ? () => show({ name: 'lift', category }) : undefined}
        />
      ))}
    </ul>
  );

  // No mark, and this reader may put one on: the form is what they came for, one step sooner. Not once they have just
  // lifted the last one, which is said first, nor when Back brought them here from that form.
  if (data.categories.length === 0 && data.canRestrict && !view.back)
    return (
      <>
        {title(`Restrict this ${record.noun}`)}
        <MarkForm {...form} {...marking} choices={unmarked} cancelLabel="Cancel" onCancel={onClose}>
          <PastMarks entries={past} opensByRole={data.opensByRole} />
        </MarkForm>
      </>
    );

  const who = whoOpens(data.categories, marked.length > 0);
  const markIt = data.canRestrict && unmarked.length > 0 && (
    <Button onPress={() => show({ name: 'mark', choices: unmarked })}>Mark it {markChoice(unmarked)}</Button>
  );
  return (
    <>
      {title(`Who can open this ${record.noun}`)}
      {said}
      <div className={styles.section}>
        {data.categories.length === 0 ? <p>It carries no mark.</p> : who && <p>{who}</p>}
        {marked.length > 0 && <AccessList data={data} noun={record.noun} />}
        {marked.length > 0 && data.canRestrict && (
          <Button onPress={() => show({ name: 'list' })}>Change the list</Button>
        )}
        {!carried && markIt}
      </div>
      {carried && (
        <section className={styles.section} aria-labelledby="restrictions-why">
          <h3 id="restrictions-why">Why it is restricted</h3>
          {carried}
          {markIt}
        </section>
      )}
      <PastMarks entries={past} opensByRole={data.opensByRole} />
      {close}
    </>
  );
}

function CarriedMark({
  category,
  entry,
  onLift,
}: {
  category: string;
  entry: RestrictionEntry | undefined;
  onLift: (() => void) | undefined;
}) {
  const label = markLabel(category);
  return (
    <li>
      <div className={styles.markHead}>
        <Mark category={category} />
        {onLift && <Button onPress={onLift}>Lift {label}</Button>}
      </div>
      {entry ? (
        <>
          <p className={styles.reason}>{entry.reason}</p>
          <p className={styles.muted}>
            {entry.appliedByName}, <When utc={entry.appliedAtUtc} />
          </p>
        </>
      ) : (
        <p className={styles.muted}>
          {whyCarried(category) ?? `Why, and who marked it, is shown to people whose role opens ${label} records.`}
        </p>
      )}
    </li>
  );
}

function AccessList({ data, noun }: { data: RecordRestrictions; noun: string }) {
  if (data.detailsWithheld)
    return (
      <p className={styles.muted}>Who is on the list is shown to people whose role opens every mark on this {noun}.</p>
    );
  const listed = [
    ...data.users.map((u) => ({ id: u.userId, name: u.name, kind: undefined, limitedTo: u.limitedTo })),
    ...data.units.map((u) => ({ id: u.unitId, name: u.name, kind: 'unit', limitedTo: u.limitedTo })),
  ];
  if (listed.length === 0) return <p className={styles.muted}>Nobody is on the list.</p>;
  return (
    <ul className={styles.names} aria-label="On the list">
      {listed.map((l) => (
        <li key={l.id}>
          {l.name}
          <span className={styles.muted}>
            {l.kind && ` (${l.kind})`}
            {l.limitedTo && `, ${markNames(l.limitedTo)} only`}
          </span>
        </li>
      ))}
    </ul>
  );
}

function PastMarks({ entries, opensByRole }: { entries: RestrictionEntry[]; opensByRole: readonly string[] }) {
  // The server leaves out, without a word, a mark this reader's role does not open: so it is said to them always, whether
  // or not there is one.
  const leftOut = !byHand.every((mark) => opensByRole.includes(mark)) && (
    <p className={styles.muted}>
      {entries.length === 0 ? 'Earlier marks' : 'Others'} of a kind your role does not open are not listed.
    </p>
  );
  if (entries.length === 0) return leftOut || null;
  return (
    <details className={styles.section}>
      <summary>Earlier marks ({entries.length})</summary>
      <ul className={styles.past}>
        {entries.map((entry) => (
          <li key={entry.id}>
            <p>
              <strong>{markLabel(entry.category)}</strong>: {entry.reason}
            </p>
            <p className={styles.muted}>
              {entry.appliedByName}, <When utc={entry.appliedAtUtc} />
            </p>
            {entry.liftReason ? (
              <p>Lifted: {entry.liftReason}</p>
            ) : (
              <p>Lifted. Why, and by whom, is shown to people whose role opens {markLabel(entry.category)} records.</p>
            )}
            {entry.liftedAtUtc && (
              <p className={styles.muted}>
                {entry.liftedByName && `${entry.liftedByName}, `}
                <When utc={entry.liftedAtUtc} />
              </p>
            )}
          </li>
        ))}
      </ul>
      {leftOut}
    </details>
  );
}

function When({ utc }: { utc: string }) {
  const { data: settings } = useAgencySettings();
  if (!settings) return null;
  return <>{formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat)}</>;
}
