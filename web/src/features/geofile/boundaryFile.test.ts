import { fileProblem, formatOf, likelyProperties, propertyLabel, readProperties } from './boundaryFile';

const file = (name: string, text = 'x') => new File([text], name);
const features = (...properties: Record<string, unknown>[]) =>
  JSON.stringify({ type: 'FeatureCollection', features: properties.map((p) => ({ type: 'Feature', properties: p })) });

it('knows a file by its ending and says what is not worth sending', () => {
  expect(formatOf(file('b.GeoJSON'))).toBe('GeoJson');
  expect(formatOf(file('b.json'))).toBe('GeoJson');
  expect(formatOf(file('ranges.csv'))).toBe('AddressRanges');
  expect(fileProblem(file('beats.shp'))).toMatch(/shapefile is saved as GeoJSON/);
  expect(fileProblem(file('beats.csv', ''))).toBe('The file is empty.');
  expect(fileProblem(file('beats.csv'))).toBeUndefined();
});

it('guesses which property holds the code, the name and the district, and never the row number', async () => {
  const found = await readProperties(
    file(
      'b.geojson',
      features(
        { OBJECTID: 1, BEAT: '11', BEAT_NAME: 'North', DIST: 1 },
        { OBJECTID: 2, BEAT: '12', BEAT_NAME: 'South', DIST: 1 },
        { OBJECTID: 3, BEAT: '21', BEAT_NAME: 'East', DIST: 2 },
      ),
    ),
  );
  expect(likelyProperties(found ?? [], true)).toEqual({ code: 'BEAT', name: 'BEAT_NAME', parent: 'DIST' });
  expect(likelyProperties(found ?? [], false).parent).toBeUndefined();
  expect((found ?? []).map(propertyLabel)).toContain('BEAT (11, 12, 21)');
});

it('guesses no code from one that repeats, and reads nothing of a file that is no collection', async () => {
  const found = await readProperties(file('b.json', features({ BEAT: '1' }, { BEAT: '1' })));
  expect(likelyProperties(found ?? [], false).code).toBeUndefined();
  expect(await readProperties(file('b.json', '{'))).toBeUndefined();
  expect(await readProperties(file('b.json', 'null'))).toBeUndefined();
  expect(await readProperties(file('b.json', '{"features":[]}'))).toBeUndefined();
});
