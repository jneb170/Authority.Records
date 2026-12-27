// What the trial keeps on the device, in one IndexedDB database of its own (roadmap 3.10, PR 4). It holds no record and names no
// person: the passkeys' ids and salts, the tester's sentence sealed, a signing key the page can't read, and what happened. The real
// store of offline mode is PR 6's; nothing of this one stays.
import type { MadePasskey } from './passkey';
import type { Sealed } from './keys';

export interface TrialPasskey extends MadePasskey {
  sentence?: Sealed;
}

/** One line of the results: when, and what the page saw. */
export interface TrialEvent {
  at: number;
  text: string;
}

export interface Trial {
  /** When an administrator who is no demo visitor set it up. The page asked the session then, and keeps nothing else of it. */
  setUpAt: number;
  signingKey: CryptoKeyPair;
  passkeys: TrialPasskey[];
  events: TrialEvent[];
}

export const trialDatabase = 'ar-offline-trial';
const table = 'trial';
const only = 'this-device';

/** The most lines kept: a page opened again and again does not fill the results. */
export const mostEvents = 200;

/**
 * Opens the database. Without `create`, only one that is there: opening a database makes it, so the making is taken back, and
 * somebody who only looks at the page leaves nothing on the device.
 */
function openDatabase(create: boolean): Promise<IDBDatabase | undefined> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open(trialDatabase, 1);
    let taken = false;
    request.onupgradeneeded = () => {
      if (create) request.result.createObjectStore(table);
      else {
        taken = true;
        request.transaction?.abort();
      }
    };
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => {
      if (taken) resolve(undefined);
      else reject(request.error ?? new Error('The browser could not open its store.'));
    };
  });
}

const settled = (transaction: IDBTransaction) =>
  new Promise<void>((resolve, reject) => {
    transaction.oncomplete = () => resolve();
    transaction.onabort = () => reject(transaction.error ?? new Error('The browser did not keep it.'));
  });

/** What is kept, or undefined on a device where the trial is not set up. */
export async function readTrial(): Promise<Trial | undefined> {
  const database = await openDatabase(false);
  if (!database) return undefined;
  try {
    const transaction = database.transaction(table, 'readonly');
    const request = transaction.objectStore(table).get(only) as IDBRequest<Trial | undefined>;
    await settled(transaction);
    return request.result;
  } finally {
    database.close();
  }
}

export async function startTrial(trial: Trial): Promise<void> {
  const database = await openDatabase(true);
  if (!database) throw new Error('The browser could not open its store.');
  try {
    const transaction = database.transaction(table, 'readwrite');
    transaction.objectStore(table).put(trial, only);
    await settled(transaction);
  } finally {
    database.close();
  }
}

/** Changes what is kept, read and written in one transaction, so two tabs lose nothing of each other's. */
export async function changeTrial(change: (trial: Trial) => Trial): Promise<Trial | undefined> {
  const database = await openDatabase(false);
  if (!database) return undefined;
  try {
    const transaction = database.transaction(table, 'readwrite');
    const store = transaction.objectStore(table);
    let changed: Trial | undefined;
    const request = store.get(only) as IDBRequest<Trial | undefined>;
    request.onsuccess = () => {
      if (!request.result) return;
      changed = change(request.result);
      changed = { ...changed, events: changed.events.slice(-mostEvents) };
      store.put(changed, only);
    };
    await settled(transaction);
    return changed;
  } finally {
    database.close();
  }
}

export function removeTrial(): Promise<void> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.deleteDatabase(trialDatabase);
    request.onsuccess = () => resolve();
    request.onerror = () => reject(request.error ?? new Error('The browser could not delete its store.'));
  });
}
