---
tags: [skill-creator]
max_turns: 20
timeout_seconds: 600
allowed_tools: [Read, Glob, Grep, Skill, Write, Edit, Bash]
---

We're importing another agency's legacy charge table. Audit the NIBRS codes in these rows against the current FBI specification and tell me which rows are wrong and what each should be. Reply with the findings; don't change any files.

| Offense name | NIBRS code | Group |
|---|---|---|
| Murder and Nonnegligent Manslaughter | 09A | A |
| Forcible Rape | 11A | A |
| Aggravated Assault | 13A | A |
| Burglary/Breaking and Entering | 220 | A |
| Shoplifting | 23C | A |
| Bad Checks | 90A | B |
| Disorderly Conduct | 90C | B |
| Driving Under the Influence | 90D | B |
| Public Intoxication | 90E | B |
