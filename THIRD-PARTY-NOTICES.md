# Third-party notices

Authority.Records includes the following material from other projects. Each keeps its own
licence.

## nicknames

- **What:** `Modules.Records.Application/Names/Nicknames/StandardNicknames.csv`, a list of
  English given names and their nicknames (2,827 pairs) used for name matching. It is embedded
  in the application with its contents unchanged and loaded into each jurisdiction's nickname table, where
  administrators can switch pairs off and add their own.
- **Source:** the `names.csv` file of <https://github.com/carltonnorthern/nicknames>, at commit
  `ed160b3af2d17e1af8ebd570f10a10e4dade4ff4` (2 August 2026).
- **Authors:** created by the Web Science and Digital Libraries Research Group at Old Dominion
  University, with later contributors to that repository. The project's README says the list
  was first mined from a genealogy page published by the Center for African American Research,
  Inc.
- **Licence:** Apache License 2.0. The full text is in
  `Modules.Records.Application/Names/Nicknames/StandardNicknames.LICENSE.txt`, copied from the
  project's `License.txt`. The project's Python and JavaScript package metadata also declare
  Apache-2.0.
- **Changes:** none to the contents. Line endings are LF in this repository (the original uses
  CRLF). The application reads only the `has_nickname` rows and normalises names for comparison
  when it loads them.

## NIEM NCIC code list

- **What:** the files under `Modules.Records.Application/Picklists/Ncic/Data`, thirteen NCIC
  code tables (person descriptors, vehicle colour, make, style and plate type, gun type and
  make, article type; 15,892 codes in all). They are embedded in the application and an
  administrator loads them into the agency's picklists from each list's page.
- **Source:** `xsd/codes/ncic.xsd` of <https://github.com/niemopen/niem-model>, NIEM Model 6.0
  (tag `6.0-ps02`, commit `d6e74ac2edf30f5096973c25dbf3c13555466582`, 29 April 2025). The code
  values are the FBI's National Crime Information Center codes as NIEM publishes them.
- **Authors:** the NIEM Open project (OASIS Open), from code values maintained by the FBI
  Criminal Justice Information Services Division.
- **Licence:** Creative Commons Attribution 4.0 International
  (<https://creativecommons.org/licenses/by/4.0/>), as stated in the project's `LICENSE.md`.
- **Changes:** `scripts/ncic-codes/extract_niem_ncic.py` extracts the thirteen tables and writes
  them as tab-separated files. It collapses whitespace in the text, writes NIEM's `%` separator
  as ` - `, shortens texts over 200 characters, skips values that are not a plain code (the
  vehicle colour `MUL/COL`), and writes the gun type published under `--` as `PA` (pistol,
  automatic). Its header documents each change.

## DB-IP's IP to City Lite

- **What:** a file that says roughly where an IP address is. The public demo's server fetches it, each month and after each deploy, to
  name the places its visits come from (`Shared.Infrastructure/DemoVisits/IpPlaces.cs`). It is not in this repository or the container image, and an
  agency's own installation never fetches it.
- **Source:** `https://download.db-ip.com/free/dbip-city-lite-<year>-<month>.mmdb.gz`, from <https://db-ip.com/db/download/ip-to-city-lite>.
- **Authors:** DB-IP (<https://db-ip.com>).
- **Licence:** Creative Commons Attribution 4.0 International (<https://creativecommons.org/licenses/by/4.0/>). DB-IP asks for a link on
  every page that shows its results: the Demo visits screen has it.
- **Changes:** none.

It is read with the NuGet package `MaxMind.Db` 5.3.0 (MaxMind, Inc., <https://github.com/maxmind/MaxMind-DB-Reader-dotnet>), Apache License 2.0.

## Bootstrap and Bootstrap Icons

- **What:** `Modules.Records.UI/wwwroot/lib/bootstrap/css/bootstrap.min.css` (Bootstrap 5.3.0),
  and `Modules.Records.UI/wwwroot/lib/bootstrap-icons/font/bootstrap-icons.min.css` with its
  `fonts/bootstrap-icons.woff2` and `fonts/bootstrap-icons.woff` (Bootstrap Icons 1.11.3). Every
  page loads them from this site, so pages render styled where public CDNs are blocked and the
  Content-Security-Policy can allow only this site (issue #133).
- **Source:** the npm packages `bootstrap@5.3.0` (`dist/css/bootstrap.min.css`) and
  `bootstrap-icons@1.11.3` (`font/`), whose tarballs matched the registry's published `sha512`
  integrity values when copied.
- **Authors:** The Bootstrap Authors (<https://getbootstrap.com>, <https://icons.getbootstrap.com>).
- **Licence:** MIT. Each package's `LICENSE` is copied next to it, in
  `Modules.Records.UI/wwwroot/lib/bootstrap/LICENSE` and
  `Modules.Records.UI/wwwroot/lib/bootstrap-icons/LICENSE`.
- **Changes:** none. To upgrade, replace the files from the new package versions and update
  the versions here.

## The React front end's libraries and fonts

- **What:** the JavaScript, CSS and font files Vite builds from `web/` into
  `Modules.Records.UI/wwwroot/app/`, served at `/app/` (`Documents/specs/frontend-shell.md`). They
  bundle these npm packages, at the versions locked in `web/package-lock.json`:

  | Package | Licence |
  |---|---|
  | `react`, `react-dom` | MIT |
  | `react-aria-components` (Adobe) | Apache-2.0 |
  | `@tanstack/react-router`, `@tanstack/react-query` | MIT |
  | `react-hook-form`, `@hookform/resolvers` | MIT |
  | `zod` | MIT |
  | `openapi-fetch` | MIT |
  | `lucide-react` (icons) | ISC |
  | `@fontsource/ibm-plex-sans`, `@fontsource/ibm-plex-mono` (IBM Plex) | SIL Open Font License 1.1 |
  | `@fontsource-variable/inter` (Inter) | SIL Open Font License 1.1 |
  | `@fontsource-variable/source-serif-4` (Source Serif 4) | SIL Open Font License 1.1 |
  | `@fontsource/atkinson-hyperlegible-next` (Atkinson Hyperlegible Next) | SIL Open Font License 1.1 |

  Two of them are also copied for the pages the host serves outside `/app/`, so those pages show the
  same menu and type: six files of `@fontsource/ibm-plex-sans@5.3.0` and `@fontsource/ibm-plex-mono@5.3.0`
  in `Modules.Records.UI/wwwroot/lib/ibm-plex/` (with their `LICENSE`), and the menu's `lucide-react`
  icons in `Modules.Records.UI/Shared/menu.json`.
- **Source:** the npm registry, installed with `npm ci` from the lockfile.
- **Licence:** as listed. Each package's full licence text is in its `LICENSE` file in the
  package (`web/node_modules/<package>/LICENSE` after `npm ci`). The fonts are served unmodified,
  as the packages ship them, and keep their embedded copyright and licence metadata.
- **Changes:** none. Only the font weights the design tokens use are imported
  (`web/src/theme/fonts.ts`).
