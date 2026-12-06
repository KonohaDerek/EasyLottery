# EasyLottery agent instructions

## AI development workflow

The development flow is `.agents/personal-workflow-overlay.md` (referenced from `AGENTS.md`); it
wins where any file below conflicts with it. Before starting repository work, also read
`.agents/workflow.md` and `.agents/workflow.yaml` for this repository's own checks, verification
levels and safety rules. `.agents/state/current.md` is a pointer, not task state: a flow run keeps
its state in its run folder and its evidence on the issue and PR.

When a task needs programmable semantic judgment (for example AI routing, ranking, extraction,
verification, or uncertainty escalation), load the project-local `typesafe-ai` skill before
designing or implementing it. Read its live documentation before adding an API or SDK integration.

## Pull requests

- Create pull requests as **Ready for review** by default.
- Create a Draft pull request only when the user explicitly asks for a draft.
