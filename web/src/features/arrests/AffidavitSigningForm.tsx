// What the signed paper says of its signing (post-MVP item 12, PR 2): when it was sworn and before whom, or for a
// declaration when and in which county. The same form marks an affidavit as sworn, with the print that was signed, and
// corrects that marking with a reason. The server decides whether the affidavit still says what the print says.
import { useRef, useState, type FormEvent } from 'react';
import { Save, Stamp } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { DateTimeField } from '../../components/DateTimeField';
import { ProblemMessage } from '../../components/ProblemMessage';
import dialog from '../../components/dialog.module.css';
import { SelectField, TextField } from '../../components/fields';
import { serverFieldKey } from '../../components/form';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import {
  asksWhich,
  happenedTwice,
  storedWhich,
  timeIssue,
  timeToSend,
  whichTimeOptions,
  type WhichTime,
} from '../../time/enteredTime';
import {
  correctAffidavitMarking,
  markAffidavitSworn,
  type AffidavitSworn,
  type ArrestAffidavit,
  type ArrestAffidavits,
} from './api';
import { formatWallClock, toWallInput } from './wallClock';
import styles from './arrests.module.css';

/** ArrestAffidavit.MaxNameLength, MaxTitleLength, MaxCountyLength and MaxReasonLength. */
const limits = { name: 256, title: 100, county: 100, reason: 500 } as const;
const typedTitle = 'typed';

type Field = 'print' | 'swornAt' | 'which' | 'name' | 'title' | 'county' | 'reason';
type Errors = Partial<Record<Field, string>>;

/** Where a refusal of the server's goes: by its code, and a validation error by the field it names. */
const byCode: Record<string, Field> = {
  'arrest.affidavit.print.missing': 'print',
  'arrest.affidavit.sworn-at.future': 'swornAt',
  'arrest.affidavit.sworn-at.before-print': 'swornAt',
  'arrest.affidavit.oath-giver': 'name',
  'arrest.affidavit.oath-giver.length': 'name',
  'arrest.affidavit.oath-giver.affiant': 'name',
  'arrest.affidavit.oath-title.length': 'title',
  'arrest.affidavit.county': 'county',
  'arrest.affidavit.county.length': 'county',
  'arrest.affidavit.correction.reason': 'reason',
  'arrest.affidavit.correction.reason.length': 'reason',
};
const byServerField: Record<string, Field> = {
  fileid: 'print',
  swornat: 'swornAt',
  oathgivername: 'name',
  oathgivertitle: 'title',
  declarationcounty: 'county',
  reason: 'reason',
};

function placeRefusal(error: unknown): Errors | undefined {
  if (!(error instanceof ApiProblem)) return undefined;
  const field = byCode[error.code ?? ''];
  if (field) return { [field]: error.problem.detail ?? 'Check this.' };
  if (error.code !== ProblemCodes.validation) return undefined;
  const placed: Errors = {};
  for (const [name, messages] of Object.entries(error.problem.errors ?? {})) {
    const at = byServerField[serverFieldKey(name).split('.')[0] ?? ''];
    // One that belongs to no field here is shown whole, as the server says it.
    if (!at) return undefined;
    placed[at] = messages.join(' ');
  }
  return Object.keys(placed).length ? placed : undefined;
}

