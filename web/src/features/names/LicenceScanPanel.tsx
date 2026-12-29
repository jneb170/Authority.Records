// "Scan licence" on the new-name form (roadmap 2.1; the classic DriversLicenseScanPanel). A keyboard-wedge scanner
// types the barcode into the focused box, a pasted scan works the same way. The text goes to the server once and is
// cleared at once: it is never kept. The server decides what it can read and says why when it cannot.
import { useEffect, useRef, useState } from 'react';
import { ScanLine } from 'lucide-react';
import { Button } from '../../components/Button';
import { CheckboxField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { readLicenceScan, type LicenceScan } from './api';
import styles from './names.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';

export interface LicenceScanPanelProps {
  onScanned: (scan: LicenceScan) => void;
  /** The scan was cleared or a later one failed: the card's address is no longer to be added. */
  onForgotten: () => void;
  /** True while a scan is being read or is waiting to be: the form must not be submitted meanwhile. */
  onPending: (pending: boolean) => void;
  /** The name is being created: a scan must not change the form now. */
  locked?: boolean;
  addAddress: boolean;
  onAddAddress: (add: boolean) => void;
  /** Inside another card (the citation's defendant): no card of its own, a lower heading, and what happens next. */
  nested?: { intro: string } | undefined;
  /** The box takes the cursor when the panel appears, for a panel the user has just asked for. */
  focusOnOpen?: boolean;
}

/** What a wedge scanner's burst looks like: at least this many characters, then this long a pause. */
const minScanLength = 20;
const quietMs = 350;

export function LicenceScanPanel({
  onScanned,
  onForgotten,
  onPending,
  locked = false,
  addAddress,
  onAddAddress,
  nested,
  focusOnOpen = false,
}: LicenceScanPanelProps) {
  const [text, setText] = useState('');
  // A scan pasted or typed and not yet read counts as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(text !== '');
  const [reading, setReading] = useState(false);
  const [result, setResult] = useState<LicenceScan>();
  const [problem, setProblem] = useState<unknown>();
  const [message, setMessage] = useState<string>();
  const busy = useRef(false);
  const box = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  // A read that finishes after Clear, or after a later scan, is dropped.
  const sequence = useRef(0);

  // A read still out when the panel closes is dropped: nothing is done with a scan the user left.
  useEffect(
    () => () => {
      sequence.current++;
    },
    [],
  );

  // The scan box is never spell-checked or completed by the browser: its text is a person's details.
  useEffect(() => {
    const el = box.current;
    if (!el) return;
    el.spellcheck = false;
    el.setAttribute('autocapitalize', 'off');
    el.setAttribute('autocomplete', 'off');
    if (focusOnOpen) el.focus();
  }, [focusOnOpen]);

  const read = async () => {
    const payload = text;
    if (locked || busy.current || payload.trim() === '') return;
    busy.current = true;
    const mine = ++sequence.current;
    setReading(true);
    setProblem(undefined);
    setMessage(undefined);
    // Cleared before the answer: the scan is not kept anywhere on this screen.
    setText('');
    try {
      const scan = await readLicenceScan(payload);
      if (mine !== sequence.current) return;
      if (scan.success) {
        setResult(scan);
        onAddAddress(true);
        onScanned(scan);
      } else {
        setResult(undefined);
        onForgotten();
        setMessage(scan.error ?? 'The card could not be read.');
      }
    } catch (e) {
      if (mine !== sequence.current) return;
      setResult(undefined);
      onForgotten();
      setProblem(e);
    } finally {
      busy.current = false;
      setReading(false);
      box.current?.focus();
    }
  };
  // A keyboard-wedge scanner types the whole barcode in a burst: read it once typing has paused.
  useEffect(() => {
    if (locked || reading || text.length < minScanLength) return;
    const timer = setTimeout(() => void read(), quietMs);
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- `read` only reads `text`, which is the dependency
  }, [text, reading, locked]);

  const clear = () => {
    sequence.current++;
    setText('');
    box.current?.focus();
    setResult(undefined);
    setMessage(undefined);
    setProblem(undefined);
    onForgotten();
  };

  const pending = reading || text.length >= minScanLength;
  useEffect(() => {
    onPending(pending);
  }, [pending, onPending]);

  const address = result?.address;
  const Title = nested ? 'h3' : 'h2';
  return (
    <section className={nested ? undefined : styles.card} aria-labelledby="licence-scan-title">
      <Title id="licence-scan-title" className={nested ? undefined : styles.cardTitle}>
        Scan licence
      </Title>
      <p className={styles.muted}>
        Click in the box and scan the barcode on the back of the licence or ID card, or paste the scanned text.{' '}
        {nested ? nested.intro : 'The form is filled for you to check; nothing is saved until you create the name.'}
      </p>
      <TextField
        label="Scanned barcode"
        // A scanner on a tablet types as a keyboard does: nothing may be corrected or capitalized.
        autoCapitalize="none"
        spellCheck={false}
        description="Read when the scanner stops typing or you press Read scan, then cleared. Not stored."
        multiline
        rows={2}
        mono
        value={text}
        onChange={setText}
        autoComplete="off"
        inputRef={box}
      />
      <div className={styles.formActions}>
        <Button variant="secondary" onPress={() => void read()} isDisabled={locked || text.trim() === ''}>
          <ScanLine aria-hidden="true" />
          {reading ? 'Reading…' : 'Read scan'}
        </Button>
        {(result || message) && (
          <Button variant="quiet" onPress={clear}>
            Clear results
          </Button>
        )}
      </div>
      <div aria-live="polite">
        {message && <StatusMessage kind="error">{message}</StatusMessage>}
        {result && (
          <p>
            Read from the {result.documentType === 'ID' ? 'ID card' : 'licence'}. Check these against the card.
            {result.isExpired && ' It is expired.'}
            {result.isUnder21 && ' The person is under 21.'}
          </p>
        )}
      </div>
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not read the scan" onDismiss={() => setProblem(undefined)} />
      )}
      {result && (
        <div data-testid="licence-scan-review">
          {result.warnings?.map((w) => (
            <StatusMessage key={w} kind="warning">
              {w}
            </StatusMessage>
          ))}
          <table className={styles.scanTable}>
            <caption className="sr-only">{nested ? 'What the card says' : 'What the scan filled'}</caption>
            <thead>
              <tr>
                <th scope="col">Field</th>
                <th scope="col">From the card</th>
                {!nested && <th scope="col">Filled</th>}
              </tr>
            </thead>
            <tbody>
              {result.fields?.map((f) => (
                <tr key={f.label}>
                  <th scope="row">{f.label}</th>
                  <td>
                    {f.value}
                    {f.note && <div className={styles.muted}>{f.note}</div>}
                  </td>
                  {!nested && <td>{f.filled ? 'Filled' : 'Not filled'}</td>}
                </tr>
              ))}
            </tbody>
          </table>
          {address?.oneLine && (
            <div>
              <p>
                <strong>Address:</strong> {address.oneLine}
              </p>
              <CheckboxField
                isSelected={addAddress}
                onChange={onAddAddress}
                label="Add it to the name’s addresses when the name is created"
                description="The card’s address as of its issue date; the person may have moved. A scan does not prove the card is genuine."
              />
            </div>
          )}
        </div>
      )}
    </section>
  );
}
