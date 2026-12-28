---
description: Save a concise handoff of this session for the next one
---

Overwrite `.claude/handoff.md` in the project root with a handoff for the next session. If the file exists, read it first, then replace all of it; do not append.

The next session starts with no memory of this one, so name exact files, functions, commands and errors. Use only what happened in this session, and say so where something is unfinished or untested. Leave out secrets and credentials.

Keep it under 250 words, with exactly these sections:

# Session Handoff

## Current Goal
What we are trying to achieve, in one or two sentences.

## Completed & Modified Files
What is done, with the path of each changed file and what changed in it.

## Key Decisions
Choices made and why, including approaches that were tried and rejected.

## Exact Next Step
The single next action, specific enough to start on immediately.

After writing the file, confirm in one line. Do no other work.

$ARGUMENTS
