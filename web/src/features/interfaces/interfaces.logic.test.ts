// The interface screens' rules without a screen: the words, the set-up steps, the agreement's form and the URL.
import { QueryClient, QueryObserver } from '@tanstack/react-query';
import { agreementRequest, agreementSchema, agreementValues, hasAgreement } from './agreementForm';
import { connectionChanged, interfaceKeys, type Connection } from './api';
import { cameras, directionText, kindOrder, needsAPerson, otherSystem, reviewIsComing, systemKinds } from './labels';
import type { ConnectionKey } from './connectionKeys';
import { interfacesSearch } from './listSearch';
import { mappingLine, setUpSteps } from './steps';
import {
  aCadConnection,
  aConnection,
  aKey,
  cadHttps,
  countyJail,
  loopback,
  mapping,
  noAgreement,
  signed,
  traffic,
} from './testConnection';

const dateOf = (utc: string) => utc.slice(0, 10);

describe('the words', () => {
  it('names both ends of every direction', () => {
    expect(directionText('Inbound', 'County CAD')).toBe('from County CAD into Authority Records');
    expect(directionText('Outbound', 'County CAD')).toBe('from Authority Records to County CAD');
    expect(directionText('Both', 'County CAD')).toBe('between County CAD and Authority Records');
    expect(directionText('Asks', 'the State switch')).toBe('questions from Authority Records to the State switch, one person at a time');
  });

  it('calls the other system by its agreement’s party, else by the connection’s name', () => {
    expect(otherSystem(aCadConnection({ agreement: signed }))).toBe('Collin County dispatch');
    expect(otherSystem(aCadConnection())).toBe('County dispatch');
  });

  it('puts practice last in the catalog, and body cameras are not a kind the engine has', () => {
    expect(kindOrder[0]).toBe('Dispatch');
    expect(kindOrder.at(-1)).toBe('TestBench');
    expect(Object.values(systemKinds).map((k) => k.title)).not.toContain(cameras.title);
  });

  it('says what needs a person, in counts, and nothing when nothing does', () => {
    expect(needsAPerson(undefined, false, 'Live')).toEqual([]);
    expect(needsAPerson(traffic({ waiting: 4 }), false, 'Live')).toEqual([]);
    expect(needsAPerson(traffic({ failed: 1, held: 2, codesToAnswer: 1200 }), true, 'Live')).toEqual([
      'Agreement review overdue',
      '1 message failed',
      '2 messages held',
      '1,200 codes to answer',
    ]);
    expect(needsAPerson(traffic({ keyEndsUtc: '2020-01-01T00:00:00' }), false, 'Live')).toEqual([
      'Its key has stopped',
    ]);
    expect(needsAPerson(traffic({ keyEndsUtc: '2120-01-01T00:00:00' }), false, 'Live')).toEqual(['Its key stops soon']);
    expect(needsAPerson(traffic({ secretEndsUtc: '2020-01-01T00:00:00' }), false, 'Live')).toEqual([
      'Its signing secret has expired',
    ]);
    expect(needsAPerson(traffic({ secretEndsUtc: '2120-01-01T00:00:00' }), false, 'Live')).toEqual([
      'Its signing secret expires soon',
    ]);
    // A retired connection's messages are never applied: only its codes can still be answered.
    expect(needsAPerson(traffic({ failed: 1, held: 2, codesToAnswer: 1 }), false, 'Retired')).toEqual([
      '1 code to answer',
    ]);
  });

  it('says a review is coming from 60 days before it to the day itself', () => {
    const due = (reviewDue: string | null) => reviewIsComing({ ...signed, reviewDue }, '2026-11-01');
    expect(due('2026-12-31')).toBe(true);
    expect(due('2027-01-01')).toBe(false);
    expect(due('2026-11-01')).toBe(true);
    expect(due('2026-10-31')).toBe(false);
    expect(due(null)).toBe(false);
  });
});

