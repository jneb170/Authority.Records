# Reporting a security vulnerability

Authority Records holds police records, so a weakness in it can expose people. If you think you have found one, please
tell us before you tell anyone else.

## How to report

- **An installation you use or have found**: open `/.well-known/security.txt` on its own address. It names the mailbox
  or page that takes reports for that installation, without signing in. If there is no such file, the installation has not
  named one: use the next way.
- **This source code**: while this repository is public, use GitHub's private reporting ("Report a vulnerability" on the
  repository's Security tab), where it is offered.

**Do not open a public issue, pull request or discussion about a vulnerability**, and do not describe one in a commit
message. If neither way above is open to you, open an issue that says only that you want to report a security problem,
with no details, and we will answer with a private way.

## What to include

What you found and where (the address or the file), how to see it happen, and what somebody could do with it. Say which
version you looked at: `/health` on an installation shows its `revision`.

**Never send real records.** No names, numbers, reports or photographs from a live system, in the report or attached to
it. Say what kind of information you could reach, and we will look ourselves.

## What to expect

- An answer from a person that your report arrived. We aim for three business days.
- What we make of it, and when we expect to fix it. A weakness that exposes records comes before other work.
- Word when it is fixed, and credit if you want it. We ask you to wait for that before you publish.

## Looking for weaknesses

Use the public demo or a copy you run yourself: the demo holds invented people only. On any other installation, stop as
soon as you see that you could reach a record that is not yours, and report that.

Please do not run anything that slows a system down for others, change or delete data, send people messages to trick
them, or try to get into a police agency's own network. An installation belongs to whoever runs it, and this page does
not give you their permission to test it.

## Versions

The current `master` branch is the supported version. Fixes are made there, and an installation gets them with its next
update.
