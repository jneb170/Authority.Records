// One element of a release copy on the workbench (D10 to D16): its value as the copy would hold it (never a value the
// law withholds or the reader cannot read: the server sends none), what the law fixes about it, the clerk's decision,
// and the actions the clerk may take. Nothing goes out unless it is included; a protected element can only be withheld.
import { useState } from 'react';
import { Ban, Check, HelpCircle, ShieldCheck, UserRoundX } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { SelectField, TextField } from '../../components/fields';
import type { ReleaseCopyElement, ReleaseReason, ReleaseSpanInput } from './api';
import { FreeTextReview, MarkedText } from './FreeTextReview';
import { ElementStateBadges } from './ReleaseBadges';
import styles from './release.module.css';

export interface ElementActions {
  include: (element: ReleaseCopyElement, spans?: ReleaseSpanInput[], reviewed?: boolean, note?: string) => void;
  withhold: (element: ReleaseCopyElement, reasonCode: string, note: string | undefined) => void;
  confirm: (kind: 'Age' | 'Location', key: string) => void;
  recordPseudonym?: (involvementId: string, label: string) => void;
}

/** "person.{involvementId}.name" → the involvement, for "Record a pseudonym". */
export const involvementOf = (key: string) => /^person\.([0-9a-f-]{36})\.name$/i.exec(key)?.[1];

export function CopyElementRow({
  element,
  reasons,
  canDecide,
  isSaving,
  actions,
}: {
  element: ReleaseCopyElement;
  reasons: readonly ReleaseReason[];
  /** release.prepare, a draft copy, not refused. */
  canDecide: boolean;
  isSaving: boolean;
  actions: ElementActions;
}) {
  const [withholding, setWithholding] = useState(false);
  const [reviewing, setReviewing] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const p = element.protection;
  const locked = p === 'Withheld' || p === 'Unreadable';
  const needsConfirmation = (p === 'NeedsAgeConfirmation' || p === 'NeedsLocationConfirmation') && !element.confirmed;
  const decide = canDecide && !locked;
  const involvement = involvementOf(element.key);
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
        <ElementStateBadges element={element} />
      </div>
      {(decide || (canDecide && involvement && p !== 'Pseudonym' && actions.recordPseudonym)) && (
        <div className={styles.elementDetail}>
          <div className={styles.actions}>
            {decide && needsConfirmation && element.confirmationKey && (
              <Button onPress={() => setConfirming(true)} isDisabled={isSaving}>
                <ShieldCheck aria-hidden="true" />
                {p === 'NeedsAgeConfirmation' ? 'Confirm the age…' : 'Confirm the location…'}
              </Button>
            )}
            {decide && !element.isFreeText && (
              <Button
                variant="primary"
                onPress={() => actions.include(element)}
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
            {canDecide && involvement && p !== 'Pseudonym' && actions.recordPseudonym && (
              <Button variant="quiet" onPress={() => actions.recordPseudonym?.(involvement, element.label)}>
                <UserRoundX aria-hidden="true" />
                Record a pseudonym…
              </Button>
            )}
          </div>
          {withholding && (
            <WithholdForm
              reasons={reasons}
              initial={element.decision === 'Withheld' ? element.reasonCode : undefined}
              isSaving={isSaving}
              onCancel={() => setWithholding(false)}
              onWithhold={(code, note) => {
                actions.withhold(element, code, note);
                setWithholding(false);
              }}
            />
          )}
          {reviewing && (
            <FreeTextReview
              element={element}
              reasons={reasons}
              canDecide={decide}
              isSaving={isSaving}
              onInclude={(spans, reviewed, note) => {
                actions.include(element, spans, reviewed, note);
                setReviewing(false);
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
      return (
        <span>
          The copy shows the pseudonym <strong>{element.value}</strong> in place of the name.
        </span>
      );
  }
  if (element.isFreeText)
    return element.value ? (
      <MarkedText element={element} reasons={reasons} clerkSpans={element.clerkSpans} />
    ) : (
      <span className={styles.protectedValue}>No text.</span>
    );
  return <span>{element.value}</span>;
}

function WithholdForm({
  reasons,
  initial,
  isSaving,
  onCancel,
  onWithhold,
}: {
  reasons: readonly ReleaseReason[];
  initial: string | null | undefined;
  isSaving: boolean;
  onCancel: () => void;
  onWithhold: (code: string, note: string | undefined) => void;
}) {
  const [code, setCode] = useState(initial ?? '');
  const [note, setNote] = useState('');
  const [error, setError] = useState<string>();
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
            ? `The copy prints "[Withheld: ${reason.printedCitation}]".${reason.needsRuling ? ' Withholding under it needs an Attorney General decision.' : ''}`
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
            onWithhold(code, note.trim() || undefined);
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
