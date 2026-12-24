# Signed HTTPS: how Authority.Records calls another system

For the other party's vendor (a jail's, first). It says what arrives at your address, how to know that it is ours, and what
each of your answers does, and how you tell us the booking number and custody status. Version 1, roadmap 1G.0 PR 13. The simulated jail (`Shared.Infrastructure/Interfaces/Simulators/CountyJail.cs`)
is written from this document. Tests hold it to what is sent: `SignedHttpsClientTests` the signature's example, `InterfaceReleaseTests` the booking message and the cancel message, `CustodyStatusMessageTests` what you send back.

## Before the first message

1. You give us the address to call: `https`, a host name and a path. No user, query or fragment. The platform operator enters
   it; an agency cannot. We call that address and no other, and follow no redirect.
2. You give the agency a secret for this connection: 32 to 256 random letters, digits and keyboard signs, no space. We store it
   encrypted and show it to nobody again. Keep your own copy as you keep a password.
3. The secret works for the agency's number of days, 365 at most. Then the agency stores the next one, and from that moment we sign with it.
   Accept both your old and your new one for the hours around a change.
4. Your server's certificate must be one that public trust stores hold, for the host name, with the whole chain sent. TLS 1.2 or later.

## What arrives

A `POST` with the message as JSON (`Content-Type: application/json; charset=utf-8`) and these headers:

| Header | What it is |
| --- | --- |
| `Interface-Connection` | Our id of this connection, the same in every message |
| `Idempotency-Key` | The message's id. The same message sent again has the same one |
| `Interface-Message-Type` | `arrest-for-booking`, `arrest-cancelled`, or `connection-check` |
| `Interface-Message-Version` | `1` |
| `Interface-Record` | Names the record the message is about, the same in every message about it. Not sent with a check |
| `Interface-Sequence` | A whole number, higher in each later message about the record. Not sent with a check |
| `Interface-Timestamp` | When this try was sent, in seconds since 1 January 1970 UTC |
| `Interface-Signature` | `v1=` and 64 hexadecimal digits: see below |

