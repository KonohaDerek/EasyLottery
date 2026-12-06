# Personal project development flow

This is the development flow for the user's personal projects (decided
2026-12-06). It is the same in every personal repo that carries this file.
The executable version is the herdr-flow skill
(`~/.claude/skills/herdr-flow/SKILL.md`). If this policy and that skill
disagree, follow the stricter rule and open a follow-up issue for the mismatch.
Company projects, company machines, credentials and content, and Bitfinex
canonical Git remain excluded; nothing from them enters a personal repo.

## Precedence

This file wins over every other workflow text the repo points to where they
conflict. That covers the shared ai-agent-workflow bundle and its skill
(confirm mode, round caps, a human final merge decision, itemized deletion
approval, model-tier routing, proposal-only issues) and any repo-local
workflow, routing or state file (a required routing service, model tiers, an
OpenSpec size threshold, a session final-response gate, an old task snapshot).

These still bind and are never bypassed: the repo's own verification levels
and checks, data and safety rules, branch protection, required checks, and
platform, system and security rules. A database migration, a security change,
or any change the repo marks high-risk needs the user's explicit approval
before merge; the orchestrator escalates it instead of merging.

The authority in this file covers only this repository's issues, branches and
PRs. It grants nothing outside the repository: no global or account setting,
no other repository, no external service.

## Lifecycle

clarify the requirement → plan from two angles → OpenSpec → split into tickets
→ build in a worktree → evidence PR → review and fix → merge → retro.

- **Clarify.** Settle what the code or issue can settle and write down how.
  An issue that asks the user to decide, or needs accounts, credentials, keys,
  payment setup or someone else's approval, is skipped and left alone. A
  question only the user can settle mid-task (product direction, a breaking
  change, cost, a security tradeoff) is escalated, not guessed.
- **Plan.** Roles are fixed. Claude (architect) and Codex (skeptic) plan
  independently; the orchestrator merges the two plans by evidence.
- **OpenSpec.** Every repo uses OpenSpec for every task. Where `openspec/` is
  missing, initialize it as its own commit. Each task is an OpenSpec change
  that passes `openspec validate <change> --strict`.
- **Tickets.** Work larger than one reviewable PR is split into tickets; each
  extra ticket becomes an issue that starts with `Part of #<n>`.
- **Build.** Claude implements, on its own branch in a git worktree from the
  default branch, under the repo's `.worktree/<name>` (the user's preference)
  unless the repo names another location. Never push to the default branch,
  never force-push.

## Issues and evidence

- Issues are opened automatically from requests and for follow-ups. They are
  plain issues, not proposal-only issues.
- The implementation report (changes, self-review, checks and e2e commands with
  results, pending device tests) goes on the issue.
- The PR is a ready evidence PR: scope and OpenSpec change, exact commands and
  outcomes, risks, rollback, compatibility and security impact.
- Review results and fix reports go on the PR.

## Review

- Codex and Claude each independently review the same PR head commit. A
  review is bound to that full SHA; a review of another SHA does not count.
- The implementing session never reviews its own work. One provider cannot
  stand in for the other.
- The orchestrator rules on every finding. The fix report records each one as
  fixed, ruled not-fixed with the reason, or moved to a linked follow-up issue;
  a blocking finding is unresolved until one of these is recorded.
  Non-blocking findings listed by the approving reviews of the last round go
  into the retro or a follow-up issue; they do not hold the merge.
- A fix is a new head commit and the next round. At most 3 rounds; if both
  reviews still do not approve, escalate to the user.

## Merge and close-out

Merge without asking only when all of these hold:

- both reviews of the last round approve the current head SHA;
- the PR head is still that SHA;
- CI is green, with no failing or pending check;
- the PR is mergeable, no blocking finding is unresolved, and the change is
  not one that needs the user's explicit approval (see Precedence).

A required human approval or other branch protection is escalated, never
bypassed. After the merge, the task's own worktree and its local and remote
branches are deleted automatically, once they are checked to be merged and to
hold no uncommitted or unpushed work. Never delete a dirty, unverified or
orphaned worktree or branch, an unpushed commit, or anything else without the
user's decision. That verified cleanup is not a destructive operation under a
repo's safety rules; a branch of a PR closed without merging is kept. A retro is written and posted on the issue, and the issue is
closed automatically. A change to the workflow itself becomes a follow-up issue.

## Always

- Publishing a release and deploying always need the user's explicit approval.
- Never fabricate reviews, approvals or check results. Record failed and
  not-run checks as such; an unavailable reviewer leaves the review incomplete.
