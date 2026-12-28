// The offline trial's page, /app/offline-trial (roadmap 3.10, PR 4; Documents/specs/3.10-offline-mode.md, "What needs a test on a real
// device"): whether the app opens, and a passkey unlocks what it kept, on this device with no connection. It holds no record, sends
// nothing, and signs nobody in. It exists only while the host's switch is on (404 of trial.json otherwise), and goes when PR 5a comes.
//
// It stands outside the signed-in layout, whose route asks the server who is signed in and so can't open with no connection. Who may
// set the trial up is asked of the session once, then; after that the page shows only the tester's own sealed sentence, to
// whoever holds the device.
import { useCallback, useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { api, unwrap } from '../../api/client';
import { ApiProblem } from '../../api/problems';
import { hasPermission, sessionQuery } from '../../auth/session';
import { Permissions } from '../../auth/permissions';
import { Button } from '../../components/Button';
import { ChoiceField } from '../../components/ChoiceField';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField, TextField } from '../../components/fields';
import { StatusMessage, type StatusKind } from '../../components/StatusMessage';
import { Dd } from '../../components/Value';
import { RootNotFoundScreen } from '../../layout/NotFoundScreen';
import { utcInstant } from '../../time/zonedTime';
import {
  answeredByWorker,
  askServer,
  askToKeep,
  browserFacts,
  canKeepApp,
  dropApp,
  keepApp,
  offerInstall,
  pageSource,
  runsInstalled,
} from './device';
import { makeSigningKey, open, seal, signingKeyWorks } from './keys';
import { askPasskey, kindLabel, makePasskey, passkeyKinds, promptProblem, type PasskeyKind } from './passkey';
import { event, pageSourceText, passkeyText, resultsText } from './results';
import {
  changeTrial,
  readTrial,
  removeTrial,
  startTrial,
  type Trial,
  type TrialEvent,
  type TrialPasskey,
} from './trialStore';
import styles from './OfflineTrialScreen.module.css';

const trialPath = '/app/offline-trial';

export interface OfflineTrialSearch {
  /** `home`: opened from the installed app's own start address, so the browser honoured the manifest. */
  from?: string | undefined;
  /** When the idle lock was due before this page was opened again (step 4). */
  idle?: string | undefined;
}

interface Said {
  kind: StatusKind;
  text: string;
}

const seconds = (ms: number) => `${(ms / 1000).toFixed(1)} s`;

