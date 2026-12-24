# Rulings: family violence section on the incident (post-MVP item 7)

Format: see [README.md](README.md). Specification: `Documents/specs/family-violence.md`.

## Owner decisions (24 December, about 00:20 UTC)

Answered by: the owner ("All as recommended")
Source: the build of PR 1, five questions put before its pull request was opened

- **The first question is Yes, Possible or No, and the state's NIBRS family violence indicator (T2) follows it**: Yes and No set it, Possible leaves it to
  the victims' relationships. The officer's own answer in the NIBRS section still goes first. Carried out in: PR 1 (D1 of the specification).
- **The victim's written notice is the time it was given, or a reason picked from a list.** Nothing in the section is typed as free text. Carried out in:
  PR 1 (D3, D10).
- **The section is required before a report is submitted, by default, for Texas agencies, once its screens exist.** In PR 1 an agency can choose the
  requirement and it is off. Carried out in: PR 1 the check, PR 2 the default (D14).
- **The lethality assessment is an agency setting, off by default**: no Texas statute was found that asks for one. Carried out in: PR 1 (D8).
- **The section prints on the agency's own incident report and is left out of public release copies.** Carried out in: PR 1 (D9).