`arrest-for-booking` carries one arrest whole, never only what changed: [its fields](#the-booking-message) are below. A field with no value is left out, so
a field you had and now do not get is empty now.

`arrest-cancelled` says that an arrest you were sent is void: [see below](#the-cancel-message).

`connection-check` is `{"message-type":"connection-check","message-version":1}`. It is sent when a person asks whether you are there. Check
its signature as any other's, answer `204` within 10 seconds, and keep nothing.

## The booking message

`arrest-for-booking`, version 1, is one JSON object. `message-type`, `message-version` and `charges` are always there; the last is a list, one object for each charge, in the
order of their `charge-sequence`. A field that is not always there is left out where the record has no value, or where the agency does not send it. A field that is not in this table
is new: read past it. A change to one that is here comes as a new version.

| Field | Always there | What it holds | What it is |
| --- | --- | --- | --- |
| `agency` | yes | text | Arresting agency |
| `agency-ori` | no | text | Arresting agency's ORI |
| `arrest-number` | yes | text | Arrest number |
| `arrested-on` | yes | date | Date of the arrest |
| `arrested-at` | no | date and time | Time of the arrest, when it is known |
| `facility` | no | text | Jail the person is taken to |
| `arresting-officer` | no | text | Arresting officer |
| `arresting-officer-badge` | no | text | Arresting officer's badge number |
| `last-name` | yes | text | Last name |
| `first-name` | no | text | First name |
| `middle-name` | no | text | Middle name |
| `suffix` | no | text | Suffix |
| `date-of-birth` | no | date | Date of birth |
| `sex` | no | text | Sex, by the agency's code |
| `race` | no | text | Race, by the agency's code |
| `ethnicity` | no | text | Ethnicity, by the agency's code |
| `height-inches` | no | whole number | Height in inches |
| `weight-pounds` | no | whole number | Weight in pounds |
| `hair-color` | no | text | Hair color, by the agency's code |
| `eye-color` | no | text | Eye color, by the agency's code |
| `place-of-birth` | no | text | Place of birth |
| `driver-license-number` | no | text | Driver license number |
| `driver-license-state` | no | text | Driver license state |
| `charges[].charge-sequence` | yes | whole number | Charge's place in the list |
| `charges[].offense` | yes | text | Offense |
| `charges[].offense-level` | no | text | Offense level |
| `charges[].statute` | no | text | Statute |
| `charges[].state-offense-code` | no | text | State offense code |
| `charges[].counts` | no | whole number | Counts |
| `charges[].offense-date` | no | date | Date of the offense |

- A **date** is text, `yyyy-mm-dd`, on the agency's calendar.
- A **date and time** is text, `yyyy-mm-ddThh:mm:ss` and the offset from UTC at the place of the arrest.
- A **code** is one of the agency's own list: ask the agency for its lists before you match them to yours.
- Text is UTF-8, and a sign outside plain English may come escaped (`\u00f1`). The signature is over the bytes as they came: check it before you read the JSON.

### Sample

A made-up arrest with every field. It is laid out here to be read; it comes with no spaces or line breaks between its parts.

```json
{
  "message-type": "arrest-for-booking",
  "message-version": 1,
  "agency": "Pecan Grove Police Department",
  "agency-ori": "TX0570100",
  "arrest-number": "AR-26-0007",
  "arrested-on": "2026-12-20",
  "arrested-at": "2026-12-20T22:15:00-06:00",
  "facility": "County Jail",
  "arresting-officer": "Dana Whitfield",
  "arresting-officer-badge": "214",
  "last-name": "Quillfeather",
  "first-name": "Marlowe",
  "middle-name": "Ashby",
  "suffix": "Jr.",
  "date-of-birth": "1990-04-12",
  "sex": "M",
  "race": "W",
  "ethnicity": "N",
  "height-inches": 70,
  "weight-pounds": 180,
  "hair-color": "BRO",
  "eye-color": "GRN",
  "place-of-birth": "Waco, Texas",
  "driver-license-number": "00000000",
  "driver-license-state": "TX",
  "charges": [
    {
      "charge-sequence": 1,
      "offense": "BURGLARY OF BUILDING",
      "offense-level": "State jail felony",
      "statute": "PC 30.02(c)(1)",
      "state-offense-code": "22990004",
      "counts": 1,
      "offense-date": "2026-12-20"
    }
  ]
}
```

## The cancel message

`arrest-cancelled`, version 1, comes when the agency voids an arrest that you were sent, or may have been sent, and that you have not told us you booked. Book nobody under it. If your intake holds
a record for it, close that record.

| Field | Always there | What it holds | What it is |
| --- | --- | --- | --- |
| `agency` | yes | text | Arresting agency |
| `agency-ori` | no | text | Arresting agency's ORI |
| `arrest-number` | yes | text | Arrest number |

```json
{
  "message-type": "arrest-cancelled",
  "message-version": 1,
  "agency": "Pecan Grove Police Department",
  "agency-ori": "TX0570100",
  "arrest-number": "AR-26-0007"
}
```

- It names nobody. `Interface-Record` says which arrest: the same as in the messages before it. Its `Interface-Sequence` is higher than theirs, so an older `arrest-for-booking` that comes after it
  is ignored as any older message is.
- **You have booked the person already:** answer `422` with `{"code":"already-booked"}`, and change nothing. The agency's staff read that they must call you.
- **You do not know the arrest:** answer `204`. Keep the number in `Interface-Sequence`, so that an older message that comes late does not open it.
- An `arrest-for-booking` with a higher `Interface-Sequence` can follow: the arrest was put back. Take it as a new one.
- No cancel message is a promise that an arrest stands. Some arrests are withdrawn by telephone or on paper: the agency tells you.

## Knowing that it is ours

Do this before reading anything else of the message, and refuse it with `401` if any step fails.

1. Refuse an `Interface-Timestamp` more than five minutes from your own clock.
2. Put these ten lines together, with one line feed (`\n`) between them and none at the end:
   1. `v1`
   2. the whole address, as the agency's system shows it on the connection's page (the host in lower case, no `:443`, a `/` where there is no path): ask for it
   3. `Interface-Connection`
   4. `Idempotency-Key`
   5. `Interface-Message-Type`
   6. `Interface-Message-Version`
   7. `Interface-Record`; an empty line for a check
   8. `Interface-Sequence`; `0` for a check
   9. `Interface-Timestamp`
   10. the SHA-256 of the body's bytes as they came, in lower-case hexadecimal
3. Compute the HMAC-SHA-256 of that text (UTF-8), with the secret's characters as the key, in lower-case hexadecimal.
4. Compare it with what follows `v1=` in `Interface-Signature`, in constant time.

### Example

The secret is `kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0cA`, the address `https://jail.example.test/rms/arrests`. The body is shortened:

```
{"booking":"example"}
```

The headers:

```
Interface-Connection: 7a1f0c52-3f8e-4b1d-9a55-0d6c1c5b2e90
Idempotency-Key: 0b7d2f3c-5a64-4e0f-8c1b-6d1f1f0e9a21
Interface-Message-Type: arrest-for-booking
Interface-Message-Version: 1
Interface-Record: Arrest:5d2c9a1077f44a0e9b432f1f6b1e0c33
Interface-Sequence: 7
Interface-Timestamp: 1798048800
Interface-Signature: v1=5a6c5d12aa18891df1195553b31d4d9f23d60d8cceff7d511f2de8c2e04ea029
```

The text that is signed:

```
v1
https://jail.example.test/rms/arrests
7a1f0c52-3f8e-4b1d-9a55-0d6c1c5b2e90
0b7d2f3c-5a64-4e0f-8c1b-6d1f1f0e9a21
arrest-for-booking
1
Arrest:5d2c9a1077f44a0e9b432f1f6b1e0c33
7
1798048800
9fe220e114fc0a2a8b30172f56ca7e311f222d0b9a9df611aebd4b78fed10b35
```

## Keeping it once, and the newest

- **The same `Idempotency-Key` again** is the same message, tried again: your answer did not reach us in time, or it was one after which we try again (`401`, `403`, `404`,
  `405`, `408`, `410`, `429`, any `3xx` or `5xx`). Answer `208` only if you have kept that message, and keep nothing twice. If you have not, take it as a new one: after a `208` it
  is not sent again.
- **A lower `Interface-Sequence` than you hold for that `Interface-Record`** is an older message that came late. Keep yours, and answer `208`.
- After we restore a backup a record's numbers can begin again lower than you hold. Keep yours all the same, and answer `208`. We see by it that you hold a later message
  than we know of. We send the record again once a person at the agency asks for it or the record changes, and that message has a higher number than yours.

## Your answers

Answer within 30 seconds (a check, 10), and only once you have the message safe.

| You answer | What we do |
| --- | --- |
| Any `2xx` | It arrived. With `{"reference":"..."}` we keep the number you gave it: up to 64 letters, digits and `-`, `.`, `_`, `/`, `:`, `#`, a digit among them, and never a name. Anything else is not kept. With `{"booking-number":"..."}` beside it we show that number on the arrest, with your name: the same signs. Give it if your system makes one as the arrest arrives; otherwise [send it later](#telling-us-the-booking-number-and-custody-status). A number that you sent us that way stands: no answer changes it |
| `208` | You had it already, and it is safe with you, or you keep a later one. It is not sent again; on a message we send for the first time, the agency is told that you hold a later one |
| `401`, `403` | You do not take our signature. Everything for you waits, one message at a time is tried to see, and the agency is told |
| `429` | You ask us to slow down. Everything for you waits, at least as long as `Retry-After` says, up to an hour. Then one message goes to see |
| `408`, any `5xx`, no answer | You are not working now. We try that message again, waiting longer each time, and with a `5xx` at least as long as `Retry-After` says, up to an hour. The others go on until three tries in a row have failed; then everything for you waits |
| `404`, `405`, `410`, any `3xx` | The address is wrong. We try again as for a `5xx` |
| Any other `4xx` | You refuse this one record. It is not sent again until the record changes, which makes a new message of it, or a person at the agency acts. So use it only for what a person can put right |

A message is tried as many times as the agency has set. After the last it waits for a person there, who can have it sent again, or for the record to change. After
three failures in a row the agency is told that you are not answering.

With a refusal of a record, say why in `{"code":"..."}`. The agency's staff then read our words for it:

| Code | What they read |
| --- | --- |
| `person-incomplete` | The other system needs more about the person than the record has. |
| `charge-not-known` | The other system does not know one of the charges. |
| `not-for-this-system` | The other system says that the record is not for it. |
| `record-closed` | The other system has closed its own record and takes no change to it. |
| `message-not-readable` | The other system could not read the message. |
| `message-type-not-known` | The other system does not take this kind of message. |
| `already-booked` | The jail has booked the person already, so it did not cancel the arrest. Tell the jail yourself. |

Any other code, and any text you write, is not shown or kept: it could repeat what the message says of a person.

## Telling us the booking number and custody status

You call us for this. It is optional: arrests are sent to you without it. The agency makes a key for the connection, on the page "Its keys", and gives it to you. The address, the key, the limits and every
answer are in the document that the key opens, `GET /api/v1/systems/openapi.json` at the agency's address; this is what is special to a jail.

`POST /api/v1/systems/messages/custody-status`, with `Authorization: Bearer <key>`, and as JSON (or XML, one element for each field):

| Field | Always there | What it holds | What it is |
| --- | --- | --- | --- |
| `record` | yes | text | The arrest, exactly as the header Interface-Record of the message about it named it |
| `as-of` | yes | date and time | When what this message says became so |
| `booking-number` | no | text | The number the jail has the person under |
| `status` | no | code | Where the person stands with the jail |

```json
{
  "record": "Arrest:5d2c9a1077f44a0e9b432f1f6b1e0c33",
  "as-of": "2026-12-20T23:40:00-06:00",
  "booking-number": "26-008812",
  "status": "in-custody"
}
```

| `status` | What the agency reads |
| --- | --- |
| `in-custody` | In custody |
| `temporarily-out` | Out for now (court, hospital) |
| `transferred` | Transferred to another jail |
| `released` | Released |
| `not-accepted` | Not accepted by the jail |

- Give `booking-number`, `status` or both. The number is up to 64 letters, digits and `-`, `.`, `_`, `/`, `:`, `#`, a digit among them, with no space.
- `as-of` always has its offset from UTC, or `Z`. More than ten minutes ahead of our clock is refused.
- Send one when you book the person and one at each change. Of two, the one with the later `as-of` holds, whichever comes last. A field you leave out stays as you last gave it.
- **A `status` other than `not-accepted` says that you have taken the person in.** From then on we send you no `arrest-cancelled` of that arrest. A booking number alone does not say so.
- Each message has an `Idempotency-Key` of its own. Make it from no booking number and no name: it is kept.
- We answer `202` before we read it. `GET /api/v1/systems/messages/{id}` says what became of it. `stored` says that the message was good. It never says whether the agency still has the arrest, and neither does anything else:
  do not take it as a sign either way. `held` or `failed` with `sendAgain` means that nothing was used and nothing is kept: send it again, with a new `Idempotency-Key`.
- What you send is shown on the arrest with your name, and changes none of the agency's own fields. Nothing else of the message is kept. Send nothing more about the person: a field that is not in this table is not read.
