// The page of an item the user is told of by its tag alone (roadmap 1.20): it came from a report a court sealed, and they work in the
// property room but may not open that report. The server sends the tag, the shelf and nothing else, and says no more than "legal hold", so
// nothing else is asked for here: not its chain, its holds or its disposals. The room still keeps it: it is moved between shelves, checked in
// when it is on none, and labelled. Every other act waits for a custodian of records.
import { useEffect, useRef, useState } from 'react';
import { Link } from '@tanstack/react-router';
import type { AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { StatusMessage } from '../../components/StatusMessage';
import type { TagOnlyItem } from './api';
import { CustodyActForm, actDone, type BatchKind } from './CustodyActForm';
import { tagOnlyWhere } from './display';
import { EvidencePrintPointer, LegalHoldBadge } from './EvidenceParts';
import { ItemLabelsButton } from './EvidencePrints';
import styles from './evidence.module.css';

export function LegalHoldItem({ item, settings }: { item: TagOnlyItem; settings: AgencySettings }) {
  const user = useCurrentUser();
  const [done, setDone] = useState<string>();
  const doneRef = useRef<HTMLDivElement>(null);
  const mayAct = hasPermission(user, Permissions.evidenceCustody);
  // Out, missing and gone are told alike, so a check-in is offered for all three and the server refuses it for the last two.
  const kind: BatchKind = item.locationId ? 'Moved' : 'CheckedIn';

  useEffect(() => {
    document.title = `Evidence ${item.tagNumber} — Authority Records`;
  }, [item.tagNumber]);

  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Evidence"
        title={`Tag ${item.tagNumber}`}
        meta={<LegalHoldBadge />}
        actions={
          <Link className={styles.secondaryLink} to="/evidence" search={{}}>
            All evidence
          </Link>
        }
      />
      <div ref={doneRef} tabIndex={-1}>
        {done && (
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done}
          </StatusMessage>
        )}
      </div>
      <StatusMessage kind="info" title="This item is under a legal hold">
        Only its tag and its shelf are shown to you. For anything else about it, ask a custodian of records.
      </StatusMessage>
      <div className={styles.layout}>
        <div className={styles.column}>
          <section className={styles.card} aria-labelledby="evidence-where-title">
            <h2 id="evidence-where-title" className={styles.cardTitle}>
              Where it is
            </h2>
            <p>{tagOnlyWhere(item)}</p>
          </section>
        </div>
        <div className={styles.column}>
          {mayAct && (
            <section className={styles.card} aria-labelledby="evidence-act-title">
              <h2 id="evidence-act-title" className={styles.cardTitle}>
                Record an act
              </h2>
              <CustodyActForm
                key={kind}
                kinds={[kind]}
                target={{ itemIds: [item.id] }}
                isRecordedAsNow
                settings={settings}
                label={`Record an act on tag ${item.tagNumber}`}
                onRecorded={() => {
                  setDone(`Tag ${item.tagNumber} ${actDone[kind]}.`);
                  requestAnimationFrame(() => doneRef.current?.focus());
                }}
              />
            </section>
          )}
          {hasPermission(user, Permissions.recordsPrint) && (
            <section className={styles.card} aria-labelledby="evidence-prints-title">
              <h2 id="evidence-prints-title" className={styles.cardTitle}>
                Print
              </h2>
              <div className={styles.actions}>
                <ItemLabelsButton user={user} tags={[item.tagNumber]} />
              </div>
            </section>
          )}
        </div>
      </div>
    </>
  );
}
