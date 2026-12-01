// "Scan licence" on the new-name form (roadmap 2.1; the classic DriversLicenseScanPanel). A keyboard-wedge scanner
// types the barcode into the focused box, a pasted scan works the same way. The text goes to the server once and is
// cleared at once: it is never kept. The server decides what it can read and says why when it cannot.
import { useRef, useState } from 'react';
import { ScanLine } from 'lucide-react';
import { Button } from '../../components/Button';
import { CheckboxField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { readLicenceScan, type LicenceScan } from './api';
import styles from './names.module.css';

export interface LicenceScanPanelProps {
  onScanned: (scan: LicenceScan) => void;
  /** The scan was cleared or a later one failed: the card's address is no longer to be added. */
  onForgotten: () => void;
  addAddress: boolean;
  onAddAddress: (add: boolean) => void;
}

export function LicenceScanPanel({ onScanned, onForgotten, addAddress, onAddAddress }: LicenceScanPanelProps) {
  const [text, setText] = useState('');
  const [reading, setReading] = useState(false);
  const [result, setResult] = useState<LicenceScan>();
  const [problem, setProblem] = useState<unknown>();
  const [message, setMessage] = useState<string>();
  const busy = useRef(false);

  const read = async () => {
    const payload = text;
    if (busy.current || payload.trim() === '') return;
    busy.current = true;
    setReading(true);
    setProblem(undefined);
    setMessage(undefined);
    // Cleared before the answer: the scan is not kept anywhere on this screen.
    setText('');
    try {
      const scan = await readLicenceScan(payload);
      if (scan.success) {
        setResult(scan);
        onScanned(scan);
      } else {
        setResult(undefined);
        onForgotten();
        setMessage(scan.error ?? 'The card could not be read.');
      }
    } catch (e) {
      setResult(undefined);
      onForgotten();
      setProblem(e);
    } finally {
      busy.current = false;
      setReading(false);
    }
  };
  const clear = () => {
    setResult(undefined);
    setMessage(undefined);
    setProblem(undefined);
    onForgotten();
  };

  const address = result?.address;
  return (
    <section className={styles.card} aria-labelledby="licence-scan-title">
      <h2 id="licence-scan-title" className={styles.cardTitle}>
        Scan licence
      </h2>
      <p className={styles.muted}>
        Click in the box and scan the barcode on the back of the licence or ID card, or paste the scanned text. The form
        is filled for you to check; nothing is saved until you create the name.
      </p>
      <TextField
        label="Scanned barcode"
        description="The scan is read as soon as it arrives and then cleared. It is not stored."
        multiline
        rows={2}
        mono
        value={text}
        onChange={setText}
        autoComplete="off"
      />
      <div className={styles.formActions}>
        <Button variant="secondary" onPress={() => void read()} isDisabled={reading || text.trim() === ''}>
          <ScanLine aria-hidden="true" />
          {reading ? 'Reading…' : 'Read scan'}
        </Button>
        {(result || message) && (
          <Button variant="quiet" onPress={clear}>
            Clear results
          </Button>
        )}
      </div>
      {message && <StatusMessage kind="error">{message}</StatusMessage>}
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not read the scan" onDismiss={() => setProblem(undefined)} />
      )}
      {result && (
        <div data-testid="licence-scan-review">
          <p role="status">
            Read from the {result.documentType === 'ID' ? 'ID card' : 'licence'}. Check these against the card.
            {result.isExpired && ' It is expired.'}
            {result.isUnder21 && ' The person is under 21.'}
          </p>
          {result.warnings?.map((w) => (
            <StatusMessage key={w} kind="warning">
              {w}
            </StatusMessage>
          ))}
          <table className={styles.scanTable}>
            <caption className="sr-only">What the scan filled</caption>
            <thead>
              <tr>
                <th scope="col">Field</th>
                <th scope="col">From the card</th>
                <th scope="col">Filled</th>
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
                  <td>{f.filled ? 'Filled' : 'Not filled'}</td>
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
              />
              <p className={styles.muted}>
                The address on the card as of its issue date, which may not be where the person lives now.
              </p>
            </div>
          )}
        </div>
      )}
    </section>
  );
}
