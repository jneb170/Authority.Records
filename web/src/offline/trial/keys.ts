// The trial's cryptography, all of it the browser's own (Web Crypto; roadmap 3.10, D11). A passkey's PRF extension hands the page 32
// secret bytes after a fingerprint, a face or a PIN; from them comes the key that seals the tester's sentence. The bytes and the
// key are never stored, shown, logged or sent: they are made again at each unlock.

const label = new TextEncoder().encode('authority-records/offline-trial/sentence/v1');

/** The sentence as the device keeps it. */
export interface Sealed {
  iv: Uint8Array<ArrayBuffer>;
  text: ArrayBuffer;
}

/**
 * The key for one passkey's sentence: HKDF-SHA-256 over the passkey's secret, bound to the passkey by its id. AES-256-GCM, and
 * not exportable. The secret is overwritten once the browser has taken it.
 */
async function sentenceKey(secret: Uint8Array<ArrayBuffer>, passkeyId: Uint8Array<ArrayBuffer>): Promise<CryptoKey> {
  try {
    if (secret.byteLength !== 32) throw new Error(`The passkey gave ${secret.byteLength} bytes, not 32.`);
    const material = await crypto.subtle.importKey('raw', secret, 'HKDF', false, ['deriveKey']);
    return await crypto.subtle.deriveKey(
      { name: 'HKDF', hash: 'SHA-256', salt: passkeyId, info: label },
      material,
      { name: 'AES-GCM', length: 256 },
      false,
      ['encrypt', 'decrypt'],
    );
  } finally {
    secret.fill(0);
  }
}

export async function seal(
  secret: Uint8Array<ArrayBuffer>,
  passkeyId: Uint8Array<ArrayBuffer>,
  sentence: string,
): Promise<Sealed> {
  const key = await sentenceKey(secret, passkeyId);
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const text = await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv, additionalData: passkeyId },
    key,
    new TextEncoder().encode(sentence),
  );
  return { iv, text };
}

/** The sentence, or undefined where this secret does not open it. */
export async function open(
  secret: Uint8Array<ArrayBuffer>,
  passkeyId: Uint8Array<ArrayBuffer>,
  sealed: Sealed,
): Promise<string | undefined> {
  const key = await sentenceKey(secret, passkeyId);
  try {
    const text = await crypto.subtle.decrypt(
      { name: 'AES-GCM', iv: sealed.iv, additionalData: passkeyId },
      key,
      sealed.text,
    );
    return new TextDecoder().decode(text);
  } catch {
    // The browser's one answer to a wrong key and to changed bytes.
    return undefined;
  }
}

const signing = { name: 'ECDSA', namedCurve: 'P-256' } as const;

/** The key a registered device would sign with (D6): the page may use it and can't read it. */
export async function makeSigningKey(): Promise<CryptoKeyPair> {
  return crypto.subtle.generateKey(signing, false, ['sign', 'verify']);
}

/** Whether a signing key that was kept still signs, and still can't be read by the page. */
export async function signingKeyWorks(pair: CryptoKeyPair): Promise<boolean> {
  try {
    const message = crypto.getRandomValues(new Uint8Array(32));
    const algorithm = { name: 'ECDSA', hash: 'SHA-256' };
    const signature = await crypto.subtle.sign(algorithm, pair.privateKey, message);
    const holds = await crypto.subtle.verify(algorithm, pair.publicKey, signature, message);
    const readable = await crypto.subtle.exportKey('pkcs8', pair.privateKey).then(
      () => true,
      () => false,
    );
    return holds && !readable;
  } catch {
    return false;
  }
}
