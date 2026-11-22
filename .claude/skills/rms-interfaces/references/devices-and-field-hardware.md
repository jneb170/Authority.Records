# Devices and field hardware

What officers and records staff plug in or carry, and how a server-rendered web
application (this project is Blazor Server) can use each device. The recurring
constraint: the application runs on a server, the device is attached to a browser
somewhere else, and browsers deliberately limit hardware access.

## Contents

- [Where the application runs](#where-the-application-runs)
- [Ways a web application can reach a device](#ways-a-web-application-can-reach-a-device)
- [Barcode and card scanners](#barcode-and-card-scanners)
- [Signature capture](#signature-capture)
- [Printers](#printers)
- [Cameras and photographs](#cameras-and-photographs)
- [Fingerprint devices](#fingerprint-devices)
- [Evidence room equipment](#evidence-room-equipment)
- [In-car and handheld computers](#in-car-and-handheld-computers)
- [Instruments that produce results](#instruments-that-produce-results)
- [Device checklist](#device-checklist)

## Where the application runs

| Setting | Hardware | Conditions |
|---|---|---|
| Records office, front counter | Desktop PC, large monitors, document scanner, laser printer, handheld barcode scanner, signature pad, card reader | Stable network, managed browsers |
| Report-writing room, substation | Shared desktop PCs | Shared logins are a risk; fast user switching matters |
| Patrol vehicle | Ruggedized laptop or tablet on a mount (the mobile data terminal), cellular modem, in-car printer, barcode scanner, sometimes a magnetic stripe reader | Intermittent cellular coverage, glare, gloves, a moving vehicle, a VPN or other secured tunnel, strict session-lock rules |
| On foot, motorcycle, bicycle | Phone or small tablet, belt printer | One hand, outdoors, offline for minutes at a time |
| Booking area | Livescan station, mugshot camera with fixed lighting, property scale, label printer | Gloved hands, uncooperative subjects, a need to keep eyes up |
| Evidence room | Barcode scanners, label printers, scales, signature pads | High volume of repetitive transactions |

Design every field-facing screen for the vehicle case first: large targets, keyboard
operation, few round trips, tolerance of a dropped connection.

Blazor Server keeps UI state in a circuit on the server over a persistent connection.
When a patrol car drives through a dead spot the circuit can be lost, and with it any
unsaved form state. Save early and often, show connection state clearly, and for
workflows that must work offline (citations in particular) consider a client that can
queue locally, such as a native app or an offline-capable web client that syncs
through an API.

## Ways a web application can reach a device

| Method | How it works | Good for | Limits |
|---|---|---|---|
| Keyboard wedge | The device presents itself as a keyboard and types its data into the focused field | Barcode scanners, magnetic stripe readers, some RFID readers | Data arrives as keystrokes with no framing unless the device is configured with a prefix and suffix. Control characters may be dropped or act as shortcuts. Focus must be in the right place |
| File or camera input | `<input type="file" accept="image/*" capture>` opens the camera on phones and tablets, or a file picker on desktops | Photographs, document capture | No live control of the camera; one image at a time |
| Camera stream | `getUserMedia` gives a live video stream to JavaScript | Scanning barcodes with a phone camera, guided photo capture | Needs HTTPS and user permission. PDF417 decoding from a camera needs good focus, resolution and light, and a capable decoding library |
| Browser barcode API | The Barcode Detection API decodes from an image or video frame | Quick wins on Chromium on Android | Not available in every browser, and format support varies. Always have a fallback |
| WebHID, WebUSB, Web Serial, Web Bluetooth | JavaScript talks to the device directly | Signature pads, scales, serial scanners, some printers | Chromium-based browsers only, HTTPS, a user gesture and permission per device. Often disabled by agency IT policy |
| Local companion service | A small agent installed on the workstation exposes devices on a localhost port or through a browser extension. Most device vendors ship one | Signature pads, card readers, Livescan handoff, label printers | Must be installed and updated on every workstation. Calls to localhost from an HTTPS page need care with certificates and browser private-network rules |
| Printing through the browser | The application produces a PDF or a print-styled page and the user prints | Reports, citations on full-size or receipt printers with drivers installed | A print dialog appears unless the browser runs in a kiosk configuration. Limited control of paper size and cutting |
| Vendor cloud or app integration | The device talks to its own vendor service, which the RMS calls server to server | Body cameras, licence plate readers, e-citation handhelds, breath instruments | Depends on the vendor's API and contract. No browser involvement |
| Native wrapper | The web UI runs inside a native shell that bridges to device SDKs | Rugged handhelds with built-in scan engines, tightly managed fleets | A second application to build and deploy |

In Blazor Server, anything that touches a device runs in the browser through
JavaScript interop (this project has an `Interop` folder in `Modules.Records.UI`).
Keep the interop layer thin: capture or receive raw data in JavaScript, send it to the
server once, and parse and validate it in C# where it can be unit tested.

## Barcode and card scanners

**Handheld 2D imagers** read PDF417 (driver licences), QR and Data Matrix as well as
linear codes. An older laser scanner reads linear codes only and cannot read a licence.

Keyboard-wedge handling for a driver licence scan:

1. Configure the scanner to send a distinctive prefix and suffix around each scan
   (vendors provide programming barcodes), and to transmit control characters in a
   form the browser will not swallow. The AAMVA data uses line feed, carriage return
   and a record separator, which browsers may treat as Enter or drop. Many scanners
   have an "AAMVA parsing" or "function key mapping" mode that sends substitutes.
2. Listen for the prefix at document level so that a scan works wherever the focus is,
   buffer keystrokes until the suffix, and stop the characters reaching any input.
3. Tell scans from typing by speed and by the prefix: a scan delivers hundreds of
   characters in a fraction of a second.
4. Send the whole string to the server, parse it there (see the AAMVA section of
   `standards-and-formats.md`), and return a preview for the user to accept into the
   form.
5. Discard the raw string after parsing.

**Camera scanning on phones and tablets** works well for QR and linear codes. PDF417
on a worn licence is harder: use the rear camera at high resolution, give the user a
framing guide, and allow manual entry.

**Magnetic stripes** on older licences carry similar data in three tracks under an
earlier AAMVA layout. They are disappearing; do not build new features on them.

**What to do with a scan**

- Prefill, then let the officer confirm. Show what will change if a matching name
  record already exists.
- Run search-before-create against the master name index using licence number and
  state first, then name and date of birth.
- Treat address from a licence as "address on licence as of the issue date", which is
  often not where the person lives now.
- Flag expired documents and under-21 status from the dates on the card.
- Evidence barcodes, property tags and case-file labels are plain identifiers. Keep
  personal data out of them.

## Signature capture

Used for citations (the violator's promise to appear), property receipts, consent
forms, rights waivers, statements and evidence transfers.

- Devices: a touch screen with finger or stylus, or a dedicated USB signature pad
  through its vendor's companion service.
- Capture the strokes or image together with a timestamp, the signer's identity and
  role, the user who witnessed it, the device, and the exact text or document version
  the person saw when signing.
- Bind the signature to the document: store a hash of the document content with the
  signature record, and render the signed document as a PDF at that moment.
- "Refused to sign" and "unable to sign" are valid outcomes that need their own values
  and the officer's attestation.
- A typed name is not a signature. Where the law allows electronic acknowledgement,
  record what the person did (tapped "I acknowledge" after viewing the text).

## Printers

| Printer | Use | Notes |
|---|---|---|
| Office laser | Reports, release copies, court packets | PDF through the browser. Include page numbers, the report number on every page and a print audit line (who, when) |
| In-car thermal printer, full-page width | Citations, crash exchange forms, tow slips | Roll or fan-fold thermal paper. Works with a driver installed and an exact page size. Thermal print fades in heat and sunlight |
| Belt or handheld receipt printer, about 3 or 4 inches wide | Citations issued on foot or from a motorcycle | Bluetooth, driven by a native app or a vendor SDK with a printer language such as ZPL, CPCL or ESC/POS. A browser alone usually cannot reach it |
| Label printer | Evidence and property labels with barcodes, case-file labels, wristbands | ZPL or similar through a companion service or a driver. Barcode quality matters more than appearance |

Citation printing notes: the layout is a legal form with state-mandated content, so
keep templates versioned by effective date and reprint an old citation with the
template that was in force when it was issued. The violator's copy must be legible and
complete even when printed on a narrow printer, which usually means a separate layout
per paper width (this project has `CitationPrintSize`). Mark every reprint as a copy.

## Cameras and photographs

- **Mugshots**: frontal and profile, plain background, even lighting, subject centred,
  neutral expression, no glasses or hats where policy allows, following the face-image
  guidance referenced in `standards-and-formats.md`. Capture stations control the
  camera; a web application normally receives the file. Record pose, date and
  operator, and keep the original.
- **Scars, marks and tattoos**: one image per mark, with body location and a scale
  where possible, coded with the NCIC SMT code (see `ncic-cjis`).
- **Scene and evidence photographs**: taken on agency cameras or phones. Preserve the
  original file and its metadata, hash it on upload, and never edit in place. Working
  copies are separate files.
- **Phone uploads**: images taken with a personal phone raise policy problems (the
  evidence is now on a private device). Agency-managed devices and direct upload are
  the fix; the application can help by not saving to the phone's gallery.
- Orientation, size and format vary. Normalize a display copy and keep the original.
- Graphic content: do not show thumbnails of injury, death or exploitation images by
  default.

## Fingerprint devices

- **Livescan stations** are complete systems with their own software that build and
  submit the biometric transaction. The RMS integration is a data handoff (see
  "Fingerprints, Livescan and criminal history" in `interface-catalog.md`), usually a
  file drop, a local service call or a query by booking number.
- **Mobile identification devices** capture two or more fingers in the field and search
  the state and FBI repository for an identity. Results return to the device or the
  in-car computer, not normally to the RMS.
- **Single-finger readers** used for signing in to the application are an
  authentication matter. See the identification and authentication controls in
  `ncic-cjis/references/cjis-security-policy.md`.

## Evidence room equipment

- Barcode or RFID labels on every item and every storage location. A transfer is two
  scans (item, then destination) plus a signature.
- Portable scanners for inventories: scan a shelf, reconcile against what the system
  says should be there, and report exceptions.
- Scales for drug weights, with the weight recorded as gross or net and the unit.
- Temporary lockers with electronic access logs can feed chain of custody
  automatically.
- Design for speed and for an unbroken audit trail. Every scan is a custody event with
  a user and a timestamp, and nothing is deleted.

## In-car and handheld computers

- One or two applications matter in the car: the mobile CAD client and the RMS or
  field-reporting client. They compete for a small screen.
- The connection runs over cellular through a secured tunnel, with a session lock
  after inactivity and re-authentication rules set by the CJIS Security Policy.
  Officers should not lose a half-written report when the screen locks.
- Location from the vehicle (automatic vehicle location) belongs to CAD. The RMS can
  use the device's own location to prefill the place of a stop or contact, with the
  officer confirming.
- Touch and keyboard both. Many agencies mount a keyboard; others type on glass.
- Night mode matters: a bright white screen in a dark car is a safety problem.
- Dictation is widely used for narratives. If speech goes to a cloud service, that is
  a transmission of report content and falls under the agency's vendor rules.
- Assume the device can be lost. Cache as little as possible on it, and encrypt
  whatever is cached.

## Instruments that produce results

| Instrument | What the RMS wants |
|---|---|
| Evidential breath alcohol instrument | Test record: subject, operator, instrument serial number, time, results, and refusals. Often entered from the printed ticket or imported from the state breath program's system |
| Preliminary (roadside) breath tester | A reading noted in the report. Not evidential in most states |
| Radar and lidar | Unit serial number, the last calibration or tuning-fork check and the operator's certification, entered on the citation. No data connection is usual |
| Drug field test kits and handheld analyzers | Presumptive result, kit type, lot, operator. Confirmatory lab results come later |
| Conducted energy devices | Firing logs downloaded after a use, attached to the use-of-force record |
| Body and in-car cameras | See "Digital evidence and body-worn cameras" in `interface-catalog.md` |
| Licence plate readers | See the catalog |

For each of these, record the instrument's identity and the operator alongside the
result. In court the questions are which device, who ran it and when it was last
checked.

## Device checklist

Before committing to a device feature:

- Which browsers and operating systems do the agency's workstations and vehicles run,
  and who controls their configuration?
- Does it work with only a keyboard wedge or a file upload? If not, who installs and
  maintains the companion software?
- What happens when the device is missing or broken? There must be a manual path.
- Is any personal or criminal justice data stored on the device, in a vendor cloud or
  in the browser?
- Can the feature be tested without the hardware? Keep recorded samples (scan strings,
  images, vendor payloads) as fixtures, with real personal data replaced by synthetic
  values.
- Does the captured data carry who, when, on what device and how it was captured?
