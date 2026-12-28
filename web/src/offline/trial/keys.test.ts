// The trial's cryptography, with a passkey's 32 bytes made up here (roadmap 3.10, D11).
import { makeSigningKey, open, seal, signingKeyWorks } from './keys';

const secretOf = (first: number) => Uint8Array.from({ length: 32 }, (_, i) => first + i);
const passkey = Uint8Array.from([1, 2, 3, 4]);
const sentence = 'The quick brown fox.';

describe('the sealed sentence', () => {
  it('opens with the same passkey’s secret, and is not in the sealed form', async () => {
    const sealed = await seal(secretOf(1), passkey, sentence);
    expect(new TextDecoder().decode(sealed.text)).not.toContain('quick');
    expect(await open(secretOf(1), passkey, sealed)).toBe(sentence);
  });

  it('is sealed anew each time', async () => {
    const [one, two] = [await seal(secretOf(1), passkey, sentence), await seal(secretOf(1), passkey, sentence)];
    expect(new Uint8Array(one.text)).not.toEqual(new Uint8Array(two.text));
    expect(one.iv).not.toEqual(two.iv);
  });

  it.each([
    ['another secret', secretOf(2), passkey],
    ['another passkey', secretOf(1), Uint8Array.from([1, 2, 3, 5])],
  ])('does not open with %s', async (_, secret, id) => {
    expect(await open(secret, id, await seal(secretOf(1), passkey, sentence))).toBeUndefined();
  });

  it('does not open when a byte of it was changed', async () => {
    const sealed = await seal(secretOf(1), passkey, sentence);
    const bytes = new Uint8Array(sealed.text);
    bytes[0] = (bytes[0] ?? 0) ^ 1;
    expect(await open(secretOf(1), passkey, sealed)).toBeUndefined();
  });

  it('leaves nothing of the secret in the page’s own copy', async () => {
    const sealing = secretOf(1);
    const sealed = await seal(sealing, passkey, sentence);
    const opening = secretOf(1);
    await open(opening, passkey, sealed);
    expect([...sealing, ...opening].every((byte) => byte === 0)).toBe(true);
  });

  it('takes nothing shorter for a secret', async () => {
    const short = Uint8Array.from([1, 2, 3]);
    await expect(seal(short, passkey, sentence)).rejects.toThrow('3 bytes, not 32');
  });
});

describe('the signing key', () => {
  it('signs, and can’t be read by the page', async () => {
    const pair = await makeSigningKey();
    expect(pair.privateKey.extractable).toBe(false);
    expect(await signingKeyWorks(pair)).toBe(true);
  });

  it('counts as not working where the page could read it, or its two halves don’t belong together', async () => {
    const readable = await crypto.subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']);
    expect(await signingKeyWorks(readable)).toBe(false);
    const [one, two] = [await makeSigningKey(), await makeSigningKey()];
    expect(await signingKeyWorks({ privateKey: one.privateKey, publicKey: two.publicKey })).toBe(false);
  });
});
