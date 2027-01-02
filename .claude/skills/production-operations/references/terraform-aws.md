# Terraform and AWS for this repository

The conventions for the AWS platform of roadmap item 1.6I. The decisions are in
`Documents/specs/1.6I-aws-platform.md` (cited here as D1 to D31), which wins where the two disagree. The code this
touches is mapped in `Documents/area-maps/deploy-infra.md`. Nothing in this file describes the Lightsail demo: that
is `runbook.md`.

## Contents

- [How to read this file](#how-to-read-this-file)
- [What a cloud session can and cannot do](#what-a-cloud-session-can-and-cannot-do)
- [Layout](#layout)
- [Versions and the lock file](#versions-and-the-lock-file)
- [State storage and locking](#state-storage-and-locking)
- [Identity: OIDC from GitHub Actions](#identity-oidc-from-github-actions)
- [The foundation](#the-foundation)
- [Owner setup](#owner-setup)
- [Development and production values](#development-and-production-values)
- [Secrets and settings](#secrets-and-settings)
- [Writing a module](#writing-a-module)
- [The checks that need no credentials](#the-checks-that-need-no-credentials)
- [Running the development environment](#running-the-development-environment)
- [CJIS evidence by resource](#cjis-evidence-by-resource)
- [GovCloud differences](#govcloud-differences)
- [Unit prices](#unit-prices)
- [Traps](#traps)
- [Not verified](#not-verified)

## How to read this file

Every statement of fact about AWS, Terraform, GitHub or .NET carries one mark:

- **[repo]**: checked in this repository; the file is named.
- **[docs: page]**: reported by a web search of the vendor's documentation on 9 December 2026, which named the page
  and summarised it. The page was not opened and read in full, so this is stronger than memory and weaker than a
  run: open the page before a design turns on its exact wording.
- **[session]**: observed from a Claude Code cloud session on 9 December 2026.
- **[unverified]**: from memory or inference. Check it before a design or an acceptance criterion depends on it,
  then change the mark and name the page or the run.

Nothing here was run against AWS: when this file was written no AWS account, role or state bucket for this item
existed. The first build (1.6I PR 7) replaces marks with **[run]** and the workflow run's number. A statement about
what the code *will* do ("the stack creates ...") is a convention to follow, not a fact, and has no mark.

## What a cloud session can and cannot do

- A session has **no AWS credential** and is never given one. Do not call `request_credential` for an AWS host, do
  not ask the owner to paste a key, and do not write a workflow that prints one. (D9)
- From a session, `releases.hashicorp.com` (the Terraform and provider binaries) and PyPI answered; the provider
  registry `registry.terraform.io` and GitHub release downloads were refused by the session's proxy **[session]**.
  So a session can run `terraform fmt`, `cfn-lint` and `checkov`; it cannot run `terraform init`, `validate` or
  `test`, which fetch providers through the registry **[unverified]** (the refusal was observed; that `init` has no
  other route was not tried, and building a local provider mirror to get round a refused host is not to be tried).
- Proposing a change to the session's environment or network (allowing the registry, a Terraform plugin, an MCP
  server) is the owner's decision. Build with what CI reports: `Infrastructure checks` runs on a draft PR's every push.
- A session reads a run's result through the GitHub API: `gh api repos/{owner}/{repo}/actions/runs/{run_id}/jobs`
  for the steps, then the failing job's log by range. It starts an `AWS development` run only when its brief says so;
  the run then waits for the owner's approval.

## Layout

```text
infra/
  bootstrap/foundation.yml          CloudFormation: the account foundation, applied by the owner
  terraform/
    modules/
      network/                      VPC, subnets, routes, security groups, the S3 gateway endpoint, NAT by variable
      data/                         RDS instance, subnet and parameter groups, its KMS key
      storage/                      the files bucket, the key-store bucket, their policies and lifecycle rules
      app/                          ECS cluster, task definitions (web, prepare), service, task roles, log groups,
                                    load balancer, target group, listeners, certificate, DNS record, WAF by variable
      observability/                alarms, the SNS topic, security services by variable
    stacks/environment/             the one root module: backend, provider, the five modules, outputs
    environments/dev.tfvars
    environments/production.tfvars  checked by CI; applied by nobody in 1.6I
    tests/*.tftest.hcl
  scripts/deploy-app.sh             the prepare run and the service roll
```

One root, two values files, no workspaces (D4). An environment is `-var-file=environments/<name>.tfvars` plus the
backend key `env/<name>/terraform.tfstate`. A resource present in one setting only is behind a variable that both
files set explicitly, so a reader sees the difference in the values files and nowhere else.

## Versions and the lock file

- Terraform `1.17.3` and AWS provider `6.75.0` were the newest releases on 9 December 2026 **[session]** (the index
  at `releases.hashicorp.com`). Pin `required_version = "~> 1.17.0"` and the provider `~> 6.75`; CI installs the
  exact patch.
- Commit `.terraform.lock.hcl`, with hashes for `linux_amd64` (the runner) and, if the owner ever applies from a
  laptop, that platform. CI runs `init -lockfile=readonly`, so a provider change is always a reviewed diff.
- Provider upgrades are their own PR: the plan for both values files is read before merging.

## State storage and locking

- The S3 backend's DynamoDB locking is deprecated and "will be removed in a future minor version"; the replacement
  is `use_lockfile = true`, off by default **[docs: developer.hashicorp.com/terraform/language/backend/s3]**.
- With `use_lockfile` the role needs `s3:GetObject`, `s3:PutObject` and `s3:DeleteObject` on the `.tflock` object
  beside the state **[docs: same page]**. The first Terraform version with it is 1.10 **[unverified]**.
- The bucket is the foundation's: versioned (a bad apply is recovered by restoring the previous object version),
  encrypted, public access blocked, a policy that refuses plain HTTP and any principal but the two roles and the
  account's administrators (D6).
- **No secret value in state.** `manage_master_user_password = true` on the instance keeps the master password in a
  secret RDS manages **[unverified]**. A generated value (the application role's password, the audit keys) comes from
  an `ephemeral "random_password"` and is written with the secret version's write-only argument, which Terraform
  does not persist **[unverified]** (write-only arguments arrived in Terraform 1.11 and the provider's
  `secret_string_wo` after it). PR 6's first step confirms both in the pinned versions with a mocked-provider test
  that reads the planned state; if they are not there it stops and asks (D6).
- State still names every resource and its settings. Treat read access to it as read access to the architecture.

## Identity: OIDC from GitHub Actions

- The workflow needs `permissions: id-token: write`; `aws-actions/configure-aws-credentials` exchanges GitHub's
  token for short-lived AWS credentials **[docs: docs.github.com, "Configuring OpenID Connect in Amazon Web
  Services"]**.
- The role's trust policy must check the `token.actions.githubusercontent.com:sub` condition, with `aud` equal to
  `sts.amazonaws.com` **[docs: same page]**. A job that names a GitHub environment gets the subject
  `repo:<owner>/<repo>:environment:<name>`; one that does not gets `repo:<owner>/<repo>:ref:refs/heads/<branch>`
  **[docs: same page and "OpenID Connect reference"]**.
- AWS matches `sub`, `aud` and, since some time in 2026, more of GitHub's claims: `repository_id`, `repository_owner_id`,
  `environment`, `ref`, `workflow`, `job_workflow_ref`, `actor_id` **[docs: docs.aws.amazon.com, "IAM and AWS STS condition context keys", read 1 January 2027]**.
  The gate stays the environment name: one role per GitHub environment, `StringEquals` on the full subject, never
  `StringLike` with `*`; `repository_id` is checked beside it.
- Repositories created after 15 July 2026, **and older ones renamed or transferred after it**, get a subject built from
  immutable ids, `repo:<owner>@<owner id>/<repo>@<repository id>:...` **[docs: docs.github.com, "OpenID Connect reference", read 2 January 2027]**. This repository is older and keeps the plain form
  until then; the trust policy names both. PR 7's first run
  prints the token's `sub` (never the token) and the trust policy is corrected to match before anything is applied.

The two roles (D8), both created by the foundation:

| Role | Trusted subject | May |
|---|---|---|
| `authority-dev-deploy` | `...:environment:aws-dev` | Manage the stack's resource types in the one region; read and write the environment's state key; push to the repository; run and update the ECS service; pass only roles under `/authority/dev/` |
| `authority-dev-teardown` | `...:environment:aws-dev-teardown` | An allow-list: `Describe*`, `List*` and the `Get*` a destroy needs, written out (`s3:GetObject` on the state key and its `.tflock` object only), on the stack's resource types, the `Delete*`, `Deregister*` and `Detach*` actions a destroy needs and the few removals named otherwise (`kms:ScheduleKeyDeletion`, record changes limited to `DELETE`), scaling the service to zero, and the environment's state key. Nothing that creates, modifies, registers, runs or passes a role |

Both carry an explicit deny on `lightsail:*`. Both are denied every region but the environment's, **written with
`NotAction` so that the global services are exempt**: IAM, Route 53, STS and the other services whose calls carry
`us-east-1` as the requested region whatever the stack's region is **[unverified]**. A plain deny on
`aws:RequestedRegion` would stop the first build at the task roles and the DNS records.

The deploy role may create or change an IAM role only under the path `/authority/dev/` and only with the permissions
boundary `authority-dev-boundary` attached (a condition on `iam:PermissionsBoundary`). The boundary allows what a
*task* needs (its three buckets, its log groups, reading its secret) and nothing that administers IAM.

Being outside the stack is not protection: a role could still call the APIs directly. So both roles are **explicitly
denied**, by resource: any change to the two foundation roles (`iam:UpdateAssumeRolePolicy`, `iam:PutRolePolicy`,
`iam:AttachRolePolicy` and their kin), any change to the boundary policy (`iam:CreatePolicyVersion`,
`iam:SetDefaultPolicyVersion`, `iam:DeletePolicy`), `iam:DeleteRolePermissionsBoundary` on any role and
`iam:PutRolePermissionsBoundary` with any other boundary, `s3:PutBucketPolicy` and `s3:DeleteBucketPolicy` on the
state bucket, `cloudtrail:StopLogging`, `cloudtrail:DeleteTrail` and `cloudtrail:UpdateTrail`, `budgets:Modify*` and
`budgets:Delete*`, any change to the OIDC provider, and any change to the trail's bucket, the image repository's policy or the zone itself (not its records). `scripts/ci/test_foundation_template.py` (by 1.6I PR 5)
asserts each of these.

**The required reviewer exists only while the repository is public** on GitHub's Free, Pro and Team plans **[docs:
docs.github.com, "Deployments and environments", read 2 January 2027]**. So the deploy role also carries a date after which it
cannot be assumed (`DeployOpenUntil`, a parameter of the stack, in the past until the owner moves it; D8).

**On GitHub's side the environment name is the whole gate.** An environment-scoped subject does not say which event started the run:
any workflow on an allowed branch that names the environment gets the role. What keeps a role from unreviewed code
is the required reviewer on `aws-dev`, the branch limit on both environments, and a step of `Infrastructure checks`
that fails when any workflow file but `aws-dev.yml` names either environment or asks for `id-token: write`.

## The foundation

`infra/bootstrap/foundation.yml`, one stack per account, in the environment's region (D7). Parameters: the GitHub
`owner/repo` and their two ids, the environment name, the alert email address, the monthly budget, the DNS name to host, and
`DeployOpenUntil`.

It creates: the state bucket; the GitHub OIDC provider; the two roles and the boundary; the ECR repository
(immutable tags, scan on push, keep the last ten); a public DNS zone for the delegated hostname; one CloudTrail trail
of management events to a bucket of its own (90 days in development); the AWS Budget with email alerts at 50% and 80%
of actual and 100% of forecast spend. Outputs: the role ARNs, the account id, the state bucket, the repository URI,
the zone id and its four name servers.

Why CloudFormation for this one piece: it has to exist before Terraform can authenticate, it must not be changeable
by the roles it creates, and the owner can create and update it in the console with no tool installed. If the owner
answers the specification's question 1 the other way, the same resources are a Terraform stack
`infra/terraform/stacks/foundation` with local state moved into the bucket it creates.

## Owner setup

Once, after 1.6I PR 5a merges. Nothing here is done by a session.

1. **The accounts.** In a new, empty account (not the one that holds the demo), create an AWS Organization, and in it a
   member account for development; sign in to the development account (D2; owner, 2 January 2027). The account that
   owns the Organization runs nothing. An Organization and member accounts cost nothing **[unverified]**.
2. **The stack.** CloudFormation, region `us-east-2`, "Create stack", upload `infra/bootstrap/foundation.yml`, fill
   the parameters. The email address is a parameter: it is never in a tracked file. AWS then mails that address a
   link for the budget's alerts: open it signed in to the development account, or no alert is sent. The link works for
   12 hours; after that, or if no mail came, open the budget (Billing and Cost Management, Budgets) and choose
   "Resend verification" beside the address **[docs: docs.aws.amazon.com, "budgets email recipients", read 2 January
   2027]**.
3. **GitHub.** Settings, Environments: create `aws-dev` with yourself as required reviewer and `aws-dev-teardown`
   without one, both restricted to `master`. In each, add the variables `AWS_ROLE_ARN`, `AWS_ACCOUNT_ID`, `AWS_REGION`,
   `TF_STATE_BUCKET`, `ECR_REPOSITORY` and `DNS_ZONE_ID` from the stack's outputs (`AWS_ROLE_ARN` is the deploy role's in `aws-dev` and the teardown role's in
   `aws-dev-teardown`). They are identifiers, not secrets;
   no GitHub secret is created for AWS at all.
4. **DNS.** Where the domain's DNS is managed today, add the four `NS` records the stack output for the development
   hostname. The certificate is issued by the first `up`, which waits for this delegation.
5. **While PR 7 is built**, add its branch to `aws-dev`'s allowed branches, and remove it after. GitHub offers a
   manual run only for a workflow file that already exists on the default branch **[unverified]**, which is why PR 5
   lands `aws-dev.yml` as a stub; the run then uses the branch's version of the file.

A later change to the foundation: merge the change to the template, then "Update stack" with the new file.

## Development and production values

"Dev" is `environments/dev.tfvars`; "Production" is `environments/production.tfvars`, which 1.6I checks and never
applies. A value marked `(guard)` is asserted by `tests/dev_cost.tftest.hcl` or `dev_shape`. The cost guard is an
allow-list: a resource type it does not name, a count above the one it allows, or an attribute outside its bound
fails the check, so a new kind of resource in development is a reviewed change to the list, not an omission.

| Piece | Dev | Production | Decision |
|---|---|---|---|
| Region | `us-east-2` | A value; undecided | D1, D3 |
| Subnets | Two zones, public only | Two zones, public (load balancer) and private (task, database) | D11 |
| NAT gateway | None `(guard)` | One per zone | D11 |
| Interface endpoints | None `(guard)`; the S3 gateway endpoint in both | As needed | D11 |
| Task address | Public, security group admits the load balancer only | None | D11 |
| Load balancer | HTTPS, stickiness, health on `/health/live` | The same, FIPS TLS policy | D12, D20 |
| WAF | Off `(guard)` | On, AWS managed rules | D12 |
| App | One Fargate Spot task, 0.5 vCPU, 1 GB `(guard)` | Two or more on-demand tasks, after PR 8 | D13, D29 |
| A roll | Stop, then start: minimum healthy 0%, maximum 100% `(guard)` | The same until PR 8a; then rolling | D13 |
| Database | `db.t4g.micro`, single zone, 20 GB, 1 day of backups, no final snapshot `(guard)` | Multi-AZ, point-in-time recovery, deletion protection, final snapshot | D15 |
| KMS keys | One customer key for everything `(guard)` | One per store (database, files, key store, logs, secrets) | D15, D22, D23 |
| Buckets | `force_destroy`, noncurrent versions expire in 7 days; nothing in the court order journal's expires | No `force_destroy`; expiry per the agency's retention ruling | D22, D23 |
| Secrets | `generated` and RDS's own; no `operator` secret; deleted at once on destroy (recovery window 0) | `generated`, `operator` and RDS's own; 30-day recovery window | D25 |
| Logs | 7 days `(guard)` | 365 days | D26 |
| Security services | None `(guard)`; the foundation's trail only | GuardDuty, Config, Security Hub | D26 |
| Scanner container | Off | On | D31 |
| Pre-deploy snapshot | Off | On | D27 |

The roadmap's table says "Availability zones: One" and "Database: stopped when idle" for development. Subnets exist
in two zones because an Application Load Balancer and a database subnet group each need two **[unverified]**; what
*runs* is in one. And idle means destroyed (D28), since a stopped instance is started again after seven days
**[docs: docs.aws.amazon.com/AmazonRDS/latest/UserGuide/USER_StopInstance.html]** and is charged for its storage and
backups while stopped **[docs: same page]**.

## Secrets and settings

- **The master secret** is RDS's. Only the `prepare` task definition references it, as
  `Database__Admin__Username` and `Database__Admin__Password`; `Database__Admin__Host` is a plain entry (D19).
- **Two application secrets**, each one JSON object whose keys are environment variable names (D25).
  `authority/<env>/generated` is written by Terraform once, through the write-only argument, and never by hand: the
  two connection strings, `Audit__IntegrityKey`, `Audit__IdentifierKey`. Its version number changes only on a
  deliberate rotation, because a later apply that rewrote it would replace the audit keys, and a configured audit
  key is stored nowhere else **[repo: `Shared.Infrastructure/Audit/Integrity/AuditKeyRing.cs`, the summary of
  `AuditKeyRingBase`]**. `authority/<env>/operator` is created holding `{}` and edited only by the owner in the
  console (`Bootstrap__SuperUserPassword`); Terraform ignores its value. Mixing the two in one object would let an
  apply erase what the owner typed. **It exists only when the values file lists keys for it**: production does,
  development lists none, since the nightly teardown deletes every secret of the environment and a rebuilt one would
  lack what the owner typed.
- ECS injects a single JSON key with `valueFrom = "<secret arn>:<key>::"` **[unverified]**. The values file lists
  every key name to inject from each secret; a key the task definition names must exist in the secret or the task
  does not start **[unverified]**, so an optional key is listed only once the owner has set it. A key name is not a
  secret; a value never appears in a values file, a plan or a log.
- **Which audit keys have a host setting**: `Audit:IntegrityKey` and `Audit:IdentifierKey`. The user-name key and the
  evidence custody key (roadmap 1.11, D21) have none (`AuditUserNameKeyRing`, `AuditCustodyKeyRing`,
  `ConfiguredSetting => null`) and are always wrapped by Data Protection
  **[repo: `Shared.Infrastructure/Audit/Integrity/AuditKeyRing.cs`, `AuditIdentifierTokenizer.cs`, `AuditCustodyKeyRing.cs`]**, which is why the
  key store and the accounts database share a lifetime on AWS too (D22).
- **Connection strings** are whole strings, as today **[repo: `Shared.Infrastructure/Persistence/DatabaseProviderOptions.cs`]**:
  `Host=<endpoint>;Database=authority_app;Username=authority;Password=...;SSL Mode=VerifyFull;Root Certificate=<path in the image>`.
  `Root Certificate` and `VerifyFull` are Npgsql's names **[unverified]**; RDS certificates chain to Amazon's RDS
  authorities, which a public trust store does not hold **[unverified]**, hence the bundle in the image.
- **Non-secret settings** are a map in the values file, rendered as plain environment entries: `Startup__Mode`,
  `DataProtection__Store`, `DataProtection__S3__Bucket`, `Files__Store`, `Files__S3__Bucket`,
  `CourtOrders__JournalStore`, `CourtOrders__S3__Bucket`,
  `Database__ExpectedIcuLocale`, `Demo__Enabled`, `AWS_REGION`.
- **Rotating the application role's password**: write a new secret version, run `prepare` (which sets the role's
  password, D19), roll the service. Tasks still on the old value cannot open new connections in between; a rotation
  without that gap needs two alternating roles and is 1.6's.

## Writing a module

- **Partition-neutral** (D3): no `arn:aws:` literal (build ARNs from `data.aws_partition.current.partition` or take
  them from resources), no literal region, zone or service host name. `tests/both.tftest.hcl` greps for the literal.
- **No data source that needs credentials to plan a new environment** where a variable will do: zones are a
  variable, the account id comes from the workflow. The tests then need fewer overrides.
- **Variables carry a `validation` block** for every bound a decision sets (the task count, the instance class list,
  log retention). A value outside it fails `validate`, before any plan.
- **Names and tags.** `authority-<env>-<thing>`; every resource gets `Project = "authority"`, `Environment`,
  `ManagedBy = "terraform"` through the provider's `default_tags`. The destroy check lists by these tags.
- **IAM roles the stack creates** sit under the path `/authority/<env>/` with the boundary attached, or the deploy
  role is refused (above). Two task roles: the execution role (pull the image, write logs, read the secrets the task
  definition names) and the task role (its three buckets, nothing else). The `prepare` task has its own execution role,
  the only one that can read the master secret.
- **The service is created at zero tasks** with `lifecycle { ignore_changes = [task_definition, desired_count] }`
  (D13). Only `infra/scripts/deploy-app.sh` moves them. Its minimum healthy percent is 0 and its maximum 100 until
  PR 8a: ECS's default (100 and 200 **[unverified]**) starts the new task beside the old one.
- **Task definitions keep their old revisions** (`skip_destroy = true` **[unverified]**), so the revision a failed
  deploy goes back to is still registered.
- **Buckets**: block all public access, deny requests where `aws:SecureTransport` is false, versioning on, KMS with a
  bucket key, a lifecycle rule for noncurrent versions, no Object Lock (a court can order a file destroyed: 1.8).
- **Nothing sensitive in an `output`**; mark any that could be as `sensitive`.
- **Comments say why**, with the decision number. The values table above is the only place that lists the values.

## The checks that need no credentials

`.github/workflows/infra.yml` (`Infrastructure checks`), on a pull request that changes `infra/` or the workflow,
drafts included, and on a push to `master` (D10). From `infra/terraform`:

```bash
terraform fmt -check -recursive
terraform -chdir=stacks/environment init -backend=false -lockfile=readonly
terraform -chdir=stacks/environment validate
tflint --recursive
checkov -d stacks/environment --var-file ../../environments/dev.tfvars --skip-check "$(cat ../checkov-skips-dev.txt)"
checkov -d stacks/environment --var-file ../../environments/production.tfvars
terraform -chdir=stacks/environment test -test-directory=../../tests
cfn-lint ../bootstrap/foundation.yml
```

- Mocked providers arrived in Terraform 1.7; they need no credentials, return the real provider's schema and invent
  computed values **[docs: developer.hashicorp.com/terraform/language/tests/mocking]**. That a run with
  `command = plan` under `mock_provider "aws" {}` gives values the assertions can read was not confirmed
  **[unverified]**; PR 5's first test settles it, and falls back to `command = apply` under the mock, which creates
  nothing real.
- The command lines above are a sketch **[unverified]**: flags and paths are fixed by PR 5 against the tools' help.
- A skip in the policy scan is one line with its check id and the decision that allows it. Production has no skip
  file; a production finding is fixed or the decision is changed.
- `deploy.yml`'s classifier must learn `infra/` and the two new workflows, or an `infra/`-only PR runs the whole
  .NET build **[repo: `.github/workflows/deploy.yml`, the "Classify changed files" step]**.

## Running the development environment

`AWS development` (`.github/workflows/aws-dev.yml`), started by hand with an `action`:

| Action | Does | Environment |
|---|---|---|
| `plan` | `terraform plan`, printed as a summary | `aws-dev` |
| `up` | Build and push the image if its tag is missing; apply; run `prepare`; roll the service; check | `aws-dev` |
| `check` | `/health` for the commit, `/health/ready`, `check-deploy.js`, `smoke.js` with `SMOKE_STRICT=1` | `aws-dev` |
| `destroy` | `terraform destroy`; then list by tag and fail if anything is left | `aws-dev` |
| (nightly) | `destroy` when the environment exists and `AWS_DEV_KEEP_UNTIL` is not a later date | `aws-dev-teardown` |

**Run logs are public, because the repository is.** A run prints the plan as a summary only (resource addresses and
actions, from the plan's JSON), never the full plan; it masks the account id, role ARN, bucket names, repository URI
and database endpoint with `::add-mask::` before any step can print them; it uploads no plan, state or log bundle.
A step that prints the token's `sub` prints that one claim.

Every `aws-dev` run waits for the owner's approval. The checks take the site from `DEMO_BASE_URL` and the commit
from `EXPECTED_REVISION` **[repo: `scripts/demo-browser/check-deploy.js`, `scripts/demo-browser/lib.js`]**. A first
build takes about a quarter of an hour, most of it the database **[unverified]**.

`deploy-app.sh`, in order: `aws ecs run-task` for `prepare` and wait for it to stop; read its exit code and fail on
anything but 0, printing the task's log group and stream; `aws ecs update-service` to the new revision with the
values file's count; `aws ecs wait services-stable`; the deployment circuit breaker with rollback is on in the
service, so a revision that never answers is rolled back by ECS **[unverified]**. Then the checks. Because the
target group checks only liveness, ECS does not notice a revision that answers but cannot reach its database or
fails the visitor check: **when a check after the roll fails, the script updates the service back to the revision
it recorded before the roll, waits until that is stable, and exits non-zero** (D27).

`check-destroyed.sh` lists by tag after a destroy and ignores what is known to linger: a KMS key pending deletion,
inactive task definitions, and anything the tagging API still lists that the service's own API no longer finds
**[unverified]**.

## CJIS evidence by resource

What each piece lets the vendor show an auditor. Control ids are the CJIS Security Policy v6.1 ids as digested in
`.claude/skills/ncic-cjis/references/cjis-security-policy.md` **[repo]**; that a given resource *satisfies* a control
is this file's reading, not the policy's, and the agency and the state CJIS authority decide **[unverified]** for the
whole column. "Dev" says whether the development setting has the piece, so nobody cites the development build as
evidence it does not give.

| Resource | Controls it supports | The evidence | Dev |
|---|---|---|---|
| VPC, private subnets, security groups that admit only the tier in front | SC-7, SC-7(5) | The module and its plan; the `both` test | Partly: public subnets |
| Load balancer as the only public entry; port 80 redirects | SC-7, SC-7(3) | The listener and security group resources | Yes |
| ACM certificate and the listener's TLS policy | SC-8, SC-8(1), SC-13, SC-17, SC-23 | The policy name in the values file | Yes; the FIPS policy in production only |
| AWS WAF | SC-5, SI-10 (in part) | The web ACL and its association | No |
| RDS encryption with KMS, forced TLS, `VerifyFull` | SC-28, SC-28(1), SC-8 | Instance and parameter group settings; the connection string's shape | Yes |
| RDS Multi-AZ, point-in-time recovery, final snapshot | CP-9, CP-10, CP-10(2) | Instance settings; a restore drill is 1.6's | No |
| Backups copied to another account | CP-6, CP-9(8) | 1.6 | No |
| S3 buckets: encrypted, public access blocked, TLS only, versioned | SC-28, SC-28(1), SI-7 (in part) | Bucket resources and policies | Yes |
| KMS keys and their policies | SC-12, SC-13 | Key policies: who may use and who may administer each key. Whose control SC-12 requires is 1.6's question | One shared key |
| Region pinned, other regions denied to the roles | SC-28 (location of CJI) | The role policies | Yes |
| Secrets Manager, no secret in code, state or logs | IA-5, SC-28 | The task definition's secret references; the scan for secrets in values files | Yes |
| GitHub OIDC, no stored key, one role per environment, boundary | AC-2, AC-6, IA-5, CM-5 | The foundation template; CloudTrail's `AssumeRoleWithWebIdentity` events | Yes |
| No shell on anything: Fargate, no ECS Exec, no SSH | AC-17, MA-4 | The task definition and service settings | Yes |
| Terraform in git, changes by reviewed pull request, plan approved before apply | CM-2, CM-2(2), CM-2(3), CM-3, CM-3(2), CM-5 | Repository history; the workflow runs and their approvals | Yes |
| Tags on every resource; one stack per environment | CM-8, CM-8(1) | The state and the tag listing | Yes |
| ECR scan on push, immutable tags | RA-5, SI-2, SI-7 | Scan findings per image digest | Yes |
| CloudTrail trail | AU-2, AU-12, AU-9 (of infrastructure events; the application's audit trail is roadmap 1.4) | The trail and its bucket policy | Yes, in the same account; a separate log account is 1.6's |
| CloudWatch log groups with retention | AU-4, AU-11, SI-4 | Retention settings | 7 days |
| Alarms to a person | SI-4, SI-4(5), AU-5 (in part), CA-7 | Alarm resources; the SNS subscription | Yes, four alarms |
| GuardDuty, AWS Config, Security Hub | SI-4, SI-4(2), CA-7, CM-6 | Findings and conformance history | No |
| ClamAV container | SI-3 | Scan status on each attachment (1.8 D18) | No |

What no resource gives: the Security Addendum, personnel screening, training, incident response, the weekly audit
review. `agency-readiness.md`, "Procedural, not software".

## GovCloud differences

Where staging and production run is not decided (the specification, "How this relates to GovCloud"). All of this is
**[unverified]** and is checked when 1.6 starts, against AWS's "Services in AWS GovCloud (US) Regions" pages:

- GovCloud is another partition (`aws-us-gov`): separate accounts, sign-in, ARNs and endpoints. Nothing is shared
  with a commercial account, so it gets its own foundation stack, state bucket, roles and repository.
- GitHub OIDC federation to a GovCloud role is expected to work as in commercial, with the partition's STS audience.
- Fargate Spot may not be offered; the production values use on-demand anyway.
- Public DNS zones may not be available in the partition; the zone would then stay in a commercial account and point
  at the GovCloud load balancer.
- Service coverage (GuardDuty features, Security Hub standards, WAF managed rule groups) differs by region.
- AWS's CJIS page and public-sector posts say CJIS workloads can run in its US commercial regions as well as
  GovCloud, with customer-managed encryption; that FIPS endpoints are required for CJI in transit and are offered in
  both partitions; and that no central body certifies a cloud for CJIS **[docs: aws.amazon.com/compliance/cjis/]**.
  A provider's statement is not an approval (`agency-readiness.md`, "Hosting and CJIS"). Production sets the SDK's
  FIPS endpoint switch and the load balancer's FIPS policy by variable.

## Unit prices

For the cost table in the specification. US list prices; check each in the AWS pricing calculator for `us-east-2`
before owner step A.

| Thing | Price | Mark |
|---|---|---|
| Application Load Balancer | $0.0225 an hour plus $0.008 per LCU-hour | **[docs: aws.amazon.com/elasticloadbalancing/pricing/]** (the page's N. Virginia examples) |
| Public IPv4 address | $0.005 an hour each; a load balancer in two zones holds two | **[docs: an AWS networking blog post of 2023]**; current rate **[unverified]** |
| Fargate, 0.5 vCPU and 1 GB | About $0.025 an hour on demand; Spot about a third of that | **[unverified]** |
| `db.t4g.micro`, single zone | About $0.016 an hour; gp3 storage about $0.115 per GB-month | **[unverified]** |
| Secrets Manager | $0.40 per secret per month | **[unverified]** |
| KMS customer key | $1 a month; nothing while pending deletion | **[unverified]** |
| NAT gateway | About $0.045 an hour plus data: more than $32 a month each | **[unverified]** |
| Route 53 public zone | $0.50 a month | **[unverified]** |
| CloudTrail, first copy of management events; AWS Budgets alerts | No charge | **[unverified]** |

## Traps

- **A default ECS roll runs two tasks.** Minimum healthy 100% and maximum 200% **[unverified]** start the new task
  while the old one serves; until PR 8a that is two of every worker on one database (D13).
- **`aws:RequestedRegion` is `us-east-1` for global services** (IAM, Route 53, STS's global endpoint) **[unverified]**,
  so a region deny must exempt them.
- **`CREATE ROLE` and `ALTER ROLE ... PASSWORD` take no bind parameter** **[unverified]**, and a statement that fails
  can be written to the server's log, which on RDS can be shipped to CloudWatch. Send a SCRAM-SHA-256 verifier
  computed in the process as the password literal (D19); PostgreSQL stores a verifier given in that form as it is
  **[unverified]**.
- **The locale column of `pg_database` is `daticulocale` on PostgreSQL 15 and 16 and `datlocale` from 17**
  **[repo: `Infrastructure.IntegrationTests/Postgres/PostgresBehaviorTests.cs`, `TheDatabase_SortsWithTheEnUsIcuCollation`]**:
  read it as that test does.
- **A task does not start when a secret key its definition names is missing** **[unverified]** (D25).
- **A secret scheduled for deletion blocks its own name.** Destroy and rebuild within the recovery window fails
  unless development deletes with a window of zero **[unverified]**.
- **A versioned bucket does not delete** without `force_destroy` (development only) or an emptied bucket.
- **A KMS key is not deleted, only scheduled** (seven days at least); each build makes a new key and an alias. An
  alias is deleted at once, so the name is free **[unverified]**.
- **`CREATE DATABASE` on RDS takes the server's locale**, not ICU `en-US` (D16)
  **[repo: `Shared.Infrastructure/Persistence/PostgresDatabaseStartup.cs`, `CreateOrMigrateAsync` creates through EF with no locale; `deploy/aws/docker-compose.yml` sets ICU at `initdb`]**.
  That RDS for PostgreSQL 16 accepts `LOCALE_PROVIDER icu` on `CREATE DATABASE` is **[unverified]**.
- **EF Core locks migrations, nothing else.** Since EF Core 9, `Migrate` takes a database-wide lock, and Microsoft
  still recommends applying migrations at deployment **[docs: learn.microsoft.com/ef/core/managing-schemas/migrations/applying]**.
  The data steps and the seeder that follow it at start-up have no lock **[repo: `Modules.Records.UI/Program.cs`]**.
- **Forwarded headers are trusted from anyone.** The image runs with `ASPNETCORE_FORWARDEDHEADERS_ENABLED`
  **[repo: `deploy/aws/docker-compose.yml`]**, which in ASP.NET Core clears the known-proxy list **[unverified]**. The
  task's security group admitting only the load balancer is therefore what makes the client address, and the
  limits on wrong sign-in tries keyed on it **[repo: `Shared.Infrastructure/Identity/SignInThrottle.cs`]**, trustworthy.
- **The load balancer's stickiness cookie** (`AWSALB`) is the balancer's, not the application's; it carries no
  identity. List it wherever cookies are listed.
- **Data Protection warns at start that keys are not encrypted by the application.** In S3 they are encrypted by
  the bucket's KMS key; the warning is expected. New keys activate after a delay so every task has read them
  **[unverified]**.
- **A custom key store is an `IXmlRepository`** (two methods) **[unverified]**; Microsoft documents database, Redis
  and Azure stores and `ProtectKeysWith*` **[docs: learn.microsoft.com/aspnet/core/security/data-protection/implementation/key-storage-providers]**.
- **The .NET runtime image has no `curl`**, so a container-level health command cannot call `/health/live`
  **[unverified]**; health is the target group's check.
- **ECS sets the task's region variable** on Fargate **[unverified]**; the values file sets `AWS_REGION` anyway.

## Not verified

The marks above, gathered for whoever does the first build. Every **[docs]** mark is a search's report of a page, not
a reading of it. Before PR 5: mocked `plan` assertions; the requested region of global services. Before PR 6:
write-only secret arguments and ephemeral values in the pinned versions; RDS-managed master passwords; ICU on RDS;
Npgsql's certificate options; JSON-key injection of secrets. Before owner step A: every price. During PR 7: the
token's `sub`; build time; the circuit breaker's rollback; that nothing tagged is left after a destroy. For 1.6: every
line of "GovCloud differences" and the reading of each control.
