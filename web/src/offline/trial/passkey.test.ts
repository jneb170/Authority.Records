// What the trial asks of the browser for a passkey, and what it lets out of the answer (roadmap 3.10, D33): the secret, once, to the
// caller that unlocks with it, and never the browser's ready-made copy of the whole answer, which holds the secret.
import { askPasskey, makePasskey, promptProblem } from './passkey';

const secret = () => Uint8Array.from({ length: 32 }, (_, i) => 100 + i);
const toJSON = vi.fn();

function browserHas(prf: object | undefined) {
  const credential = {
    rawId: Uint8Array.from([9, 8, 7]).buffer,
    authenticatorAttachment: 'platform',
    getClientExtensionResults: () => ({ prf }),
    response: { getTransports: () => ['internal'], getPublicKeyAlgorithm: () => -7 },
    toJSON,
  };
  const create = vi
    .fn<(options: { publicKey: PublicKeyCredentialCreationOptions }) => Promise<unknown>>()
    .mockResolvedValue(credential);
  const get = vi
    .fn<(options: { publicKey: PublicKeyCredentialRequestOptions }) => Promise<unknown>>()
    .mockResolvedValue(credential);
  vi.stubGlobal('navigator', { credentials: { create, get } });
  return { create, get };
}

afterEach(() => {
  expect(toJSON).not.toHaveBeenCalled();
  vi.unstubAllGlobals();
});

it('asks for a passkey that checks the person, on this device, and gives a secret', async () => {
  const { create } = browserHas({ enabled: true });
  const made = await makePasskey('device');

  const asked = create.mock.calls[0]?.[0].publicKey;
  expect(asked?.authenticatorSelection).toMatchObject({
    authenticatorAttachment: 'platform',
    residentKey: 'required',
    userVerification: 'required',
  });
  expect(asked?.attestation).toBe('none');
  // Named by the page's own address: `rp.id` is left to the browser, so localhost and the live site need no setting.
  expect(asked?.rp.id).toBeUndefined();
  expect(made).toMatchObject({
    kind: 'device',
    attachment: 'platform',
    transports: ['internal'],
    prf: 'secret promised',
  });
});

it('keeps nothing of a secret given while the passkey is made', async () => {
  const given = secret();
  browserHas({ enabled: true, results: { first: given.buffer } });
  const made = await makePasskey('usb');

  expect(made.prf).toBe('secret given at once');
  expect(Object.keys(made).sort()).toEqual(['algorithm', 'attachment', 'id', 'kind', 'prf', 'salt', 'transports']);
  expect([...given].every((byte) => byte === 0)).toBe(true);
});

it.each([
  [{ enabled: false }, 'not offered'],
  [undefined, 'not mentioned'],
])('says what the browser told of the secret: %o', async (prf, said) => {
  browserHas(prf);
  expect((await makePasskey('phone')).prf).toBe(said);
});

it('gives the caller the secret and nothing else, asked for by the same passkey and salt', async () => {
  browserHas({ enabled: true });
  const made = await makePasskey('device');
  const { get } = browserHas({ results: { first: secret().buffer } });

  expect(await askPasskey(made)).toEqual(secret());
  const asked = get.mock.calls[0]?.[0].publicKey;
  expect(asked?.allowCredentials).toEqual([{ type: 'public-key', id: made.id, transports: ['internal'] }]);
  expect(asked?.userVerification).toBe('required');
  expect(asked?.extensions?.prf?.eval?.first).toBe(made.salt);
});

it('gives nothing where the passkey answers with no secret', async () => {
  browserHas({ enabled: true });
  const made = await makePasskey('device');
  browserHas(undefined);
  expect(await askPasskey(made)).toBeUndefined();
});

it('does not claim to know why a prompt did not complete', () => {
  const { message, said } = promptProblem(
    new DOMException('The operation either timed out or was not allowed.', 'NotAllowedError'),
  );
  expect(said).toContain('NotAllowedError');
  expect(message).toContain('does not say which');
});
