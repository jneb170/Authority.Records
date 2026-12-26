// The agency's area layers (roadmap 1.12, D14) in words: "Beat 11 (Park Blvd west)". The kinds are AreaLayerKinds'.
import type { AreaLayer, LocationArea } from './api';

const kindLabels: Record<string, string> = {
  Beat: 'Beat',
  Sector: 'Sector',
  District: 'District',
  ReportingArea: 'Reporting area',
  Zone: 'Zone',
  CouncilDistrict: 'Council district',
  CensusTract: 'Census tract',
  County: 'County',
};

/** What an area of the layer is called: its kind, or the layer's own name where the kind says nothing ("Other") or two layers share it. */
export const layerLabel = (kind: string, name: string, kinds: readonly string[]) =>
  kinds.filter((k) => k === kind).length > 1 ? name : (kindLabels[kind] ?? name);

/** "11 (Park Blvd west)", or the code alone where the name adds nothing to it. */
export function areaText(code: string, name: string | null | undefined, label: string): string {
  const own = name?.trim();
  const isSaid = !own || [code, `${label} ${code}`].some((said) => said.toLowerCase() === own.toLowerCase());
  return isSaid ? code : `${code} (${own})`;
}

/** Each layer's answer for one location, in words. */
export const areaFacts = (areas: readonly LocationArea[]) => {
  const kinds = areas.map((a) => a.layerKind);
  return areas.map((a) => {
    const label = layerLabel(a.layerKind, a.layerName, kinds);
    return {
      key: a.layerId,
      label,
      text: a.areaCode
        ? areaText(a.areaCode, a.areaName, label)
        : a.method === 'OutsideAreas'
          ? 'Outside every area'
          : 'Not known: no coordinates',
      isKnown: Boolean(a.areaCode),
    };
  });
};

/** The one value a filter by area has for a layer and a code of it, and back. */
export const areaKey = (layerId: string, code: string) => `${layerId}/${code}`;
export const areaOfKey = (key: string): { layer: string | undefined; area: string | undefined } => {
  const slash = key.indexOf('/');
  return slash < 0 ? { layer: undefined, area: undefined } : { layer: key.slice(0, slash), area: key.slice(slash + 1) };
};

/** The areas of every layer in one list, the layers by name and each one's areas as people count them (2 before 11). */
export const areaOptions = (
  layers: readonly { layer: AreaLayer; areas: readonly { code: string; name: string }[] }[],
) => {
  const kinds = layers.map(({ layer }) => layer.kind);
  return layers.flatMap(({ layer, areas }) => {
    const label = layerLabel(layer.kind, layer.name, kinds);
    return [...areas]
      .sort((a, b) => a.code.localeCompare(b.code, undefined, { numeric: true }))
      .map((a) => ({ id: areaKey(layer.id, a.code), label: `${label} ${areaText(a.code, a.name, label)}` }));
  });
};
