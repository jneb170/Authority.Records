# Owner rulings: the React citations screens (web-citations)

## Owner decisions (15 December, about 18:48 UTC)

Answered by: the owner
Source: the web-citations PR 5 and PR 8 build packets' "Open for the owner" questions (#735)

- PR 5: the citation's Charges section shows the server's "not in effect on the issue date" warning as the arrest's
  does (the server decides through `GET /charges/in-effect`, nothing is compared on screen), and the spec's stale text
  that the screen does not judge it and that the save does not check it is corrected. Carried out in PR 5
  (`CitationCharges.tsx`; `Documents/specs/web-citations.md`, "Record", "Charges", and API gaps 8 and 12).
- PR 8: a citation's narratives are offered while an issued citation is being corrected, as the server allows (a
  narrative is not on the defendant's copy, asks for no correction reason, and every change is audited), and the
  correction warning says so. The alternative, narratives changed on a pending citation only, was not chosen. Carried
  out in PR 8 (`citationNarratives.ts`; the correction's question and warning in `CitationEditing.tsx`; the spec's
  "As built: narratives and print").