export function OfflineTrialScreen({ from, idle, onIdleRead }: OfflineTrialSearch & { onIdleRead: () => void }) {
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    document.title = 'Offline unlock trial — Authority Records';
    heading.current?.focus();
  }, []);

  // Asked with the browser "offline" too: a server on this computer still answers then, and the page has to know when it does not.
  const server = useQuery({
    queryKey: ['offline-trial', 'server'],
    queryFn: () => askServer(),
    networkMode: 'always',
    staleTime: 0,
  });
  const facts = useQuery({
    queryKey: ['offline-trial', 'facts'],
    queryFn: browserFacts,
    networkMode: 'always',
    staleTime: Infinity,
  }).data;
  // Where this page came from, and with it whether the app's worker answered for it: read once, as the page opens.
  const opened = useQuery({
    queryKey: ['offline-trial', 'opened'],
    queryFn: async () => {
      const byWorker = answeredByWorker();
      return { byWorker, source: byWorker ? ((await pageSource()) ?? null) : null };
    },
    networkMode: 'always',
    staleTime: Infinity,
    gcTime: Infinity,
  }).data;

  // Undefined until the device's store was read, null where the trial is not set up here.
  const [trial, setTrial] = useState<Trial | null | undefined>(undefined);
  const [storeProblem, setStoreProblem] = useState<string>();
  useEffect(() => {
    readTrial().then(
      (kept) => setTrial(kept ?? null),
      (error: unknown) => {
        setStoreProblem(promptProblem(error).said);
        setTrial(null);
      },
    );
  }, []);

  // What happened before the trial was set up, a failed set-up included, kept in memory until there is somewhere to write it.
  const [unwritten, setUnwritten] = useState<readonly TrialEvent[]>([]);
  const noteUnwritten = useCallback((text: string) => setUnwritten((before) => [...before, event(text)]), []);

  // The set-up and the removal take the button that was pressed off the page: the person is told here what happened, and the focus
  // goes to the page's heading.
  const [said, setSaid] = useState<string>();
  const say = useCallback((text: string) => {
    setSaid(text);
    heading.current?.focus();
  }, []);
  const showRemoved = useCallback(
    (text: string) => {
      setUnwritten([]);
      setTrial(null);
      say(`${text} The passkey stays until you delete it yourself.`);
    },
    [say],
  );

  const note = useCallback(
    async (text: string, change: (kept: Trial) => Trial = (kept) => kept) => {
      const changed = await changeTrial((kept) => ({ ...change(kept), events: [...kept.events, event(text)] }));
      if (changed) setTrial(changed);
      // In another tab, or with the browser's own data. Whatever the step that asked for this says next goes off the page too.
      else showRemoved('The trial was taken off this device meanwhile, and nothing more was kept.');
    },
    [showRemoved],
  );

  const installed = runsInstalled();
  const state = server.data?.state;
  const isSetUp = Boolean(trial);

  // The browser may install the app from this page only where the trial is, or was, switched on.
  const offers = state === 'on' || (isSetUp && state !== 'off');
  useEffect(() => (offers ? offerInstall() : undefined), [offers]);

  // Each opening is a line of the results: it is what the trial is about.
  const notedOpening = useRef(false);
  useEffect(() => {
    if (!isSetUp || !opened || !state || notedOpening.current) return;
    notedOpening.current = true;
    void (async () => {
      const kept = await askToKeep().catch(() => undefined);
      await note(
        [
          `Page opened ${installed ? 'as the installed app' : 'in a browser tab'}${from === 'home' ? ', at the app’s own start address' : ''}`,
          `it came from ${pageSourceText(opened.source ?? undefined, opened.byWorker)}`,
          state === 'unreachable' ? 'the server can’t be reached' : 'the server answers',
          `the browser is ${navigator.onLine ? 'online' : 'offline'}`,
          `storage kept when the disk is full: ${kept === undefined ? 'not said' : kept ? 'yes' : 'no'}`,
        ].join('; '),
      );
    })();
  }, [isSetUp, opened, state, installed, from, note]);

  if (trial === undefined || (trial === null && state === undefined)) {
    return (
      <Page heading={heading}>
        <p role="status">Checking this device and the server…</p>
      </Page>
    );
  }
  // Nothing here and nothing at the server: this address is no page, but for the word that everything is gone.
  if (trial === null && state === 'off') {
    if (!said) return <RootNotFoundScreen />;
    return (
      <Page heading={heading}>
        <StatusMessage kind="success">{said}</StatusMessage>
      </Page>
    );
  }

  const page = [
    { label: 'Opened as', value: installed ? 'the installed app' : 'a page in a browser tab' },
    { label: 'This page came from', value: opened ? pageSourceText(opened.source ?? undefined, opened.byWorker) : '…' },
    {
      label: 'Server',
      value:
        state === 'unreachable'
          ? 'can’t be reached'
          : state === 'off'
            ? 'has switched the trial off'
            : state
              ? 'answers'
              : '…',
    },
    { label: 'Server’s build', value: (server.data?.state === 'on' && server.data.revision) || 'not said' },
    { label: 'Address', value: window.location.origin },
  ];

  const results = (
    <Results
      title={trial ? '5. The results' : 'The results so far'}
      text={resultsText({ facts: facts ?? [], page, isSetUp, events: trial?.events ?? unwritten })}
    />
  );

  return (
    <Page heading={heading}>
      <p>
        This page finds out whether a passkey opens saved text on this device when there is no connection. It holds no
        record, and sends nothing. Type nothing real.
      </p>
      <dl className={styles.facts}>
        {page.slice(0, 3).map(({ label, value }) => (
          <div key={label}>
            <dt>{label}</dt>
            <Dd standIn>{value}</Dd>
          </div>
        ))}
      </dl>
      {said && <StatusMessage kind="success">{said}</StatusMessage>}
      {storeProblem && (
        <StatusMessage kind="error" title="This browser can’t keep the trial">
          It refused its store ({storeProblem}). A private window can do that.
        </StatusMessage>
      )}

      {trial === null ? (
        <>
          {state === 'on' ? (
            <>
              <IdleClock step={1} before={idle} onRead={onIdleRead} byWorker={opened?.byWorker} note={noteUnwritten} />
              <SetUp
                installed={installed}
                before={unwritten}
                note={noteUnwritten}
                onSetUp={(started) => {
                  // This opening was the set-up's; the next one is the first to be a line of its own.
                  notedOpening.current = true;
                  setTrial(started);
                  say('This device is set up. Go on with step 1.');
                }}
              />
            </>
          ) : (
            <StatusMessage kind="info" title="Nothing of the trial is on this device">
              It has to be set up once with a connection. The server can’t be reached now.
            </StatusMessage>
          )}
          {results}
        </>
      ) : (
        <>
          {state === 'off' ? (
            <StatusMessage kind="warning" title="The trial is switched off at the server">
              Copy the results if you still need them, then remove the trial from this device.
            </StatusMessage>
          ) : (
            <>
              <MakePasskey passkeys={trial.passkeys} note={note} />
              <Unlock trial={trial} note={note} />
              {state === 'on' && (
                <IdleClock step={4} before={idle} onRead={onIdleRead} byWorker={opened?.byWorker} note={note} />
              )}
            </>
          )}
          {results}
          <Remove onRemoved={() => showRemoved('The trial is off this device.')} />
        </>
      )}
    </Page>
  );
}

