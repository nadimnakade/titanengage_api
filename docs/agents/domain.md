# Domain Docs

How the engineering skills consume this repo's domain documentation.

## Before exploring, read these

- `CONTEXT.md` at the repo root, when it exists.
- Relevant ADRs under `docs/adr/`, when they exist.

If either is absent, proceed silently. The domain-modeling skill creates these files when terms or decisions are resolved.

## Layout

This repo uses a single-context layout: one root `CONTEXT.md` and root `docs/adr/`.

## Use the glossary's vocabulary

Use terms defined in `CONTEXT.md` when naming domain concepts in issues, proposals, hypotheses, and tests. If a needed concept is missing, reconsider the term or note the gap for domain modeling.

## Flag ADR conflicts

If a proposal contradicts an existing ADR, identify the conflict explicitly.
