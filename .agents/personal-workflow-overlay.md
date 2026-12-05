# Personal project development flow

This is the development flow for the user's personal projects (decided
2026-12-06). It is the same in every personal repo that carries this file.
The executable version is the herdr-flow skill
(`~/.claude/skills/herdr-flow/SKILL.md`); this policy and that skill must agree.
Company projects and Bitfinex canonical Git remain excluded.

## Precedence

This overlay replaces the generic defaults of the shared ai-agent-workflow
bundle where they conflict: confirm mode, its round caps, the human final
merge decision, itemized deletion approval, and release-based role routing.
Project-specific stricter checks, data and safety rules, branch protection,
required checks, and platform, system and security rules still apply and are
never bypassed.

## Lifecycle

clarify the requirement → plan from two angles → OpenSpec → split into tickets
→ build in a worktree → evidence PR → review and fix → merge → retro.

- **Clarify.** Settle what the code or issue can settle and write down how.
  What only the user can decide (product direction, a breaking change, cost, a
  security tradeoff, accounts or credentials) is escalated, not guessed.
- **Plan.** Roles are fixed. Claude (architect) and Codex (skeptic) plan
  independently; the orchestrator merges the two plans by evidence.
- **OpenSpec.** Every repo uses OpenSpec. Where `openspec/` is missing,
  initialize it as its own commit. Each task is an OpenSpec change that passes
  `openspec validate <change> --strict`.
- **Tickets.** Work larger than one reviewable PR is split into tickets; each
  extra ticket becomes an issue that starts with `Part of #<n>`.
- **Build.** Claude implements, on its own branch in a git worktree from the
  default branch. Never push to the default branch, never force-push.

## Issues and evidence

- Issues are opened automatically from requests and for follow-ups. They are
  plain issues, not proposal-only issues.
- The implementation report (changes, self-review, checks and e2e commands with
  results, pending device tests) goes on the issue.
- The PR is a ready evidence PR: scope and OpenSpec change, exact commands and
  outcomes, risks, rollback, compatibility and security impact.
- Review results go on the PR.

## Review

- Codex and Claude each independently review the same PR head commit. A
  review is bound to that full SHA; a review of another SHA does not count.
- The implementing session never reviews its own work. One provider cannot
  stand in for the other.
- Every finding is fixed, or the orchestrator rules it not-fixed and writes the
  reason, or it becomes a follow-up issue linked from the PR.
- A fix is a new head commit and the next round. At most 3 rounds; if both
  reviews still do not approve, escalate to the user.

## Merge and close-out

Merge without asking only when all of these hold:

- both reviews of the last round approve the current head SHA;
- the PR head is still that SHA;
- CI is green, with no failing or pending check;
- the PR is mergeable and no finding is unresolved.

A required human approval or other branch protection is escalated, never
bypassed. After the merge, the task's worktree and its local and remote
branches are deleted automatically. Deleting anything else still needs the
user's decision. A retro is written and posted on the issue, and the issue is
closed automatically. A change to the workflow itself becomes a follow-up issue.

## Always

- Publishing a release and deploying always need the user's explicit approval.
- Never fabricate reviews, approvals or check results. Record failed and
  not-run checks as such; an unavailable reviewer leaves the review incomplete.
