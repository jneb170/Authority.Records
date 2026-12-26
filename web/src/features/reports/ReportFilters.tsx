// A standard report's filters (spec "UI (React)"): the period, the comparison, the report's choices of rows, columns,
// grouping, measure, split and date basis, and its filters of areas, unit and codes. The choices are the catalog's for
// this reader (a choice that needs a permission they lack is not listed, Review "PR 4", item 2). Nothing runs as the
// fields change: Run puts them in the URL, and the URL is the run, so every audited run is one the user asked for.
import { useState, type FormEvent } from 'react';
import { Play } from 'lucide-react';
import { Button } from '../../components/Button';
import { SelectField, TextField } from '../../components/fields';
import type { StandardReport } from './api';
import { ReportAreaFilter } from './ReportAreaFilter';
import {
  areasProblem,
  codesProblem,
  comparisonLabels,
  comparisons,
  dateBasisLabels,
  defaultPeriod,
  entriesOf,
  groupingLabels,
  groupings,
  joinList,
  relativeLabels,
  relativePeriods,
  splitList,
  textOf,
  type Entries,
  type ReportSearch,
} from './reportSearch';
import styles from './reports.module.css';

export interface UnitOption {
  id: string;
  label: string;
}

export interface ReportFiltersProps {
  report: StandardReport;
  search: ReportSearch;
  /** The comparison the report makes when the URL names none (D18). */
  defaultCompare: ReportSearch['compare'] & string;
  onRun: (search: ReportSearch) => void;
  /** The reader holds location.read: the area filter is offered (the server refuses it otherwise). */
  canFilterAreas: boolean;
  /** The agency's units, where the reader may list them (config.read); undefined hides the unit filter. */
  units: UnitOption[] | undefined;
}

const custom = 'custom';
const anyUnit = 'any';
const noSplit = 'none';

/** The areas a report counts: every one, ZIP codes and cities as typed, or those of a layer, which has its id here. */
const everyArea = 'every';
const places = 'places';