export function AffidavitSigningForm({
  arrestId,
  affidavit,
  titles,
  oathNote,
  zone,
  settings,
  prints,
  onCancel,
  onSaved,
}: {
  arrestId: string;
  affidavit: ArrestAffidavit;
  /** The titles the state's law suggests for who gave the oath; none are listed for some states. */
  titles: readonly string[];
  /** What the state's law says of who may give it. */
  oathNote: string | null | undefined;
  /** The arrest's zone, whose clock the time is on. */
  zone: string;
  settings: AgencySettings;
  /** The kept prints that still say what the affidavit says, newest first. Left out: the marking is corrected. */
  prints?: ArrestAffidavit['prints'] | undefined;
  onCancel: () => void;
  onSaved: (now: ArrestAffidavits | undefined) => Promise<void>;
}) {
  const was = affidavit.sworn;
  const correcting = prints === undefined;
  const isDeclaration = affidavit.form === 'Declaration';
  const only = prints?.length === 1 ? prints[0] : undefined;
  const [print, setPrint] = useState(only?.fileId ?? '');
  const [swornAt, setSwornAt] = useState(toWallInput(was?.swornAt.at));
  const [which, setWhich] = useState<WhichTime | undefined>(() => storedWhich(was?.swornAt, zone));
  const [name, setName] = useState(was?.oathGiverName ?? '');
  const wasTitle = was?.oathGiverTitle ?? '';
  const [title, setTitle] = useState(wasTitle && !titles.includes(wasTitle) ? typedTitle : wasTitle);
  const [ownTitle, setOwnTitle] = useState(wasTitle);
  const [county, setCounty] = useState(was?.declarationCounty ?? '');
  const [reason, setReason] = useState('');
  const [errors, setErrors] = useState<Errors>({});
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState(false);
  const form = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(form);
  const edit =
    <T,>(set: (value: T) => void, field: Field) =>
    (value: T) => {
      set(value);
      setErrors((e) => ({ ...e, [field]: undefined }));
    };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    event.stopPropagation();
    if (busy) return;
    const issue = timeIssue(swornAt, which, zone, settings);
    const found: Errors = {};
    if (!correcting && !print) found.print = 'Choose the print that was signed.';
    if (issue.time) found.swornAt = issue.time;
    if (issue.which) found.which = issue.which;
    if (isDeclaration && !county.trim()) found.county = 'Enter the county it was signed in.';
    if (!isDeclaration && !name.trim()) found.name = 'Enter who gave the oath.';
    if (!isDeclaration && title === typedTitle && !ownTitle.trim()) found.title = 'Enter their title, or choose one.';
    if (correcting && !reason.trim()) found.reason = 'Say why the marking is corrected.';
    setErrors(found);
    setProblem(undefined);
    if (Object.keys(found).length) {
      focusFirstInvalid();
      return;
    }
    const said = titles.length === 0 || title === typedTitle ? ownTitle.trim() : title;
    const body: AffidavitSworn = {
      swornAt: timeToSend(swornAt, which, was?.swornAt, zone),
      entryTimeZoneId: zone,
      ...(isDeclaration
        ? { declarationCounty: county.trim() }
        : { oathGiverName: name.trim(), oathGiverTitle: said || null }),
      ...(correcting ? { reason: reason.trim() } : { fileId: print }),
    };
    setBusy(true);
    try {
      await onSaved(
        await (correcting
          ? correctAffidavitMarking(arrestId, affidavit.id, body)
          : markAffidavitSworn(arrestId, affidavit.id, body)),
      );
    } catch (e) {
      const placed = placeRefusal(e);
      setBusy(false);
      if (placed) {
        setErrors(placed);
        focusFirstInvalid();
      } else setProblem(e);
    }
  };

  const printLine = (p: ArrestAffidavit['prints'][number]) =>
    `${p.outputNumber}, ${formatWallClock(p.printedAt.at, p.printedAt.zone, settings.timeDisplayFormat)}`;
  return (
    <form ref={form} onSubmit={(e) => void submit(e)} noValidate className={styles.numbersForm}>
      <p className={styles.custodyNote}>
        {correcting
          ? 'Only what was recorded of the signing changes. The signed paper and the statement stay.'
          : 'As the signed paper says. The statement is then locked: a mistake in it takes a new affidavit.'}
      </p>
      {only && <p className={styles.custodyNote}>Signed: print {printLine(only)}</p>}
      {prints && !only && (
        <SelectField
          label="Print that was signed"
          isRequired
          placeholder="Choose"
          options={prints.map((p) => ({ id: p.fileId, label: printLine(p) }))}
          selectedKey={print}
          onSelectionChange={edit(setPrint, 'print')}
          error={errors.print}
        />
      )}
      <DateTimeField
        label={isDeclaration ? 'Signed on' : 'Sworn on'}
        isRequired
        value={swornAt}
        onChange={edit(setSwornAt, 'swornAt')}
        timeZone={zone}
        error={errors.swornAt}
      />
      {asksWhich(settings) && happenedTwice(swornAt, zone) && (
        <SelectField
          label="This time happened twice. Which one?"
          isRequired
          placeholder="Choose"
          options={whichTimeOptions}
          selectedKey={which ?? ''}
          onSelectionChange={edit((v: string) => setWhich(v as WhichTime), 'which')}
          error={errors.which}
        />
      )}
      {isDeclaration ? (
        <TextField
          label="County"
          isRequired
          maxLength={limits.county}
          autoCapitalize="words"
          value={county}
          onChange={edit(setCounty, 'county')}
          error={errors.county}
        />
      ) : (
        <>
          <TextField
            label="Sworn before"
            isRequired
            placeholder="Name"
            help={['Who gave the oath and signed under it. Not the affiant.', oathNote].filter(Boolean).join(' ')}
            maxLength={limits.name}
            autoCapitalize="words"
            spellCheck={false}
            value={name}
            onChange={edit(setName, 'name')}
            error={errors.name}
          />
          {titles.length > 0 && (
            <SelectField
              label="Their title"
              options={[
                { id: '', label: 'Not stated' },
                ...titles.map((t) => ({ id: t, label: t })),
                { id: typedTitle, label: 'Another title' },
              ]}
              selectedKey={title}
              onSelectionChange={edit(setTitle, 'title')}
              error={title === typedTitle ? undefined : errors.title}
            />
          )}
          {(titles.length === 0 || title === typedTitle) && (
            <TextField
              label={titles.length === 0 ? 'Their title' : 'Title as written'}
              maxLength={limits.title}
              autoCapitalize="words"
              value={ownTitle}
              onChange={edit(setOwnTitle, 'title')}
              error={errors.title}
            />
          )}
        </>
      )}
      {correcting && (
        <TextField
          label="Why it is corrected"
          isRequired
          maxLength={limits.reason}
          value={reason}
          onChange={edit(setReason, 'reason')}
          error={errors.reason}
        />
      )}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action={
            correcting
              ? 'Could not correct the marking'
              : `Could not mark the affidavit as ${isDeclaration ? 'signed' : 'sworn'}`
          }
          onDismiss={() => setProblem(undefined)}
        />
      )}
      <div className={dialog.actions}>
        <Button onPress={onCancel} isDisabled={busy}>
          Cancel
        </Button>
        <Button type="submit" variant="primary" isPending={busy}>
          {correcting ? <Save aria-hidden="true" /> : <Stamp aria-hidden="true" />}
          {correcting ? 'Save the correction' : isDeclaration ? 'Mark as signed' : 'Mark as sworn'}
        </Button>
      </div>
    </form>
  );
}