describe('the set-up steps', () => {
  const keys = (...args: Parameters<typeof setUpSteps>) => setUpSteps(...args).map((s) => [s.key, s.isDone]);

  it('leaves out what a connector has no use for', () => {
    const noKeys = aConnection({ connector: { ...loopback, takesKeys: false } });
    expect(keys(noKeys, undefined, traffic(), undefined, undefined, undefined, dateOf)).toEqual([
      ['name', true],
      ['test', false],
      ['live', false],
    ]);
  });

  it('asks for the key the connection needs now: a test one until it is on, then a live one', () => {
    const step = (status: Connection['status'], ...held: ConnectionKey[]) =>
      setUpSteps(
        aConnection({ status }),
        undefined,
        traffic(),
        { takesKeys: true, canMake: [], keys: held },
        undefined,
        undefined,
        dateOf,
      ).find((s) => s.key === 'key');
    const live = aKey({ mode: 'Live', lastFour: '77aa', state: 'WaitingForConnection' });

    expect(step('Setup')).toMatchObject({ isDone: false });
    expect(step('Setup', aKey({ state: 'WaitingForConnection' }))).toMatchObject({ isDone: true });
    expect(step('Test', aKey(), live)).toMatchObject({
      isDone: true,
      details: ['Test key ending 9f3a, good until Dec 1, 2027', 'Live key ending 77aa, good until Dec 1, 2027'],
    });
    // A live key alone lets no test message in, and a test key no live one; a stopped key is none.
    expect(step('Test', live)).toMatchObject({ isDone: false });
    expect(step('Live', aKey({ state: 'TestingIsOver' }))).toMatchObject({
      isDone: false,
      details: ['No live key: nothing they send is let in'],
    });
    expect(step('Paused', { ...live, state: 'Working' })).toMatchObject({ isDone: true });
    expect(step('Live', { ...live, state: 'WorkingUntilReplaced' })).toMatchObject({ isDone: false });
    // Not read yet: neither done nor to do.
    expect(
      setUpSteps(aConnection(), undefined, traffic(), undefined, undefined, undefined, dateOf).find(
        (s) => s.key === 'key',
      ),
    ).toMatchObject({
      isUnknown: true,
    });
  });

  it('makes a key optional where we call the other system, until it has one', () => {
    const step = (...held: ConnectionKey[]) =>
      setUpSteps(
        aConnection({ connector: countyJail, status: 'Live' }),
        undefined,
        traffic(),
        { takesKeys: true, canMake: ['Live'], keys: held },
        undefined,
        undefined,
        dateOf,
      ).find((s) => s.key === 'key');
    expect(step()).toMatchObject({
      isDone: false,
      isOptional: true,
      details: ['Only so that they can send back: booking number and custody status. Nothing you send waits for it.'],
    });
    expect(step(aKey({ mode: 'Live', state: 'Working' }))).toMatchObject({ isDone: true });
    expect(
      setUpSteps(
        aCadConnection({ connector: cadHttps }),
        undefined,
        traffic(),
        { takesKeys: true, canMake: [], keys: [] },
        undefined,
        undefined,
        dateOf,
      ).find((s) => s.key === 'key'),
    ).toMatchObject({ isOptional: false });
  });

  it('says why no key can be made where the server allows no real traffic', () => {
    const connection = aCadConnection({ connector: { ...cadHttps, canGoLive: false } });
    const none = { takesKeys: true, canMake: [], keys: [] };
    const step = setUpSteps(connection, undefined, traffic(), none, undefined, undefined, dateOf).find(
      (s) => s.key === 'key',
    );
    expect(step).toMatchObject({ isDone: false });
    expect(step?.details.join()).toMatch(/allows no real traffic/);
  });

  it('says what each step still needs, and never calls a step done before it is known', () => {
    const steps = setUpSteps(aCadConnection(), undefined, undefined, undefined, undefined, undefined, dateOf);
    expect(steps.map((s) => [s.key, s.isDone])).toEqual([
      ['name', true],
      ['agreement', false],
      ['fields', false],
      ['codes', false],
      ['test', false],
      ['live', false],
    ]);
    expect(steps[1]?.details).toEqual(['Still needed: the other party, the date signed']);
    expect(steps[4]?.details).toEqual(['First: match the fields of Call for service']);
  });

  it('is done with the agreement, the fields and the codes once each is, and undone by an overdue review', () => {
    const ready = aCadConnection({
      agreement: signed,
      agreementMissing: [],
      outstandingSteps: [],
      beforeLive: [],
      status: 'Test',
    });
    const all = keys(ready, [mapping()], traffic(), undefined, undefined, undefined, dateOf);
    expect(all.filter(([, done]) => !done)).toEqual([['live', false]]);
    const overdue = keys(
      { ...ready, agreementReviewIsDue: true },
      [mapping()],
      traffic(),
      undefined,
      undefined,
      undefined,
      dateOf,
    );
    expect(overdue).toContainEqual(['agreement', false]);
    expect(
      keys(ready, [mapping()], traffic({ codesToAnswer: 1 }), undefined, undefined, undefined, dateOf),
    ).toContainEqual(['codes', false]);
    expect(
      keys(ready, [mapping({ status: 'Draft' })], traffic(), undefined, undefined, undefined, dateOf),
    ).toContainEqual(['fields', false]);
    // A version of the message type that is not this release's does not count.
    expect(
      keys(ready, [mapping({ messageTypeVersion: 2 })], traffic(), undefined, undefined, undefined, dateOf),
    ).toContainEqual(['fields', false]);
  });

  it('never calls a connection ready to test when its connector is not available', () => {
    const gone = aConnection({ connector: null, connectorAvailable: false });
    expect(setUpSteps(gone, undefined, traffic(), undefined, undefined, undefined, dateOf)[1]?.details).toEqual([
      'Its connector is not available to your agency, so it cannot be tested',
    ]);
  });

  it('says a mapping’s live version, since when, and an open draft', () => {
    expect(mappingLine('Call', [], dateOf)).toBe('Call: not matched yet');
    expect(mappingLine('Call', [mapping(), mapping({ number: 2, status: 'Draft' })], dateOf)).toBe(
      'Call: version 1, live since Dec 2, 2026; version 2 is a draft',
    );
  });
});