function Page({ heading, children }: { heading: React.Ref<HTMLHeadingElement>; children: ReactNode }) {
  return (
    <div className={styles.page}>
      <main className={styles.card} id="main-content">
        <h1 ref={heading} tabIndex={-1}>
          Offline unlock trial
        </h1>
        {children}
      </main>
    </div>
  );
}

function Step({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className={styles.step} aria-label={title}>
      <h2>{title}</h2>
      {children}
    </section>
  );
}

/** What a press led to, said under it. */
function Outcome({ said }: { said: Said | undefined }) {
  return said ? <StatusMessage kind={said.kind}>{said.text}</StatusMessage> : null;
}

type Note = (text: string, change?: (kept: Trial) => Trial) => Promise<void>;

/** After a set-up that failed: nothing half done stays, because with no trial kept the page has no button that takes the worker off. */
async function takeBack() {
  if (await readTrial().catch(() => undefined)) return;
  await dropApp();
  await removeTrial();
}

/** For an administrator who is no demo visitor; anybody else is told so. */
function SetUp({
  installed,
  before,
  note,
  onSetUp,
}: {
  installed: boolean;
  before: readonly TrialEvent[];
  note: (text: string) => void;
  onSetUp: (trial: Trial) => void;
}) {
  const session = useQuery(sessionQuery);
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<Said>();
  const user = session.data;

  async function setUp() {
    setBusy(true);
    setSaid(undefined);
    try {
      const start = performance.now();
      await keepApp();
      const kept = await askToKeep().catch(() => undefined);
      const trial: Trial = {
        setUpAt: Date.now(),
        signingKey: await makeSigningKey(),
        passkeys: [],
        events: [
          ...before,
          event(
            `Set up ${installed ? 'in the installed app' : 'in a browser tab'}: the app’s files kept in ${seconds(performance.now() - start)}; ` +
              `storage kept when the disk is full: ${kept === undefined ? 'not said' : kept ? 'yes' : 'no'}`,
          ),
        ],
      };
      onSetUp(await startTrial(trial));
    } catch (error) {
      await takeBack().catch(() => undefined);
      const problem = `This device could not be set up. ${promptProblem(error).said}`;
      note(problem);
      setSaid({ kind: 'error', text: problem });
      setBusy(false);
    }
  }

  return (
    <Step title="Set up this device">
      {session.isPending ? (
        <p>Checking who is signed in…</p>
      ) : session.isError ? (
        <StatusMessage kind="error" title="Could not check who is signed in">
          Open this page again.
        </StatusMessage>
      ) : !user ? (
        <p>
          <Link className="standaloneLink" to="/sign-in" search={{ returnTo: trialPath }}>
            Sign in as an administrator
          </Link>{' '}
          to set up the trial. You come back to this page.
        </p>
      ) : user.isDemoUser || !hasPermission(user, Permissions.adminUsers) ? (
        <p>
          Only an administrator can set up the trial, and not with a visitor’s account. Sign out and sign in as one.
        </p>
      ) : !canKeepApp() ? (
        <StatusMessage kind="error" title="This browser can’t keep the app">
          It has no service workers here. A private window can be the reason.
        </StatusMessage>
      ) : (
        <>
          <p>
            Keeps the app’s own files in this browser, so that it opens with no connection. On an iPhone, first add this
            page to the Home Screen and do every step in the app it makes: Safari’s tab keeps its own, separate store.
          </p>
          <Button variant="primary" isDisabled={busy} onPress={() => void setUp()}>
            {busy ? 'Setting up…' : 'Set up this device'}
          </Button>
        </>
      )}
      <Outcome said={said} />
    </Step>
  );
}

