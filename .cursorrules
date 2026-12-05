<!-- helvety-core-pointer:v1 -->
# Helvety Core is the source of truth

This repository contains **no Helvety agent rules**. All agent, Cursor, Claude, Copilot,
Gemini, Windsurf, and Cline guidance lives in the private `Helvety-by-Rubin/Core` repository.

**Repo key:** `helvety.screentools`

## Resolve Core (first match wins)

Run from the repository root:

1. Sibling checkout: `../Core`
2. Environment variable `HELVETY_CORE` pointing at a Core checkout
3. Authenticated GitHub CLI:

   ```bash
   gh repo clone Helvety-by-Rubin/Core "${TMPDIR:-/tmp}/helvety-core"
   ```

   or fetch a single file:

   ```bash
   gh api repos/Helvety-by-Rubin/Core/contents/AGENTS.md -H "Accept: application/vnd.github.raw"
   ```

4. If none works: stop and tell the user you cannot read Helvety Core. Do not invent Helvety
   rules.

## Then read, in order

1. `AGENTS.md`
2. `manifest.json`
3. `repos/helvety.screentools.md` (if it exists)
4. Every document `AGENTS.md` marks as required.

## Boundaries

This file is navigation only. Do not add rule content to this repository; durable rules belong
in Core. If Core is unreachable, stop and ask the user instead of guessing.