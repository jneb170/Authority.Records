// The property item made for a stolen or recovered vehicle (D24) is kept to the agency: a shared item reported stolen
// would tell other agencies of the theft through the property notice, past the agency's vehicle setting (D7).
import { vi } from 'vitest';

const posts: { path: string; init: { body?: unknown } }[] = [];

vi.mock('../../api/client', () => ({
  api: {
    POST: (path: string, init: { body?: unknown }) => {
      posts.push({ path, init });
      return Promise.resolve({ data: { id: 'item-1', recordNumber: 1, crossReferences: [] } });
    },
  },
  unwrap: async (call: () => Promise<{ data: unknown }>) => (await call()).data,
}));

const { createVehicleProperty } = await import('./api');

describe('createVehicleProperty', () => {
  it('makes an item that names the vehicle, kept to the agency, with no number, make or model of its own', async () => {
    await createVehicleProperty('veh-1', '03');
    expect(posts).toHaveLength(1);
    expect(posts[0]?.path).toBe('/api/v1/property');
    expect((posts[0]?.init.body as { details: Record<string, unknown> }).details).toMatchObject({
      propertyDescriptionCode: '03',
      isIdentifiable: false,
      vehicleId: 'veh-1',
      serialNumberState: 'Unknown',
      serialNumber: null,
      ownerAppliedNumber: null,
      make: null,
      model: null,
    });
  });
});
