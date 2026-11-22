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