export function ReportFilters({ report, search, defaultCompare, onRun, canFilterAreas, units }: ReportFiltersProps) {
  const [draft, setDraft] = useState<ReportSearch>(search);
  const [period, setPeriod] = useState<string>(search.from && search.to ? custom : (search.period ?? defaultPeriod));
  const [areas, setAreas] = useState<Entries>(search.areas ?? []);
  const [areaError, setAreaError] = useState<string>();
  const layers = canFilterAreas && report.takesAreas ? report.areaLayers : [];
  // A layer the report no longer takes is not kept: the server has just refused it.
  const [areasOf, setAreasOf] = useState(
    layers.find((l) => l.id === search.layer)?.id ?? (search.areas?.length && !search.layer ? places : everyArea),
  );
  const layer = layers.find((l) => l.id === areasOf);
  const [codes, setCodes] = useState(joinList(search.codes));
  // What was wrong is said until it is changed.
  const changeAreas = (changed: Entries) => {
    setAreas(changed);
    setAreaError(undefined);
  };
  const set = (change: Partial<ReportSearch>) => setDraft((d) => ({ ...d, ...change }));

  const columns = draft.columns ?? report.columns[0]?.key;
  const [missing, setMissing] = useState(false);
  const [codeError, setCodeError] = useState<string>();
  const run = (e: FormEvent) => {
    e.preventDefault();
    const isCustom = period === custom;
    // Chosen dates need both ends: with one, the run would fall back to the year to date.
    const lacksDates = isCustom && (!draft.from || !draft.to);
    const chosenAreas = layers.length > 0 && areasOf === everyArea ? [] : [...entriesOf(areas)];
    // A layer with nothing of it chosen would run for the whole agency, without a word.
    const lacksArea = layers.length > 0 && areasOf !== everyArea && chosenAreas.length === 0;
    const wrongAreas = lacksArea
      ? `${layer ? 'Choose at least one' : 'Give a ZIP code or a city'}, or choose the whole agency.`
      : areasProblem(chosenAreas);
    const wrongCodes = report.codesAre ? codesProblem(splitList(codes)) : undefined;
    setMissing(lacksDates);
    setAreaError(wrongAreas);
    setCodeError(wrongCodes);
    if (lacksDates || wrongAreas || wrongCodes) return;
    onRun({
      ...draft,
      period: isCustom ? undefined : (period as ReportSearch['period']),
      from: isCustom ? draft.from : undefined,
      to: isCustom ? draft.to : undefined,
      // A grouping only applies to period columns (ReportChoices.For).
      grouping: columns === 'period' ? draft.grouping : undefined,
      layer: layer?.id,
      areas: canFilterAreas && report.takesAreas && chosenAreas.length > 0 ? chosenAreas : undefined,
      codes: report.codesAre && splitList(codes).length > 0 ? splitList(codes).map((c) => c.toUpperCase()) : undefined,
    });
  };

  return (
    <form className={styles.filters} onSubmit={run} aria-label="Report filters">
      <div className={styles.filterGrid}>
        <SelectField
          label="Period"
          options={[
            ...relativePeriods.map((p) => ({ id: p, label: relativeLabels[p] })),
            { id: custom, label: 'Dates I choose' },
          ]}
          selectedKey={period}
          onSelectionChange={setPeriod}
        />
        {period === custom && (
          <>
            <TextField
              label="From"
              type="date"
              isRequired
              description="The first day, included, on the agency's calendar."
              error={missing && !draft.from ? 'Enter the first day.' : undefined}
              value={draft.from ?? ''}
              onChange={(v) => set({ from: v || undefined })}
            />
            <TextField
              label="To"
              type="date"
              isRequired
              description="The last day, included."
              error={missing && !draft.to ? 'Enter the last day.' : undefined}
              value={draft.to ?? ''}
              onChange={(v) => set({ to: v || undefined })}
            />
          </>
        )}
        <SelectField
          label="Compare with"
          options={comparisons.map((c) => ({ id: c, label: comparisonLabels[c] }))}
          selectedKey={draft.compare ?? defaultCompare}
          onSelectionChange={(c) => set({ compare: c === defaultCompare ? undefined : (c as ReportSearch['compare']) })}
        />
        {report.rows.length > 1 && (
          <SelectField
            label="Rows"
            options={report.rows.map((r) => ({ id: r.key, label: r.label }))}
            selectedKey={draft.rows ?? report.rows[0]?.key}
            onSelectionChange={(rows) => set({ rows })}
          />
        )}
        {report.columns.length > 1 && (
          <SelectField
            label="Columns"
            options={report.columns.map((c) => ({ id: c.key, label: c.label }))}
            selectedKey={columns}
            onSelectionChange={(c) => set({ columns: c })}
          />
        )}
        {columns === 'period' && (
          <SelectField
            label="Periods of"
            options={groupings.map((g) => ({ id: g, label: groupingLabels[g] }))}
            selectedKey={draft.grouping ?? report.defaultGrouping}
            onSelectionChange={(g) => set({ grouping: g as ReportSearch['grouping'] })}
          />
        )}
        {report.measures.length > 1 && (
          <SelectField
            label="Count"
            options={report.measures.map((m) => ({ id: m.key, label: m.label }))}
            selectedKey={draft.measure ?? report.measures[0]?.key}
            // The split applies to the report's own measure only (the server refuses it with another): choosing another
            // clears it.
            onSelectionChange={(measure) =>
              set(measure === report.measures[0]?.key ? { measure } : { measure, split: undefined })
            }
          />
        )}
        {report.splits.length > 0 && (draft.measure ?? report.measures[0]?.key) === report.measures[0]?.key && (
          <SelectField
            label="Split"
            options={[{ id: noSplit, label: 'No split' }, ...report.splits.map((s) => ({ id: s.key, label: s.label }))]}
            selectedKey={draft.split ?? noSplit}
            onSelectionChange={(s) => set({ split: s === noSplit ? undefined : s })}
          />
        )}
        {report.dateBases.length > 1 && (
          <SelectField
            label="Dated by"
            options={report.dateBases.map((b) => ({ id: b, label: dateBasisLabels[b] }))}
            selectedKey={draft.basis ?? report.dateBases[0]}
            onSelectionChange={(b) => set({ basis: b as ReportSearch['basis'] })}
          />
        )}
        {units && units.length > 0 && (
          <SelectField
            label="Owning unit"
            description="With the units beneath it."
            options={[{ id: anyUnit, label: 'Every unit' }, ...units]}
            selectedKey={draft.units?.[0] ?? anyUnit}
            onSelectionChange={(u) => set({ units: u === anyUnit ? undefined : [u] })}
          />
        )}
        {report.codesAre && (
          <TextField
            label="Codes"
            help={`${report.codesAre}, separated by commas (13A, 220). Empty for every code.`}
            error={codeError}
            value={codes}
            onChange={(changed) => {
              setCodes(changed);
              setCodeError(undefined);
            }}
            maxLength={500}
            mono
          />
        )}
        {layers.length > 0 && (
          <SelectField
            label="Areas"
            options={[
              { id: everyArea, label: 'The whole agency' },
              ...layers.map((l) => ({ id: l.id, label: l.name })),
              { id: places, label: 'ZIP codes or cities' },
            ]}
            selectedKey={areasOf}
            onSelectionChange={(chosen) => {
              setAreasOf(chosen);
              changeAreas('');
            }}
          />
        )}
        {canFilterAreas && report.takesAreas && (layers.length === 0 || areasOf === places) && (
          <TextField
            label={layers.length === 0 ? 'Areas' : 'ZIP codes or cities'}
            help={`${layers.length === 0 ? 'ZIP codes or cities, separated' : 'Separated'} by commas.${layers.length === 0 ? ' Empty for the whole agency.' : ''}`}
            error={areaError}
            value={textOf(areas)}
            onChange={changeAreas}
            maxLength={500}
          />
        )}
        {layer && <ReportAreaFilter layer={layer} value={areas} onChange={changeAreas} error={areaError} />}
      </div>
      <div className={styles.filterActions}>
        <Button type="submit" variant="primary">
          <Play aria-hidden="true" />
          Run report
        </Button>
      </div>
    </form>
  );
}
