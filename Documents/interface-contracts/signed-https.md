# Signed HTTPS: how Authority.Records calls another system

For the other party's vendor (a jail's, first). It says what arrives at your address, how to know that it is ours, and what
each of your answers does. Version 1, roadmap 1G.0 PR 13. The simulated jail (`Shared.Infrastructure/Interfaces/Simulators/CountyJail.cs`)
is written from this document, and `SignedHttpsClientTests` holds the example below to what is sent.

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
| `Interface-Message-Type` | `arrest-for-booking`, or `connection-check` |
| `Interface-Message-Version` | `1` |
| `Interface-Record` | Names the record the message is about, the same in every message about it. Not sent with a check |
| `Interface-Sequence` | A whole number, higher in each later message about the record. Not sent with a check |
| `Interface-Timestamp` | When this try was sent, in seconds since 1 January 1970 UTC |
| `Interface-Signature` | `v1=` and 64 hexadecimal digits: see below |

`arrest-for-booking` carries one arrest whole, never only what changed. Its fields are the ones the agency's connection page lists
(`ArrestForBookingMessage`). A field with no value is left out, so a field you had and now do not get is empty now.

`connection-check` is `{"message-type":"connection-check","message-version":1}`. It is sent when a person asks whether you are there. Check
its signature as any other's, answer `204`, and keep nothing.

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
Interface-Record: Arrest:5d2c9a10-77f4-4a0e-9b43-2f1f6b1e0c33
Interface-Sequence: 7
Interface-Timestamp: 1798048800
Interface-Signature: v1=804ab08fbf6d502a4ddfef9568d0db3729562c77c77c931e4eb386b5572d878c
```

The text that is signed:

```
v1
https://jail.example.test/rms/arrests
7a1f0c52-3f8e-4b1d-9a55-0d6c1c5b2e90
0b7d2f3c-5a64-4e0f-8c1b-6d1f1f0e9a21
arrest-for-booking
1
Arrest:5d2c9a10-77f4-4a0e-9b43-2f1f6b1e0c33
7
1798048800
9fe220e114fc0a2a8b30172f56ca7e311f222d0b9a9df611aebd4b78fed10b35
```

## Keeping it once, and the newest

- **The same `Idempotency-Key` again** means that your answer did not reach us. Keep nothing twice, and answer `208`.
- **A lower `Interface-Sequence` than you hold for that `Interface-Record`** is an older message that came late. Keep yours, and answer `208`.
- After we restore a backup a record's numbers can begin again lower than you hold. The agency tells you when that happened; the newest message is then the
  one sent last.

## Your answers

Answer within 30 seconds, and only once you have the message safe.

| You answer | What we do |
| --- | --- |
| Any `2xx` | It arrived. With `{"reference":"..."}` we show the agency what you call it: up to 64 letters, digits and `-`, `.`, `_`, `/`, `:`, `#`, a digit among them. Anything else is not kept |
| `208` | It arrived before |
| `401`, `403` | You do not take our signature. Everything for you waits and is tried again, and the agency is told at once |
| `429` | You ask us to slow down. We wait, at least as long as `Retry-After` says, up to an hour |
| `408`, any `5xx`, no answer | You are not working now. We try again, waiting longer each time; `Retry-After` is heeded with a `5xx` too |
| `404`, `405`, `410`, any `3xx` | The address is wrong. We try again as for a `5xx`, and the agency is told |
| Any other `4xx` | You refuse this one record. It is not sent again until a person at the agency acts, so use it only for what a person can put right |

With a refusal of a record, say why in `{"code":"..."}`. The agency's staff then read our words for it:

| Code | What they read |
| --- | --- |
| `person-incomplete` | The other system needs more about the person than the record has. |
| `charge-not-known` | The other system does not know one of the charges. |
| `not-for-this-system` | The other system says that the record is not for it. |
| `record-closed` | The other system has closed its own record and takes no change to it. |
| `message-not-readable` | The other system could not read the message. |
| `message-type-not-known` | The other system does not take this kind of message. |

Any other code, and any text you write, is not shown or kept: it could repeat what the message says of a person.