describe('the agreement form', () => {
  const values = agreementValues(signed);

  it('checks the ORI and the order of the dates', () => {
    expect(agreementSchema.safeParse(values).success).toBe(true);
    expect(agreementSchema.safeParse({ ...values, otherPartyOri: 'TX04' }).success).toBe(false);
    const backwards = agreementSchema.safeParse({ ...values, reviewDue: values.signedOn });
    expect(backwards.error?.issues[0]?.path).toEqual(['reviewDue']);
    // Every part may be left for later: the server lists what is missing.
    expect(agreementSchema.safeParse(agreementValues(noAgreement)).success).toBe(true);
  });

  it('sends blanks as nothing, and a vendor’s two promises only for a vendor’s service', () => {
    expect(agreementRequest(agreementValues(noAgreement), 3)).toMatchObject({
      otherParty: null,
      signedOn: null,
      expectedVersion: 3,
    });
    const ticked = { ...values, securityAddendumSigned: true, noOtherUseOfData: true };
    expect(agreementRequest({ ...ticked, vendorCloud: false }, 1)).toMatchObject({
      securityAddendumSigned: false,
      noOtherUseOfData: false,
    });
    expect(agreementRequest({ ...ticked, vendorCloud: true }, 1).securityAddendumSigned).toBe(true);
  });

  it('knows an agreement nobody has started', () => {
    expect(hasAgreement(noAgreement)).toBe(false);
    expect(hasAgreement(signed)).toBe(true);
    // One part is enough, whichever it is.
    expect(hasAgreement({ ...noAgreement, reviewDue: '2028-01-05' })).toBe(true);
    expect(hasAgreement({ ...noAgreement, vendorCloud: true })).toBe(true);
  });
});

describe('the list’s URL', () => {
  it('shows retired connections only when asked', () => {
    expect(interfacesSearch.parse({})).toEqual({});
    expect(interfacesSearch.parse({ retired: true })).toEqual({ retired: true });
    expect(interfacesSearch.parse({ retired: 'yes' }).retired).toBeUndefined();
  });
});

describe('after a change', () => {
  it('keeps the connection as the change answered it, whatever an older read still on its way says', async () => {
    const client = new QueryClient();
    const before = aConnection();
    const queryKey = interfaceKeys.detail(before.id);
    client.setQueryData(queryKey, before);
    let answer: (c: Connection) => void = () => undefined;
    const observer = new QueryObserver(client, {
      queryKey,
      queryFn: () => new Promise<Connection>((resolve) => (answer = resolve)),
    });
    const stop = observer.subscribe(() => undefined);
    await vi.waitFor(() => expect(client.isFetching({ queryKey })).toBe(1));

    await connectionChanged(client, aConnection({ status: 'Test', version: 2 }));
    answer(before);
    await vi.waitFor(() => expect(client.isFetching({ queryKey })).toBe(0));
    expect(client.getQueryData<Connection>(queryKey)?.version).toBe(2);
    stop();
    client.clear();
  });
});
