// One element of a release copy on the workbench (D10 to D16): its value as the copy would hold it (never a value the
// law withholds or the reader cannot read: the server sends none), what the law fixes about it, the clerk's decision,
// and the actions the clerk may take. Nothing goes out unless it is included; a protected element can only be withheld.
import { useState } from 'react';
import { Ban, Check, HelpCircle, ShieldCheck, UserRoundX } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { SelectField, TextField } from '../../components/fields';
import type { ReleaseCopyElement, ReleaseReason, ReleaseSpanInput } from './api';
import { isDecided } from './copyText';
import { FreeTextReview, MarkedText } from './FreeTextReview';
import { ElementStateBadges } from './ReleaseBadges';
import styles from './release.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';

/** Each save answers whether it was taken, so a form stays open, with what was typed, after a refusal. */
export interface ElementActions {
  include: (
    element: ReleaseCopyElement,
    spans?: ReleaseSpanInput[],
    reviewed?: boolean,
    note?: string,
  ) => Promise<boolean>;
  withhold: (element: ReleaseCopyElement, reasonCode: string, note: string | undefined) => Promise<boolean>;
  /**
   * Records a protected element as withheld under the protection's reason. One the law began to protect after it was
   * decided has no such decision until a save writes it (ReleaseCopy.Recheck): undecided when it had none or was
   * included, and refused at issue (`release.changed`) when the clerk had withheld it under a reason of their own.
   */
  recordProtected: (element: ReleaseCopyElement) => Promise<boolean>;
  confirm: (kind: 'Age' | 'Location', key: string) => void;
  recordPseudonym?: (involvementId: string, label: string) => void;
}

/** A protected element whose stored decision is not the protection's own: the issue refuses it until it is recorded. */
export const protectionNotRecorded = (e: ReleaseCopyElement, protectedReasonCode: string) =>
  e.protection === 'Withheld' && (!isDecided(e) || e.reasonCode !== protectedReasonCode);

/** "person.{involvementId}.name" → the involvement, for "Record a pseudonym". */
export const involvementOf = (key: string) => /^person\.([0-9a-f-]{36})\.name$/i.exec(key)?.[1];

