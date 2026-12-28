// The trial's passkey: made on this page, known to no server, and able to sign nobody in (roadmap 3.10, D8, D9 and D33).
//
// The browser's answer to either request holds the passkey's secret (the PRF result), and its ready-made JSON (`toJSON()`) carries
// it along. So neither function returns that answer, or anything made from the whole of it: only the fields named here.

/** Where a passkey may live, as the tester chooses it. */
export type PasskeyKind = 'device' | 'usb' | 'phone';

export const passkeyKinds: readonly { id: PasskeyKind; label: string; description: string }[] = [
  {
    id: 'device',
    label: 'This device',
    description: 'Windows Hello, Face ID or Touch ID: a fingerprint, a face or a PIN.',
  },
  { id: 'usb', label: 'A USB security key', description: 'Plug it in first.' },
  {
    id: 'phone',
    label: 'A phone or tablet, by QR code',
    description: 'Not expected to unlock with no connection. The trial notes what the browser says of it.',
  },
];

export const kindLabel = (kind: PasskeyKind) => passkeyKinds.find((k) => k.id === kind)?.label ?? kind;

/** A passkey as the trial keeps it: no secret, and nothing that opens anything by itself. */
export interface MadePasskey {
  id: Uint8Array<ArrayBuffer>;
  kind: PasskeyKind;
  /** The salt the PRF extension is asked with. Not a secret. */
  salt: Uint8Array<ArrayBuffer>;
  /** What the browser reports (D8's rule will be written against it): `platform` or `cross-platform`, and the ways to reach it. */
  attachment: string | null;
  transports: string[];
  /** The signature algorithm chosen: ES256 or RS256. */
  algorithm: string;
  /** What the browser said of the PRF extension when the passkey was made. */
  prf: 'secret given at once' | 'secret promised' | 'not offered' | 'not mentioned';
}

const algorithms: Record<number, string> = { [-7]: 'ES256', [-257]: 'RS256' };
const random = (bytes: number) => crypto.getRandomValues(new Uint8Array(bytes));

/** How long a prompt may stay open. A browser may shorten it. */
const promptMs = 5 * 60_000;

/** What the browser is asked for, by the place the passkey should live. */
const places: Record<PasskeyKind, { authenticatorAttachment: AuthenticatorAttachment; hint: string }> = {
  device: { authenticatorAttachment: 'platform', hint: 'client-device' },
  usb: { authenticatorAttachment: 'cross-platform', hint: 'security-key' },
  phone: { authenticatorAttachment: 'cross-platform', hint: 'hybrid' },
};

/** `hints` (WebAuthn level 3) is not in TypeScript's own types yet; a browser that doesn't know it ignores it. */
type Hinted<T> = T & { hints: string[] };

export async function makePasskey(kind: PasskeyKind): Promise<MadePasskey> {
  const salt = random(32);
  // The challenge is random and used once: no server checks this passkey.
  const publicKey: Hinted<PublicKeyCredentialCreationOptions> = {
    challenge: random(32),
    rp: { name: 'Authority Records offline trial' },
    user: { id: random(32), name: 'Offline trial', displayName: `Offline trial (${kindLabel(kind)})` },
    pubKeyCredParams: [
      { type: 'public-key', alg: -7 },
      { type: 'public-key', alg: -257 },
    ],
    authenticatorSelection: {
      authenticatorAttachment: places[kind].authenticatorAttachment,
      residentKey: 'required',
      requireResidentKey: true,
      userVerification: 'required',
    },
    hints: [places[kind].hint],
    attestation: 'none',
    timeout: promptMs,
    extensions: { prf: { eval: { first: salt } } },
  };
  const credential = (await navigator.credentials.create({ publicKey })) as PublicKeyCredential | null;
  if (!credential) throw new Error('The browser gave no passkey.');

  const response = credential.response as AuthenticatorAttestationResponse;
  const prf = credential.getClientExtensionResults().prf;
  const secret = prf?.results?.first;
  if (secret) bytesOf(secret).fill(0);
  const algorithm = response.getPublicKeyAlgorithm();
  return {
    id: new Uint8Array(credential.rawId),
    kind,
    salt,
    attachment: credential.authenticatorAttachment,
    transports: response.getTransports(),
    algorithm: algorithms[algorithm] ?? String(algorithm),
    prf: secret
      ? 'secret given at once'
      : prf?.enabled === true
        ? 'secret promised'
        : prf?.enabled === false
          ? 'not offered'
          : 'not mentioned',
  };
}

/** Asks for the fingerprint, the face or the PIN, and returns the passkey's secret, or undefined where it gives none. */
export async function askPasskey({
  id,
  salt,
  kind,
  transports,
}: Pick<MadePasskey, 'id' | 'salt' | 'kind' | 'transports'>): Promise<Uint8Array<ArrayBuffer> | undefined> {
  const publicKey: Hinted<PublicKeyCredentialRequestOptions> = {
    challenge: random(32),
    allowCredentials: [{ type: 'public-key', id, transports: transports as AuthenticatorTransport[] }],
    userVerification: 'required',
    hints: [places[kind].hint],
    timeout: promptMs,
    extensions: { prf: { eval: { first: salt } } },
  };
  const credential = (await navigator.credentials.get({ publicKey })) as PublicKeyCredential | null;
  const secret = credential?.getClientExtensionResults().prf?.results?.first;
  return secret && bytesOf(secret);
}

const bytesOf = (source: BufferSource): Uint8Array<ArrayBuffer> =>
  source instanceof ArrayBuffer
    ? new Uint8Array(source)
    : new Uint8Array(source.buffer as ArrayBuffer, source.byteOffset, source.byteLength);

/**
 * What to say of a prompt that did not complete. A browser answers a wrong finger, a cancel and a timeout alike
 * (`NotAllowedError`), so the page can't say which it was.
 */
export function promptProblem(error: unknown): { said: string; message: string } {
  const known = error instanceof Error || error instanceof DOMException;
  const name = known ? error.name : 'unknown';
  const said = known && error.message ? `${name}: ${error.message}` : name;
  switch (name) {
    case 'NotAllowedError':
      return {
        said,
        message:
          'The prompt did not complete. It was closed, it timed out, or the device has no such passkey: the browser does not say which.',
      };
    case 'SecurityError':
      return {
        said,
        message:
          'The browser refuses passkeys at this address. On your own computer, open http://localhost:8080 instead of 127.0.0.1.',
      };
    case 'NotSupportedError':
    case 'ConstraintError':
      return { said, message: 'This device or key can’t make the kind of passkey the trial needs.' };
    default:
      return { said, message: 'The browser could not do this.' };
  }
}