function MakePasskey({ passkeys, note }: { passkeys: readonly TrialPasskey[]; note: Note }) {
  const [kind, setKind] = useState<PasskeyKind>('device');
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<Said>();

  async function make() {
    setBusy(true);
    setSaid(undefined);
    const start = performance.now();
    let isMade = false;
    try {
      const passkey = await makePasskey(kind);
      isMade = true;
      await note(`Passkey made in ${seconds(performance.now() - start)}. ${passkeyText(passkey)}`, (kept) => ({
        ...kept,
        passkeys: [...kept.passkeys, passkey],
      }));
      setSaid(
        passkey.prf === 'not offered' || passkey.prf === 'not mentioned'
          ? {
              kind: 'warning',
              text: 'The passkey was made, and the browser does not say that it gives a secret. Try step 2 all the same.',
            }
          : { kind: 'success', text: 'The passkey was made. Go on with step 2.' },
      );
    } catch (error) {
      const { said: name, message } = promptProblem(error);
      setSaid({
        kind: 'error',
        text: isMade
          ? `The passkey was made, and the browser refused to keep the trial’s own part of it (${name}). Delete the passkey as step 6 says.`
          : message,
      });
      const after = seconds(performance.now() - start);
      await note(
        `Making a passkey (${kind}) did not work after ${after}${isMade ? ', in the page’s store' : ''}. ${name}`,
      ).catch(() => undefined);
    } finally {
      setBusy(false);
    }
  }

  return (
    <Step title="1. Make a passkey">
      <ChoiceField
        label="Where the passkey lives"
        options={passkeyKinds}
        value={kind}
        onChange={(id) => setKind(id as PasskeyKind)}
      />
      <Button variant={passkeys.length === 0 ? 'primary' : 'secondary'} isDisabled={busy} onClick={() => void make()}>
        {busy ? 'Waiting for the prompt…' : passkeys.length === 0 ? 'Make the passkey' : 'Make another passkey'}
      </Button>
      <Outcome said={said} />
    </Step>
  );
}

function Unlock({ trial, note }: { trial: Trial; note: Note }) {
  const [restarted, setRestarted] = useState(false);
  return (
    <>
      <Step title="2. Lock a sentence, and unlock it">
        {trial.passkeys.length === 0 ? (
          <p>Make a passkey first.</p>
        ) : (
          <>
            <p>Lock a sentence, then unlock it once with the connection on.</p>
            <CheckboxField
              label="I restarted the device since the last unlock"
              isSelected={restarted}
              onChange={setRestarted}
            />
            <ul className={styles.passkeys}>
              {trial.passkeys.map((passkey, index) => (
                <li key={passkey.id.join()}>
                  <OnePasskey
                    passkey={passkey}
                    number={index + 1}
                    signingKey={trial.signingKey}
                    restarted={restarted}
                    onUnlocked={() => setRestarted(false)}
                    note={note}
                  />
                </li>
              ))}
            </ul>
          </>
        )}
      </Step>
      <Step title="3. Now with no connection">
        <ol>
          <li>Switch on airplane mode. If the server runs on this computer, stop it too.</li>
          <li>Close this page, or the app, completely.</li>
          <li>Open it again and press Unlock.</li>
        </ol>
      </Step>
    </>
  );
}

