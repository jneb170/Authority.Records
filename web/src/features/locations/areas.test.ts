import type { AreaLayer, LocationArea } from './api';
import { areaFacts, areaKey, areaOfKey, areaOptions } from './areas';

const area = (over: Partial<LocationArea>) =>
  ({
    layerId: 'l1',
    layerKind: 'Beat',
    layerName: 'Patrol beats',
    method: 'Polygon',
    areaCode: '11',
    areaName: 'Park Blvd west',
    ...over,
  }) as LocationArea;
const layer = (id: string, kind: string, name: string) => ({ id, kind, name }) as AreaLayer;

describe('areas in words', () => {
  it('says the code with its name, the code alone where the name repeats it, and why there is none', () => {
    const facts = areaFacts([
      area({}),
      area({ layerId: 'l2', layerKind: 'District', areaCode: '1', areaName: 'District 1' }),
      area({ layerId: 'l3', layerKind: 'Zone', areaCode: null, areaName: null, method: 'OutsideAreas' }),
      area({ layerId: 'l4', layerKind: 'Other', layerName: 'School zones', areaCode: null, method: 'NoCoordinates' }),
    ]);
    expect(facts.map((f) => `${f.label}: ${f.text}`)).toEqual([
      'Beat: 11 (Park Blvd west)',
      'District: 1',
      'Zone: Outside every area',
      'School zones: Not known: no coordinates',
    ]);
  });

  it('names two layers of one kind by their own names', () => {
    const facts = areaFacts([area({}), area({ layerId: 'l2', layerName: 'Traffic beats', areaCode: 'T1' })]);
    expect(facts.map((f) => f.label)).toEqual(['Patrol beats', 'Traffic beats']);
  });

  it('lists every layer’s areas for the filter, 2 before 11, each with its layer', () => {
    const options = areaOptions([
      {
        layer: layer('b', 'Beat', 'Beats'),
        areas: [
          { code: '11', name: '11' },
          { code: '2', name: 'Downtown' },
        ],
      },
      { layer: layer('d', 'District', 'Districts'), areas: [{ code: '2', name: 'South' }] },
    ]);
    expect(options).toEqual([
      { id: 'b/2', label: 'Beat 2 (Downtown)' },
      { id: 'b/11', label: 'Beat 11' },
      { id: 'd/2', label: 'District 2 (South)' },
    ]);
  });

  it('keeps a code with a slash whole', () => {
    expect(areaOfKey(areaKey('b', '1/2'))).toEqual({ layer: 'b', area: '1/2' });
    expect(areaOfKey('')).toEqual({ layer: undefined, area: undefined });
  });
});