export function CopyElementRow({
  element,
  reasons,
  canDecide,
  isSaving,
  actions,
  protectedReasonCode,
  hasRulingStep,
  canRecordPseudonym = false,
  isSuspect = false,
}: {
  element: ReleaseCopyElement;
  reasons: readonly ReleaseReason[];
  /** release.prepare, a draft copy, not refused. */
  canDecide: boolean;
  isSaving: boolean;
  actions: ElementActions;
  /** The code the protection withholds under in the agency's state (the read's `protectedReasonCode`). */
  protectedReasonCode: string;
  /** The agency's state has a ruling step (Texas: an Attorney General decision); only then is one mentioned. */
  hasRulingStep: boolean;
  /** records.pseudonym with records.read, on a draft copy: the server needs no release permission for it. */
  canRecordPseudonym?: boolean;
  /** The person is on the report as a suspect: no pseudonym is offered (the server refuses an offender's role). */
  isSuspect?: boolean;
}) {
  const [withholding, setWithholding] = useState(false);
  const [reviewing, setReviewing] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const p = element.protection;
  const locked = p === 'Withheld' || p === 'Unreadable';
  const needsConfirmation = (p === 'NeedsAgeConfirmation' || p === 'NeedsLocationConfirmation') && !element.confirmed;
  const decide = canDecide && !locked;
  const protectedPending = canDecide && protectionNotRecorded(element, protectedReasonCode);
  const involvement = isSuspect ? undefined : involvementOf(element.key);
  const offerPseudonym =
    canRecordPseudonym && Boolean(involvement) && p !== 'Pseudonym' && Boolean(actions.recordPseudonym);
  const confirmationKey = element.confirmationKey;
  const labelId = `element-${element.key}`;

  return (
    <li className={styles.element} aria-labelledby={labelId}>
      <p id={labelId} className={styles.elementLabel}>
        {element.label}
        {element.isBasic && <span className={styles.citation}>Basic information</span>}
      </p>
      <div className={styles.elementValue}>
        <Value element={element} reasons={reasons} />
        {element.protectionNote && <p className={styles.reasonText}>{element.protectionNote}</p>}
        {element.decision === 'Withheld' && p !== 'Withheld' && (
          <p className={styles.reasonText}>
            Withheld under {element.reasonLabel ?? element.reasonCode}
            {element.printedCitation ? ` (printed "${element.printedCitation}")` : ''}
            {element.note ? `: ${element.note}` : ''}
          </p>
        )}
      </div>
      <div className={styles.elementState}>
        <ElementStateBadges element={element} protectedReasonCode={protectedReasonCode} />
      </div>
      {(decide || protectedPending || offerPseudonym) && (
        <div className={styles.elementDetail}>
          <div className={styles.actions}>
            {protectedPending && (
              <Button variant="primary" onPress={() => void actions.recordProtected(element)} isDisabled={isSaving}>
                <Ban aria-hidden="true" />
                Record it as withheld
              </Button>
            )}
            {decide && needsConfirmation && element.confirmationKey && (
              <Button onPress={() => setConfirming(true)} isDisabled={isSaving}>
                <ShieldCheck aria-hidden="true" />
                {p === 'NeedsAgeConfirmation' ? 'Confirm the age…' : 'Confirm the location…'}
              </Button>
            )}
            {decide && !element.isFreeText && (
              <Button
                variant="primary"
                onPress={() => void actions.include(element)}
                isDisabled={
                  needsConfirmation || isSaving || (element.decision === 'Included' && !element.changedSinceDecided)
                }
              >
                <Check aria-hidden="true" />
                Include
              </Button>
            )}
            {decide && element.isFreeText && (
              <Button variant="primary" onPress={() => setReviewing((r) => !r)} aria-expanded={reviewing}>
                <HelpCircle aria-hidden="true" />
                {reviewing ? 'Close the review' : 'Review and decide'}
              </Button>
            )}
            {decide && !element.isFreeText && (
              <Button onPress={() => setWithholding((w) => !w)} aria-expanded={withholding} isDisabled={isSaving}>
                <Ban aria-hidden="true" />
                Withhold…
              </Button>
            )}
            {offerPseudonym && involvement && (
              <Button variant="quiet" onPress={() => actions.recordPseudonym?.(involvement, element.label)}>
                <UserRoundX aria-hidden="true" />
                Record a pseudonym…
              </Button>
            )}
          </div>
          {withholding && (
            <WithholdForm
              reasons={reasons}
              hasRulingStep={hasRulingStep}
              initial={element.decision === 'Withheld' ? element.reasonCode : undefined}
              isSaving={isSaving}
              onCancel={() => setWithholding(false)}
              onWithhold={async (code, note) => {
                // Closed only once the server took it: a refusal keeps the reason and note on screen.
                if (await actions.withhold(element, code, note)) setWithholding(false);
              }}
            />
          )}
          {reviewing && (
            <FreeTextReview
              // A new text starts a new review: the parts and the "I have read" tick were for the text as it was.
              key={element.value ?? ''}
              element={element}
              reasons={reasons}
              hasRulingStep={hasRulingStep}
              canDecide={decide}
              isSaving={isSaving}
              onInclude={async (spans, reviewed, note) => {
                // Closed only once the server took it: a refusal keeps the parts marked and the note on screen.
                if (await actions.include(element, spans, reviewed, note)) setReviewing(false);
              }}
              onWithhold={() => {
                setReviewing(false);
                setWithholding(true);
              }}
            />
          )}
        </div>
      )}
      {needsConfirmation && confirmationKey && (
        <ConfirmDialog
          isOpen={confirming}
          title={p === 'NeedsAgeConfirmation' ? 'Confirm the age' : 'Confirm the location'}
          confirmLabel="I confirm"
          onCancel={() => setConfirming(false)}
          onConfirm={() => {
            setConfirming(false);
            actions.confirm(p === 'NeedsAgeConfirmation' ? 'Age' : 'Location', confirmationKey);
          }}
        >
          {p === 'NeedsAgeConfirmation'
            ? 'I confirm this person was not under the age at the time. The record holds no date of birth or estimate that settles it, so this is your attestation, recorded with your name.'
            : "I confirm this location is not a protected person's residence or a shelter. This is your attestation, recorded with your name."}
        </ConfirmDialog>
      )}
    </li>
  );
}

