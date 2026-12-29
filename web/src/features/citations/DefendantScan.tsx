// "Scan licence" for a citation's defendant (roadmap 2.1): the server reads the card (the new-name screen's panel),
// then the name index is checked with the same search-before-create the name screens use, before a new name is
// offered. Nobody is chosen or created without a press. The barcode text is never held here, only the server's
// reading of it, and that goes when the scan is closed.
import { useEffect, useRef, useState } from 'react';
import { findMatches, type FindNameMatchesRequest } from '../../api/names';
import { Button } from '../../components/Button';
import { MatchCard, MatchList, type MatchCandidate } from '../../components/DuplicateReview';
import { StatusMessage } from '../../components/StatusMessage';
import { NewNameDialog, type ChosenName } from '../arrests/NewNameDialog';
import { nameLabel } from '../arrests/ArresteePicker';
import type { LicenceScan } from '../names/api';
import { LicenceScanPanel } from '../names/LicenceScanPanel';
import { calendarDate } from '../names/nameDisplay';
import styles from './citations.module.css';

export interface DefendantScanProps {
  onChosen: (name: ChosenName) => void;
  onClose: () => void;
  /** True while a scan is being read: the citation must not be created meanwhile. */
  onPending: (pending: boolean) => void;
  /** The citation is being created. */
  locked: boolean;
}

/** The card as the index check takes it; undefined without a last name, which the check needs. */
export function cardMatchRequest(scan: LicenceScan): FindNameMatchesRequest | undefined {
  if (!scan.lastName) return undefined;
  return {
    nameType: 'Person',
    lastOrBusinessName: scan.lastName,
    firstName: scan.firstName ?? null,
    dateOfBirth: calendarDate(scan.dateOfBirth) ?? null,
    sexId: scan.sexId ?? null,
    driversLicenseNumber: scan.driversLicenseNumber ?? null,
    driversLicenseStateId: scan.driversLicenseStateId ?? null,
    isUnidentified: false,
    maxResults: 10,
  };
}

type Found = { kind: 'searching' } | { kind: 'found'; matches: MatchCandidate[] } | { kind: 'failed' };

export function DefendantScan({ onChosen, onClose, onPending, locked }: DefendantScanProps) {
  const [scan, setScan] = useState<LicenceScan>();
  const [addAddress, setAddAddress] = useState(true);
  const [found, setFound] = useState<Found>();
  const [adding, setAdding] = useState(false);
  const check = useRef<AbortController>(null);
  // Leaving with a check still out: its answer is dropped, and the form is not left waiting.
  useEffect(
    () => () => {
      check.current?.abort();
      onPending(false);
    },
    [onPending],
  );

  const forget = () => {
    check.current?.abort();
    setScan(undefined);
    setFound(undefined);
  };
  const search = (read: LicenceScan) => {
    check.current?.abort();
    const request = cardMatchRequest(read);
    if (!request) return setFound(undefined);
    const controller = new AbortController();
    check.current = controller;
    setFound({ kind: 'searching' });
    findMatches(request, controller.signal).then(
      (matches) => {
        if (!controller.signal.aborted) setFound({ kind: 'found', matches: matches ?? [] });
      },
      () => {
        if (!controller.signal.aborted) setFound({ kind: 'failed' });
      },
    );
  };

  const matches = found?.kind === 'found' ? found.matches : [];
  return (
    <div className={styles.scan}>
      <LicenceScanPanel
        nested={{ intro: 'The name index is checked first; you choose who the defendant is.' }}
        focusOnOpen
        onScanned={(read) => {
          setScan(read);
          search(read);
        }}
        onForgotten={forget}
        onPending={onPending}
        locked={locked}
        addAddress={addAddress}
        onAddAddress={setAddAddress}
      />
      <p role="status" className={styles.muted}>
        {found?.kind === 'searching' && 'Checking the name index…'}
        {found?.kind === 'found' &&
          (matches.length === 0
            ? 'Nobody in the name index matches this card.'
            : `${matches.length} in the name index may be this person, best first.`)}
        {scan && !scan.lastName && 'The card gave no last name, so the name index was not checked. Search by name.'}
      </p>
      {found?.kind === 'failed' && (
        <StatusMessage
          kind="warning"
          actions={
            <Button variant="secondary" onPress={() => scan && search(scan)}>
              Check again
            </Button>
          }
        >
          The name index could not be checked. Check again, or search by name, before adding this person.
        </StatusMessage>
      )}
      {matches.length > 0 && (
        <MatchList>
          {matches.map((m) => (
            <MatchCard
              key={m.nameId}
              candidate={m}
              actions={
                <Button
                  isDisabled={locked}
                  onPress={() => onChosen({ id: m.nameId, label: nameLabel(m), dateOfBirth: m.dateOfBirth })}
                >
                  Choose {nameLabel(m)}
                </Button>
              }
            />
          ))}
        </MatchList>
      )}
      <div className={styles.linkRow}>
        {scan && found?.kind === 'found' && (
          <Button variant="secondary" isDisabled={locked} onPress={() => setAdding(true)}>
            {matches.length > 0 ? 'None of these: add this person…' : 'Add this person…'}
          </Button>
        )}
        <Button variant="quiet" onPress={onClose}>
          Close the scan
        </Button>
      </div>
      {adding && scan && (
        <NewNameDialog
          typed=""
          card={{ scan, addAddress }}
          onCancel={() => setAdding(false)}
          onChosen={(n) => {
            setAdding(false);
            onChosen(n);
          }}
        />
      )}
    </div>
  );
}
