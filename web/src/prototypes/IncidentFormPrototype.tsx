import { AlertTriangle, Check, Circle, MapPin, Plus, Save, Unlock, X } from 'lucide-react';
import { Button } from '../components/Button';
import { DateTimeField } from '../components/DateTimeField';
import { LockBadge } from '../components/LockBadge';
import { StatusBadge } from '../components/StatusBadge';
import { TextField } from '../components/fields';
import styles from './prototypes.module.css';

const readiness = [
  { label: 'Incident number', done: true },
  { label: 'Occurred on', done: true },
  { label: 'Location', done: true },
  { label: 'At least one offense', done: true },
  { label: 'Narrative', done: false },
];

/** The list screen with the same direction, theme and density. */
function listHref() {
  const params = new URLSearchParams(window.location.search);
  params.set('screen', 'list');
  return `?${params.toString()}`;
}

export function IncidentFormPrototype() {
  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <a href={listHref()}>Incidents</a>
          </li>
          <li aria-current="page">2026-004512</li>
        </ol>
      </nav>

      <div className={styles.pageHeader}>
        <div>
          <p className={styles.eyebrow}>
            Incident · <span className={styles.recordNumberInline}>ID 1042</span>
          </p>
          <h1>
            <span className={styles.recordNumberInline}>2026-004512</span>
          </h1>
          <p className={styles.meta}>
            <StatusBadge status="Draft" /> Created by Off. J. Castillo · 26 Nov 2026 14:02
          </p>
        </div>
      </div>

      <div className={styles.lockBanner} role="status">
        <div className={styles.lockBannerText}>
          <LockBadge holder="you" isYou />
          <span>
            You are editing. The lock lapses after <strong>10 minutes</strong> without input.
          </span>
        </div>
        <div className={styles.lockBannerActions}>
          <Button variant="secondary">
            <Unlock aria-hidden="true" />
            Release
            <kbd aria-hidden="true">Esc</kbd>
          </Button>
          <Button variant="primary">
            <Save aria-hidden="true" />
            Save
            <kbd className={styles.kbdOnAccent} aria-hidden="true">
              Alt S
            </kbd>
          </Button>
        </div>
      </div>

      <div className={styles.errorSummary} role="alert" aria-labelledby="error-summary-title">
        <AlertTriangle aria-hidden="true" />
        <div>
          <h2 id="error-summary-title">1 field needs attention</h2>
          <ul>
            <li>
              <a href="#cfs">CFS number: must be 30 characters or fewer.</a>
            </li>
          </ul>
        </div>
      </div>

      <div className={styles.formLayout}>
        <form className={styles.formColumn} aria-label="Incident details" onSubmit={(e) => e.preventDefault()}>
          <section className={styles.card} aria-labelledby="sec-numbers">
            <h2 id="sec-numbers" className={styles.cardTitle}>
              Report numbers
            </h2>
            <div className={styles.grid3}>
              <TextField label="Incident number" isRequired defaultValue="2026-004512" mono />
              <TextField
                id="cfs"
                label="CFS number"
                defaultValue="CAD-26-1126-0331-PATROL-B-SECTOR-4"
                error="Must be 30 characters or fewer."
                mono
              />
              <TextField label="Local number" description="Optional" mono />
            </div>
          </section>

          <section className={styles.card} aria-labelledby="sec-when">
            <h2 id="sec-when" className={styles.cardTitle}>
              When and where
            </h2>
            <div className={styles.grid2}>
              <DateTimeField
                label="Occurred on"
                timeZone="America/Chicago"
                isRequired
                value="2026-11-26T13:40"
                onChange={() => undefined}
                description="Central Time (America/Chicago)"
              />
              <div className={styles.locationField}>
                <span className={styles.fakeLabel} id="loc-label">
                  Location
                  <span aria-hidden="true" className={styles.requiredMark}>
                    *
                  </span>
                  <span className="sr-only"> (required)</span>
                </span>
                <div className={styles.locationValue} aria-labelledby="loc-label" role="group">
                  <MapPin aria-hidden="true" />
                  <div>
                    <p className={styles.locationLine}>1400 W Main St</p>
                    <p className={styles.locationSub}>Demo City, TX 75001 · Beat 14</p>
                  </div>
                  <Button variant="quiet" aria-label="Change location">
                    Change
                  </Button>
                </div>
              </div>
            </div>
          </section>

          <section className={styles.card} aria-labelledby="sec-desc">
            <h2 id="sec-desc" className={styles.cardTitle}>
              Description
            </h2>
            <TextField
              label="Summary"
              multiline
              rows={3}
              defaultValue="Resident returned home to find the rear door forced. Television and a jewelry box taken from the bedroom."
            />
          </section>

          <section className={styles.card} aria-labelledby="sec-charges">
            <div className={styles.cardHead}>
              <h2 id="sec-charges" className={styles.cardTitle}>
                Offenses
              </h2>
              <Button variant="secondary">
                <Plus aria-hidden="true" />
                Add offense
              </Button>
            </div>
            <ul className={styles.chargeList}>
              <li>
                <div>
                  <p className={styles.chargeName}>Burglary of habitation</p>
                  <p className={styles.chargeMeta}>Penal Code 30.02(c)(2) · Felony, second degree · NIBRS 220</p>
                </div>
                <Button variant="quiet" aria-label="Remove burglary of habitation">
                  <X aria-hidden="true" />
                </Button>
              </li>
              <li>
                <div>
                  <p className={styles.chargeName}>Criminal mischief, $750 to $2,500</p>
                  <p className={styles.chargeMeta}>Penal Code 28.03(b)(3) · Class A misdemeanor · NIBRS 290</p>
                </div>
                <Button variant="quiet" aria-label="Remove criminal mischief">
                  <X aria-hidden="true" />
                </Button>
              </li>
            </ul>
          </section>
        </form>

        <aside className={styles.sideColumn} aria-labelledby="readiness-title">
          <section className={styles.card}>
            <h2 id="readiness-title" className={styles.cardTitle}>
              Ready to open
            </h2>
            <p className={styles.meta}>4 of 5 required by your agency</p>
            <div className={styles.progress} aria-hidden="true">
              <span style={{ width: '80%' }} />
            </div>
            <ul className={styles.checklist}>
              {readiness.map((r) => (
                <li key={r.label} className={r.done ? styles.done : styles.todo}>
                  {r.done ? <Check aria-hidden="true" /> : <Circle aria-hidden="true" />}
                  <span>
                    {r.label}
                    <span className="sr-only">{r.done ? ', complete' : ', missing'}</span>
                  </span>
                </li>
              ))}
            </ul>
          </section>
        </aside>
      </div>
    </>
  );
}
