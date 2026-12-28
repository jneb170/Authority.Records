// The evidence module's prints from the browser (roadmap 1.11 PR 10a, D20 and D21): labels, a hand-off's receipt, the chain of
// custody for court, a count's discrepancy report and a disposition request's record. Each is a PDF the server makes and logs under its output number
// (components/DownloadButtons.tsx, api/download.ts). A button shows only where the server would print for the user: records.print
// with the evidence permission the print asks for. The server still decides each one, and its refusal is shown as it words it.
import { useState } from 'react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { DownloadPdfButton } from '../../components/DownloadButtons';
import { TextField } from '../../components/fields';
import { printChain, printItemLabels, printLocationLabels, printReceipt, type HandOff } from './api';
import { printDisposition } from './dispositionApi';
import { printInventory } from './inventoryApi';
import styles from './evidence.module.css';

/** The longest "copy for" the output log keeps (RecordOutputs.RecipientMaxLength). */
const recipientMaxLength = 120;

export const mayPrintItemLabels = (user: CurrentUser) =>
  hasPermission(user, Permissions.recordsPrint) &&
  (hasPermission(user, Permissions.evidenceCustody) || hasPermission(user, Permissions.evidenceIntake));

export const mayPrintLocationLabels = (user: CurrentUser) =>
  hasPermission(user, Permissions.recordsPrint) && hasPermission(user, Permissions.evidenceManage);

/** Barcode labels for the items with these tags, one each. */
export function ItemLabelsButton({ user, tags }: { user: CurrentUser; tags: string[] }) {
  if (tags.length === 0 || !mayPrintItemLabels(user)) return null;
  return (
    <DownloadPdfButton
      inline
      label={tags.length === 1 ? 'Print its label' : `Print ${tags.length} labels`}
      busyLabel="Preparing the labels…"
      failure="Could not print the labels"
      send={printItemLabels(tags)}
      fallbackName="evidence-labels.pdf"
    />
  );
}

export function LocationLabelsButton({
  user,
  locationIds,
  label,
}: {
  user: CurrentUser;
  locationIds: string[];
  label: string;
}) {
  if (locationIds.length === 0 || !mayPrintLocationLabels(user)) return null;
  return (
    <DownloadPdfButton
      inline
      label={label}
      busyLabel="Preparing the labels…"
      failure="Could not print the labels"
      send={printLocationLabels(locationIds)}
      fallbackName="location-labels.pdf"
    />
  );
}

/** The receipt of one hand-off, for both to sign. Who may print it is the caller's to say (`mayPrintReceipt`). */
export function ReceiptButton({ user, handOffs }: { user: CurrentUser; handOffs: HandOff[] }) {
  if (handOffs.length === 0 || !hasPermission(user, Permissions.recordsPrint)) return null;
  return (
    <DownloadPdfButton
      inline
      label="Print the receipt"
      busyLabel="Preparing the receipt…"
      failure="Could not print the receipt"
      send={printReceipt(handOffs)}
      fallbackName="evidence-receipt.pdf"
    />
  );
}

/** Who a paper's copy is for: printed on it and kept in the output log. */
function CopyFor({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  return (
    <TextField
      label="Copy for"
      help="Who the copy is for, such as a prosecutor or a court. It is printed on the paper and kept in the print log."
      value={value}
      onChange={onChange}
      maxLength={recipientMaxLength}
    />
  );
}

/** An item's papers: its label, and its chain of custody for court. */
export function ItemPrints({ user, itemId, tag }: { user: CurrentUser; itemId: string; tag: string }) {
  const [recipient, setRecipient] = useState('');
  if (!hasPermission(user, Permissions.recordsPrint)) return null;
  return (
    <section className={styles.card} aria-labelledby="evidence-prints-title">
      <h2 id="evidence-prints-title" className={styles.cardTitle}>
        Print
      </h2>
      <div className={styles.actForm}>
        <ItemLabelsButton user={user} tags={[tag]} />
        <CopyFor value={recipient} onChange={setRecipient} />
        <DownloadPdfButton
          inline
          label="Print the chain of custody"
          busyLabel="Checking the chain and preparing it…"
          failure="Could not print the chain of custody"
          send={printChain(itemId, recipient.trim() || null)}
          fallbackName={`chain-of-custody-${tag}.pdf`}
        />
      </div>
    </section>
  );
}

/** A completed count's discrepancy report. */
export function DiscrepancyReport({
  user,
  inventoryId,
  number,
}: {
  user: CurrentUser;
  inventoryId: string;
  number: number;
}) {
  const [recipient, setRecipient] = useState('');
  if (!hasPermission(user, Permissions.recordsPrint)) return null;
  return (
    <section className={styles.card} aria-labelledby="inventory-print-title">
      <h2 id="inventory-print-title" className={styles.cardTitle}>
        Print
      </h2>
      <div className={styles.actForm}>
        <CopyFor value={recipient} onChange={setRecipient} />
        <DownloadPdfButton
          inline
          label="Print the discrepancy report"
          busyLabel="Preparing the report…"
          failure="Could not print the discrepancy report"
          send={printInventory(inventoryId, recipient.trim() || null)}
          fallbackName={`discrepancy-report-${number}.pdf`}
        />
      </div>
    </section>
  );
}

/** A disposition request's record, however the request stands. */
export function DispositionRecord({
  user,
  requestId,
  number,
}: {
  user: CurrentUser;
  requestId: string;
  number: number;
}) {
  const [recipient, setRecipient] = useState('');
  if (!hasPermission(user, Permissions.recordsPrint)) return null;
  return (
    <section className={styles.card} aria-labelledby="disposition-print-title">
      <h2 id="disposition-print-title" className={styles.cardTitle}>
        Print
      </h2>
      <div className={styles.actForm}>
        <CopyFor value={recipient} onChange={setRecipient} />
        <DownloadPdfButton
          inline
          label="Print the disposition record"
          busyLabel="Preparing the record…"
          failure="Could not print the disposition record"
          send={printDisposition(requestId, recipient.trim() || null)}
          fallbackName={`disposition-record-${number}.pdf`}
        />
      </div>
    </section>
  );
}
