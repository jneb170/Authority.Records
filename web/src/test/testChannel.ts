// A test helper, not a test: shared by the tests that follow a message between tabs.

/**
 * Stands in for BroadcastChannel, which in Node delivers on its own schedule, so a test that slept for it could
 * flake on a busy machine. Messages queue as they are posted, for the channels open at that moment, and arrive
 * only when the test calls deliverAll().
 */
export class TestChannel {
  static open = new Set<TestChannel>();
  static queue: { to: TestChannel[]; data: unknown }[] = [];

  static deliverAll() {
    for (let next = TestChannel.queue.shift(); next; next = TestChannel.queue.shift()) {
      const { to, data } = next;
      for (const c of to) if (TestChannel.open.has(c)) c.onmessage?.({ data } as MessageEvent);
    }
  }

  onmessage: ((event: MessageEvent) => void) | null = null;

  constructor(readonly name: string) {
    TestChannel.open.add(this);
  }

  postMessage(data: unknown) {
    const to = [...TestChannel.open].filter((c) => c !== this && c.name === this.name);
    TestChannel.queue.push({ to, data: structuredClone(data) });
  }

  close() {
    TestChannel.open.delete(this);
  }
}