function OnePasskey({
  passkey,
  number,
  signingKey,
  restarted,
  onUnlocked,
  note,
}: {
  passkey: TrialPasskey;
  number: number;
  signingKey: CryptoKeyPair;
  restarted: boolean;
  onUnlocked: () => void;
  note: Note;
}) {
  const [sentence, setSentence] = useState('');
  const [shown, setShown] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<Said>();
  const name = `Passkey ${number}: ${kindLabel(passkey.kind)}`;

  /**
   * The prompt first, before anything is waited for: a browser may show it only for a press that just happened. For the same reason
   * the three buttons that ask for a passkey take the browser's own `onClick`, not React Aria's `onPress`, which can come before it.
   */
  async function withSecret(what: string, then: (secret: Uint8Array<ArrayBuffer>, prompt: string) => Promise<void>) {
    setBusy(true);
    setSaid(undefined);
    setShown(undefined);
    const start = performance.now();
    try {
      const secret = await askPasskey(passkey);
      const prompt = seconds(performance.now() - start);
      if (secret) await then(secret, prompt);
      else {
        setSaid({
          kind: 'error',
          text: 'The passkey answered, and gave no secret. It can’t unlock saved work on this device.',
        });
        await note(
          `${name}: ${what} FAILED: the passkey answered in ${prompt} and gave no secret${await surroundings()}`,
        );
      }
    } catch (error) {
      const { said: problem, message } = promptProblem(error);
      const after = seconds(performance.now() - start);
      setSaid({ kind: 'error', text: message });
      await note(`${name}: ${what} FAILED after ${after}: ${problem}${await surroundings()}`).catch(() => undefined);
    } finally {
      setBusy(false);
    }
  }

  /** Asked after the prompt, so that it can't delay it. */
  async function surroundings() {
    const reached = (await askServer(3_000)).state !== 'unreachable';
    return `; ${reached ? 'the server answers' : 'the server can’t be reached'}; the browser is ${navigator.onLine ? 'online' : 'offline'}`;
  }

  const lock = () =>
    withSecret('locking', async (secret, prompt) => {
      const sealed = await seal(secret, passkey.id, sentence);
      await note(`${name}: a sentence was locked; the prompt took ${prompt}`, (kept) => ({
        ...kept,
        passkeys: kept.passkeys.map((p) => (p.id.join() === passkey.id.join() ? { ...p, sentence: sealed } : p)),
      }));
      setSentence('');
      setSaid({ kind: 'success', text: 'Locked. The sentence is kept only in its sealed form. Press Unlock.' });
    });

  const unlock = () =>
    withSecret('unlock', async (secret, prompt) => {
      if (!passkey.sentence) return;
      const start = performance.now();
      const text = await open(secret, passkey.id, passkey.sentence);
      const opened = `${(performance.now() - start).toFixed(0)} ms`;
      const signs = await signingKeyWorks(signingKey);
      if (text === undefined) {
        setSaid({ kind: 'error', text: 'The passkey gave another secret than before, and the sentence did not open.' });
      } else {
        setShown(text);
        setSaid({ kind: 'success', text: `Unlocked. The prompt took ${prompt}.` });
      }
      await note(
        [
          `${name}: unlock ${text === undefined ? 'FAILED: another secret than before' : 'WORKED'}; the prompt took ${prompt}, the rest ${opened}`,
          `the signing key ${signs ? 'was kept and works' : 'does NOT work'}`,
          restarted ? 'the device was restarted before this' : 'no restart before this',
        ].join('; ') + (await surroundings()),
      );
      onUnlocked();
    });

  return (
    <div className={styles.passkey} role="group" aria-label={name}>
      <p className={styles.passkeyName}>{name}</p>
      {passkey.sentence ? (
        <Button variant="primary" isDisabled={busy} onClick={() => void unlock()}>
          {busy ? 'Waiting for the prompt…' : 'Unlock'}
        </Button>
      ) : (
        <>
          <TextField label="A sentence, nothing real" value={sentence} onChange={setSentence} />
          <Button variant="primary" isDisabled={busy || !sentence.trim()} onClick={() => void lock()}>
            {busy ? 'Waiting for the prompt…' : 'Lock it'}
          </Button>
        </>
      )}
      {shown !== undefined && (
        <dl className={styles.facts}>
          <div>
            <dt>Your sentence</dt>
            <Dd>{shown}</Dd>
          </div>
        </dl>
      )}
      <Outcome said={said} />
    </div>
  );
}

/**
 * Whether opening the app counts as the user's activity (spec, D32's note): the idle lock's time as the server gives it before and
 * after the page is opened by a press. Once without the app's worker, to compare with, and once with it.
 */