function Value({ element, reasons }: { element: ReleaseCopyElement; reasons: readonly ReleaseReason[] }) {
  switch (element.protection) {
    case 'Withheld':
      return (
        <span className={styles.protectedValue}>Withheld by law from every copy. Its value is not shown here.</span>
      );
    case 'Unreadable':
      return (
        <span className={styles.protectedValue}>
          You cannot read this part of the record. Someone who can must decide it, and issue the copy.
        </span>
      );
    case 'Pseudonym':
      // The pseudonym, never the name; what the copy holds follows the decision.
      return !isDecided(element) ? (
        <span>
          A pseudonym is on file: <strong>{element.value}</strong>. Included, the copy shows it in place of the name.
        </span>
      ) : element.decision === 'Included' ? (
        <span>
          The copy shows the pseudonym <strong>{element.value}</strong> in place of the name.
        </span>
      ) : (
        <span className={styles.withheldText}>
          The pseudonym <strong>{element.value}</strong> is on file; the copy withholds this item.
        </span>
      );
  }
  if (element.isFreeText) {
    if (!element.value) return <span className={styles.protectedValue}>No text.</span>;
    // A text the clerk withheld in full: said in words, and struck through, so it never reads as going out.
    if (isDecided(element) && element.decision === 'Withheld')
      return (
        <>
          <p className={styles.reasonText}>
            The copy prints{' '}
            <span className={styles.placeholder}>[Withheld: {element.printedCitation ?? element.reasonCode}]</span> in
            place of all of this text.
          </p>
          <div className={styles.withheldText}>
            <MarkedText element={element} reasons={reasons} clerkSpans={[]} />
          </div>
        </>
      );
    // A text changed since it was decided: the parts withheld before were at offsets in the old text.
    return (
      <MarkedText
        element={element}
        reasons={reasons}
        clerkSpans={element.changedSinceDecided ? [] : element.clerkSpans}
      />
    );
  }
  return <span>{element.value}</span>;
}

function WithholdForm({
  reasons,
  hasRulingStep,
  initial,
  isSaving,
  onCancel,
  onWithhold,
}: {
  reasons: readonly ReleaseReason[];
  hasRulingStep: boolean;
  initial: string | null | undefined;
  isSaving: boolean;
  onCancel: () => void;
  onWithhold: (code: string, note: string | undefined) => Promise<void>;
}) {
  const [code, setCode] = useState(initial ?? '');
  const [note, setNote] = useState('');
  const [error, setError] = useState<string>();
  // Open only while shown: a note typed or another exception chosen counts as unsaved input (classic B0, D17).
  useReportUnsaved(note !== '' || code !== (initial ?? ''));
  const reason = reasons.find((r) => r.code === code);
  return (
    <div className={styles.reviewPanel}>
      <SelectField
        label="Reason for withholding"
        isRequired
        options={reasons.map((r) => ({ id: r.code, label: r.label }))}
        selectedKey={code || undefined}
        onSelectionChange={(c) => {
          setCode(c);
          setError(undefined);
        }}
        error={error && !code ? error : undefined}
        placeholder="Choose…"
        description={
          reason
            ? `The copy prints "[Withheld: ${reason.printedCitation}]".${hasRulingStep && reason.needsRuling ? ' Withholding under it needs an Attorney General decision.' : ''}`
            : undefined
        }
      />
      {reason?.needsNote && (
        <TextField
          label="The law relied on"
          isRequired
          value={note}
          onChange={setNote}
          maxLength={500}
          error={error && !note.trim() ? error : undefined}
        />
      )}
      <div className={styles.actions}>
        <Button
          variant="primary"
          isPending={isSaving}
          onPress={() => {
            if (!code) return setError('Choose a reason.');
            if (reason?.needsNote && !note.trim()) return setError('Name the law relied on.');
            void onWithhold(code, note.trim() || undefined);
          }}
        >
          Withhold
        </Button>
        <Button variant="quiet" onPress={onCancel}>
          Cancel
        </Button>
      </div>
    </div>
  );
}
