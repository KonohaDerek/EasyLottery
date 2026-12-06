# Agent instructions

Read [`.agent/INSTRUCTIONS.md`](.agent/INSTRUCTIONS.md) before starting repository work.

<!-- personal-aaw:start -->
## Shared personal development workflow

Read `.agents/personal-workflow-overlay.md` first: it is this project's development flow
and wins where the shared workflow below or any other workflow file conflicts with it.
For shared checks and evidence, also read `.agents/skills/ai-agent-workflow/SKILL.md`.
The pinned, checksum-verified workflow source is
`~/.local/share/ai-agent-workflow/releases/v2.2.0/` (KonohaDerek/ai-agent-workflow release v2.2.0).
Read that release's `AGENTS.md`, `routing/policy.json`, and the current-phase skill
under its `.agents/skills/`; paths in the shared skill refer to that release,
not to this application repository. Run shared `aaw` commands with that release's
`scripts` on PYTHONPATH. Never substitute a dirty development checkout for the release.
If the pinned release is unavailable, report it as missing and keep following the
overlay's flow; never invent successful checks.

Keep all existing repository/product instructions. The shared workflow supplements
rather than replaces them. User authorization and stricter safety/project constraints
still apply. A plan, issue, or panel does not authorize unrelated external actions.

- Before substantive implementation, identify the issue/task and create a dedicated
  branch and separate git worktree. Inspect the base revision and working tree first.
  Do not implement directly on main/master or move/reset/clean someone else's changes.
  Existing dirty or active work stays untouched until a safe, authorized handoff exists.
- Follow repository-specific design/OpenSpec and test requirements. Record exact
  commands, passed/failed/not-run results, and the revision tested. Keep code complete,
  PR merged, deployed, and user-accepted as separate states.
- Open a normal **Ready for review** PR, not a Draft, unless the user explicitly
  requests a draft. Do not silently skip the PR step: report the concrete blocker
  or the PR URL. Merge only through the overlay's merge gate; never publish a
  release or deploy without the user's explicit approval.
- When assigning implementation work, keep the assignment and its worktree/branch,
  issue, validation and PR evidence in the project's conversation. Herdr Spaces/panels
  are visibility surfaces, not a replacement for Git isolation or permission checks.
- After a merge, the flow deletes that task's own worktree and its local and remote
  branches automatically, once they are checked to be merged and to hold no
  uncommitted or unpushed work. Never delete a dirty, unverified or orphaned
  worktree or branch, an unpushed commit, or anything else without the user's decision.

This is instruction-based integration, not an enforcement hook.

Also read `.agents/personal-workflow-overlay.md`: it defines this project's development flow and overrides the shared workflow's generic defaults where they conflict.
<!-- personal-aaw:end -->