function IdleClock({
  step,
  before,
  onRead,
  byWorker,
  note,
}: {
  step: 1 | 4;
  before: string | undefined;
  onRead: () => void;
  byWorker: boolean | undefined;
  note: (text: string) => unknown;
}) {
  const [said, setSaid] = useState<Said>();
  // Never counted as activity itself (GET /api/v1/auth/session). Asked again when the person comes back to this tab: what they did in
  // another one moved the clock too, and the comparison starts from the newest reading.
  const status = useQuery({
    queryKey: ['offline-trial', 'idle-clock'],
    queryFn: async () => {
      try {
        return await unwrap(() => api.GET('/api/v1/auth/session'));
      } catch (error) {
        if (error instanceof ApiProblem && error.status === 401) return null;
        throw error;
      }
    },
    retry: false,
    staleTime: Infinity,
    refetchOnWindowFocus: 'always',
  });
  const now = status.data?.nowUtc;
  const lockAt = status.data?.state === 'active' ? status.data.lockAtUtc : undefined;

  const compared = useRef(false);
  useEffect(() => {
    if (!before || !now || !lockAt || byWorker === undefined || compared.current) return;
    compared.current = true;
    // Past already: the session was locked by then, and opening it again with the password is what moved the clock.
    const wasLocked = utcInstant(before) <= utcInstant(now);
    const moved = utcInstant(lockAt) - utcInstant(before);
    const text = wasLocked
      ? 'The session had locked before the page was opened again, so this says nothing. Press it once more'
      : `Opening the page ${byWorker ? 'with' : 'without'} the app’s worker ` +
        (moved > 0 ? `counted as activity (the lock moved ${seconds(moved)})` : 'did NOT count as activity');
    setSaid({ kind: moved > 0 && !wasLocked ? 'success' : 'warning', text: `${text}.` });
    if (!wasLocked) void note(text);
    onRead();
  }, [before, now, lockAt, byWorker, note, onRead]);

  // Before the set-up there is one thing to do first, and it is to sign in, in the step below.
  if (step === 1 && !lockAt) return null;

  return (
    <Step title={step === 1 ? 'Before you set up: the idle clock' : '4. The idle clock'}>
      <p>
        Finds out whether opening the app still counts as using it, for the lock after a time without use.{' '}
        {step === 1 && 'Once now, to compare with later. It can be skipped.'}
      </p>
      {lockAt ? (
        // A full page load on purpose, by the person's own press: that is what is measured.
        <a className="standaloneLink" href={`${trialPath}?idle=${encodeURIComponent(lockAt)}`}>
          Open this page again
        </a>
      ) : status.isPending ? (
        <p>Asking the server…</p>
      ) : (
        <p>
          <Link className="standaloneLink" to="/sign-in" search={{ returnTo: trialPath }}>
            Sign in
          </Link>{' '}
          to try this.
        </p>
      )}
      <Outcome said={said} />
    </Step>
  );
}

function Results({ title, text }: { title: string; text: string }) {
  const [said, setSaid] = useState<Said>();
  async function copy() {
    try {
      await navigator.clipboard.writeText(text);
      setSaid({ kind: 'success', text: 'Copied. Paste them into your answer.' });
    } catch {
      setSaid({ kind: 'warning', text: 'The browser did not copy. Select the text in the box and copy it.' });
    }
  }
  return (
    <Step title={title}>
      <TextField label="Everything this page saw" value={text} isReadOnly multiline rows={12} mono />
      <Button onPress={() => void copy()}>Copy the results</Button>
      <Outcome said={said} />
    </Step>
  );
}

function Remove({ onRemoved }: { onRemoved: () => void }) {
  const [asking, setAsking] = useState(false);
  const [said, setSaid] = useState<Said>();
  async function remove() {
    setAsking(false);
    try {
      await dropApp();
      await removeTrial();
      onRemoved();
    } catch (error) {
      setSaid({ kind: 'error', text: `Not everything could be removed. ${promptProblem(error).said}` });
    }
  }
  return (
    <Step title="6. When you are done">
      <p>
        Takes the app’s files, the sentence and the results off this device. A page can’t delete a passkey, so do that
        yourself:
      </p>
      <ul>
        <li>Windows: Settings, Accounts, Passkeys, then the one named for this address.</li>
        <li>iPhone: the Passwords app, Passkeys, then the one named Offline trial.</li>
        <li>A USB security key: its maker’s own app.</li>
      </ul>
      <Button variant="danger" onPress={() => setAsking(true)}>
        Remove the trial from this device
      </Button>
      <Outcome said={said} />
      <ConfirmDialog
        isOpen={asking}
        title="Remove the trial from this device?"
        confirmLabel="Remove it"
        onConfirm={() => void remove()}
        onCancel={() => setAsking(false)}
      >
        <p>The results go too. Copy them first if you still need them.</p>
      </ConfirmDialog>
    </Step>
  );
}
