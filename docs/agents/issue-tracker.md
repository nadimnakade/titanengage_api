# Issue tracker: Local Markdown

Issues and specs for this repo live as Markdown files in `.scratch/`.

## Conventions

- One feature per directory: `.scratch/<feature-slug>/`
- The spec is `.scratch/<feature-slug>/spec.md`
- Implementation issues are one file per ticket at `.scratch/<feature-slug>/issues/<NN>-<slug>.md`, numbered from `01`
- Triage state is recorded as a `Status:` line near the top of each issue file (see `triage-labels.md` for the role strings)
- Comments and conversation history append under a `## Comments` heading

## When a skill says "publish to the issue tracker"

Create a new file under `.scratch/<feature-slug>/`, creating the directory if needed.

## When a skill says "fetch the relevant ticket"

Read the file at the referenced path. The user will normally pass the path or issue number.

## Wayfinding operations

- Map: `.scratch/<effort>/map.md` for Notes, Decisions-so-far, and Fog.
- Child ticket: `.scratch/<effort>/issues/NN-<slug>.md`, numbered from `01`, with the question in the body. `Type:` records `research`, `prototype`, `grilling`, or `task`; `Status:` records `claimed` or `resolved`.
- Blocking: `Blocked by: NN, NN` near the top. A ticket is unblocked when every listed ticket is `resolved`.
- Frontier: scan the effort's issues for tickets that are open, unblocked, and unclaimed; first by number wins.
- Claim: set `Status: claimed` and save before work.
- Resolve: append an `## Answer`, set `Status: resolved`, then add a context pointer with a gist and link to Decisions-so-far in `map.md`.
