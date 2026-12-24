// The incident's list for the Sections menu (roadmap 1.23 D18) against the screens' source: a section whose id is wrong is
// left out of the menu without a word, and a field in no section is an error the menu does not count.
import { readdirSync, readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { incidentFormSchema } from './incidentForm';
import { incidentSections } from './incidentSections';

const features = resolve(import.meta.dirname, '..');
const sources = readdirSync(features, { recursive: true, encoding: 'utf8' })
  .filter((f) => /^(incidents|evidence)[\\/].*(?<!\.test)\.tsx?$/.test(f) && !f.endsWith('incidentSections.ts'))
  .map((f) => readFileSync(resolve(features, f), 'utf8'))
  .join('\n');

it.each(incidentSections.map((s) => [s.label, s.id]))('%s is the heading %s of a card', (_, id) => {
  // An h2's own id, the id given to the component that renders the heading, or the constant both sides import.
  const heading = new RegExp(`<h2\\s+id="${id}"|\\bheadingId="${id}"|HeadingId = '${id}'`);
  expect(sources).toMatch(heading);
});

it('holds every field of the form in one section', () => {
  const fields = incidentSections.flatMap((s) => s.fields ?? []);
  const { shape } = incidentFormSchema('America/Chicago', {} as Parameters<typeof incidentFormSchema>[1]);
  expect([...fields].sort()).toEqual(Object.keys(shape).sort());
});
