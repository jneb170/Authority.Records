# Post-MVP 12 PR 3: signing on a screen, and an officer's stored signature

**Spec:** `Documents/specs/narrative-kinds.md` (by post-MVP 12 PR 1), a new part "Signatures", written by this PR from this packet. The owner's answer of 24 December, about 23:08 UTC: an agency may use a pen pad or the screen, and each officer has a stored signature
**Base:** `b3d467c2` (24 December 2026)
**Risk, model, effort:** who signed what (attribution, IA-11), a legal document, an image that could be misused → **Opus 5.6 `xhigh`, not Fable** (identity and audit work, as the coordinator asked)
**Review:** up to three rounds: round 1 not on Opus, one on Opus 5.6 `xhigh`; `security-review` in self-review; one reads only "can anyone but the signer cause this signature"
**Size:** M
**Depends on:** post-MVP 12 PR 2 (the first document that is signed). After it, not before: the affidavit works on paper alone, and a signature with no document to put it on cannot be tested
**Collides with:** 1.5 PR 7b (re-authentication; both read the session's last authentication, neither needs the other); `web/src/features/mySettings/`

## Scope
Signing the affidavit on a screen, and each officer's stored signature. Not: Wacom or Topaz pads, any other document.

## Owner rulings
The owner answered every question about this item on 24 December: [rulings](../rulings/narrative-kinds.md). No question is open.

## What master has
No signature is captured anywhere. Evidence receipts print two blank lines (`ReportSignatures`); a citation holds a typed name (`DefendantSignatureText`). There is a way to confirm the password in an open session (`POST /api/v1/auth/reauthenticate`), and `ISessionGate` gives the time of the last one.

## The law (read on tcss.legis.texas.gov, 24 December 2026)
- **An electronic signature is a signature.** Bus. & Com. Code 322.007(d): where a law requires a signature, an electronic one satisfies it; 322.002(8): a symbol or process attached to a record and adopted with intent to sign; 322.009(a): it is a person's if it was that person's act, shown in any manner, a security procedure included. Gov't Code 311.005(6): "signed" includes any symbol adopted with present intention to authenticate. Code Crim. Proc. art. 2.26(b), (b-1): a document sent electronically to a court in a criminal matter is signed if a digital signature goes with it, and is a written document.
- **Under oath.** 322.011: a requirement that a record be made under oath is met by the electronic signature of the person authorized to give the oath, with the other information the law requires. The oath must still be given: a signature is not an oath.
- **At a distance.** Before a magistrate, art. 15.03(c), (d) allows a two-way video appearance, recorded, for an arrest warrant, and art. 18.01(b-1) electronic means for a search warrant. Whether an officer may give another the oath by telephone or video: **not verified**, nothing read allows it. So both are present.
- **Not verified:** whether chapter 322, which speaks of "transactions" between those who agreed to use electronic means (322.003(a), 322.005(b)), reaches an affidavit handed to a magistrate; whether a given magistrate accepts one (art. 15.05(4) speaks of "writing his name or affixing his mark"). Hence paper by default, and a line on the setting: "Ask your magistrates and your prosecutor first."
- A notary also needs a seal; online notaries have rules of their own (Gov't Code ch. 406): **a notary signs on paper** here.

## Decided for the builder
1. **Setting `SignatureMethods`:** paper, always allowed and the default; plus, where the agency turns them on, drawing on a screen or pad, and the officer's stored signature. Agency layer. Turning one off changes nothing already signed.
2. **The stored signature:** each person draws their own under My settings, after confirming their password, and may replace or remove it. One per person. Only its owner's session is ever sent the image; an administrator sees "stored since" on the Users screen and may remove it, never see, set or place it. It is drawn, not uploaded, so nobody loads a picture of someone else's.
3. **Signing one document:** the signer sees the final PDF, ticks the words of what they are doing ("I swear that …", from the state's text), draws or chooses their stored signature, and confirms with their password. Never remembered, never offered as a batch, never filled in by opening or saving.
4. **One confirmation, one signature.** `ISessionGate.LastAuthenticatedUtc` is not enough: signing in and unlocking the screen set it too, so for two minutes after either a signature would need nothing. So `reauthenticate` takes an optional purpose, the document and role to be signed (or "my signature"), and answers with a **one-use confirmation**: protected by Data Protection, naming person, session, purpose and time, good for two minutes. The signing request carries it (`[AuditRedact(AuditMask.Omit)]`); its id is kept on the signature row under a unique index, so it works once. Signing in and unlocking give none. No password passes through a MediatR request. A demo visitor confirms with "Continue", as at unlock.
5. **The signer is the signed-in user.** No field names another, but for the visiting magistrate of decision 6, who can only draw. A command that would place the stored signature of anyone but the caller does not exist.
6. **The one who gives the oath:** another **peace officer** of the agency signs **from their own sign-in**, after the affiant, on a page that lists what waits for them. Gov't Code 602.002(18) is what lets them; a police records clerk is not on that list, so is not offered. The app does not know who is a peace officer: they tick "I am a peace officer on duty, and the affiant took this oath in my presence", kept with the signature. They need what the affiant needs over that arrest (`records.write`, `arrest.write`). A magistrate, a justice of the peace or another agency's officer, who has no account, may draw on the affiant's screen, with name and title typed; no password can confirm it is them, so the **affiant** confirms with their own that this person signed in front of them: kept as "drawn on R. Morales's screen", never stored for later. The affiant is refused as the oath giver, as in PR 2.
7. **The first signature freezes the text and the filled parts.** Until the second, the affiant may take it back with a reason: both the signature row and the reason stay, the document is a draft again. After the second it is sworn, with everything PR 2 says of that.
8. **What is kept:** a row per signature (document, role, person, name and badge or title as they were, method, time, the hash of the content signed, session, the confirmation's id), and a **copy** of the drawing inside the document's PDF. Replacing or removing the stored one changes no signed document. The PDF prints under each signature the name, the method ("signed electronically") and the time with its zone.
9. **Drawing** is a canvas on pointer events (finger, stylus, pen display, mouse), kept as strokes and drawn into the PDF as lines, not as a photo. Clear, and draw again. Paper is the way for whoever cannot draw; the setting never removes it.
10. **Pads:** what acts as a pen or touch screen needs nothing more. Wacom's STU pads work in Chrome and Edge over WebHID with Wacom's own script and a licence key, not in Firefox or Safari, and the STU-541 not at all (Wacom's pages, stored copies read 24 December 2026). Topaz pads need its program on each PC. Neither is in this PR; the capture component takes strokes from a source, so a pad is a second source.
11. **Other documents** (evidence receipts, citations, release letters) are not signed here. The table and component name no affidavit.

## Permissions, audit
- Own signature (save, replace, remove, read): `records.write`, which everyone who writes reports has. Not `[OwnAccountRequest]`: that is a closed list, and growing it needs the owner's yes. Signing: what writing or swearing the document needs.
- Audited, each its own `Change`: signature stored, replaced, removed (by whom); a document signed, taken back; a refused attempt (wrong person, old confirmation). The strokes and image are `[AuditRedact(AuditMask.Omit)]` and in no list, export or configuration file.

## Must hold
- No route returns another person's image, administrators and Super users included; a signed PDF opens only with the document's own permission, audited.
- A deactivated person cannot sign; one who changed agency signs only what the agency they work in now lets them write.
- `UserSignatures` holds no record subject (`NoPersonData`). `DocumentSignatures` goes with its document in `CourtOrderStoreCatalog`: an expunged arrest takes its signatures along.
- A signature is no approval: report review, state reporting and release are untouched.
- Outside Texas: no Texas citation; the methods setting works the same.

## Read first
- What PR 2 built in `Modules.Records.Application/Arrests/Affidavits/` (by post-MVP 12 PR 2).
- `Shared.Infrastructure/Identity/SessionReauthenticator.cs:78-175` (`SessionReauthenticator`, `ReauthenticateAsync`, `IsDemoSession`); `Modules.Records.Application/Abstractions/ISessionGate.cs:13-40` (`LastAuthenticatedUtc`); `Modules.Records.UI/Api/AuthApiEndpoints.cs:97-110` (`ReauthenticateAsync`).
- `Modules.Records.Application/Configurations/Mine/MySettingRequests.cs:16-108` (`GetMySettingsQuery`, `SetMySettingsHandler`); `web/src/features/mySettings/SignInSection.tsx`.
- `Modules.Records.UI/Printing/RecordReportPdfDocument.cs:200-225` (`ReportSignatures`, `Signature`).
- The `rms-interfaces` skill, `.claude/skills/rms-interfaces/references/devices-and-field-hardware.md`, "Signature capture".

## Files
**Create**
- `Modules.Records.Domain/Entities/UserSignature.cs` (new), `DocumentSignature.cs` (new); `Modules.Records.Application/Signatures/` (new); `Modules.Records.UI/Api/SignatureApiEndpoints.cs` (new); their configurations
- `web/src/components/SignaturePad.tsx` (new), `web/src/components/SignDialog.tsx` (new), `web/src/features/mySettings/SignatureSection.tsx` (new)

**Change**
- the affidavit's domain, requests, PDF and section; `SettingsCatalog`, `ConfigurationKeys`; `SessionReauthenticator` and its endpoint (purpose and confirmation); `CourtOrderStoreCatalog`; the Users screen (stored since, remove); the snapshots

## Tests
- `Infrastructure.IntegrationTests/Signatures/SignatureFlowTests.cs` (new): no confirmation, straight after signing in and after an unlock; one three minutes old, one used twice, one for another document, one of another session; another person's stored signature by every request there is; text changed after the first signature; taken back; the affiant as oath giver; a method switched off between opening and signing; the stored one replaced, and the old PDF the same byte for byte; a deactivated signer.
- `Modules.Records.UI.Tests/Api/`: no answer of any route holds strokes but the owner's; the audit rows hold none.
- `SignaturePad.test.tsx` (new): touch, pen and mouse, clear, empty refused. `web/e2e/arrests.spec.ts`: two people, two sign-ins. `scripts/demo-browser/a11y.js`.

## Migration
One records migration: `UserSignatures`, `DocumentSignatures`.

## Also update
Strike item 12; `.claude/skills/texas-arrest-to-court` with what was read; `Documents/cjis-evidence/controls.yml` if a control's evidence changes; this packet and its index row go.
