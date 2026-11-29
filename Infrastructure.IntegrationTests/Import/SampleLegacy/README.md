# Sample legacy dataset

Extracts from a records system that never existed ("Sentinel RMS" at the fictional Lakeview
Police Department), written by hand for the legacy import's tests (roadmap 3.2,
`Documents/specs/3.2-legacy-import.md`). Every person, address, number and report here is
invented: the Social Security numbers use areas that are never issued (`000`, `9xx`), the
phone numbers the reserved `555-01xx` range. Real extracts never enter this repository.

The files carry the problems real extracts have, on purpose:

| File | What is wrong with it |
|---|---|
| `names.csv` | The same person keyed twice with different spellings; a "JOHN DOE" used as a placeholder; a sentinel date of birth (`01/01/1900`) and a two-digit year; one SSN shared by unrelated rows; a suffix inside a quoted surname; padded values; a row the old system flagged expunged; a row with a field missing; a blank line |
| `arrests.csv` | An arrest flagged expunged; a juvenile arrest; a charge code nobody remembers (`99X`); an arrest time in the hour that happens twice when daylight saving ends |
| `incidents.csv` | A narrative with line breaks, quotes and an SSN typed into free text; a reused report number; a status code with two spellings |
| `names-windows-1252.csv` | Saved in Windows-1252, as old exports are: read as UTF-8 it is invalid |

The tests stage these as the files of an extract (what was read from the old system at one
time). Each slice of the import extends this folder with what it needs.
