# Handover: building R4

This folder moves the work to another machine. It is not part of the product: delete it before `build-r4` is merged.

## Where things stand

| Task | State |
|---|---|
| 1 Definitions, 2 Version rules, 3 Model and writer, 4 Reader and validator | Done and reviewed |
| 5 English: subjects and simple parameters | Done and reviewed, after one round of fixes |
| 6 to 16 | Not started. Task 6 is next |
| 17 STU3, 18 R5 | Not in this run. Offer them when R4 is finished |

- Design: `docs/superpowers/specs/2026-12-15-hotsearch-design.md`. It is the authority when the plan is unclear.
- Plan: `docs/superpowers/plans/2026-12-15-hotsearch.md`.
- Ledger: `progress.md` in this folder. It has each finished task with its commits, rulings R1 onwards, the
  smaller review notes that wait for the final review, and the "Carry to Task N" lines.
- `task-N-brief.md` and `task-N-report.md` are the instructions and the result for each task so far.
  The section "How the parser is put together" in `task-5-report.md` is needed for tasks 6 to 13.

## Set up the other machine

1. Install the .NET 10 SDK (10.0.200 or later, see `global.json`), Git and the GitHub CLI, signed in as `Lumbridge`.
2. Clone and switch to the branch:

   ```powershell
   gh repo clone Lumbridge/hotsearch
   cd hotsearch
   git switch build-r4
   git config user.name "Lumbridge"
   git config user.email "20519043+Lumbridge@users.noreply.github.com"
   dotnet test HotSearch.slnx
   ```

   All 999 tests pass. The `git config` lines apply to this repository only and matter, because a clone does not
   carry them.
3. Install the `superpowers` plugin in Claude Code. The build uses its `subagent-driven-development` skill.
4. Put the notes where that skill looks for them, from the repository root:

   ```powershell
   New-Item -ItemType Directory -Force .superpowers\sdd\2026-12-15-hotsearch
   Copy-Item docs\superpowers\handover\*.md .superpowers\sdd\2026-12-15-hotsearch\ -Exclude HANDOVER.md
   ```

   `.superpowers/` is ignored by Git. From then on that copy of `progress.md` is the live one.

## Start the work again

Paste this into Claude Code in the repository folder:

> Read docs/superpowers/handover/HANDOVER.md and continue the build from the next unfinished task, using
> superpowers:subagent-driven-development with the plan docs/superpowers/plans/2026-12-15-hotsearch.md.

## How the work is done

- A fresh agent builds each task and a fresh reviewer checks it. The owner chose this ("Use an agent per task").
  Run tasks 6 to 16 without stopping between them, then do the final review of the whole branch.
- Models so far: the most capable tier for tasks 1, 4 and 5 and their reviews, and for the review of task 3. The middle
  tier for tasks 2 and 3, and for the review of task 2. Tasks 8, 9 and 13 need the most capable tier.
- Before each task, settle what its brief leaves open, write it in the ledger as a ruling, and put it in the
  instructions. The briefs for tasks 4 and 5 needed the most of this.
- Ask each reviewer of an English task to write its own phrases and run them from a throwaway console project outside
  the repository. The fault to look for is a confident query that does not mean what the text says.
- Read the `Global Constraints` in the plan. They bind every task.

## Agreed with the owner

- Nothing is merged to `main`, and no release is published, without asking first. `build-r4` was pushed for this
  handover only. Ask before any other push.
- Commit messages and pull requests have no attribution lines.
- The library is its own private repository.
- The order is R4 first, then STU3 and R5.

## Not carried over

- The chat itself, and the `.diff` files that reviewers read. They can be made again with the skill's
  `review-package` script.
- `dotnet run` on `tools/HotSearch.DataGen` is not needed. It downloads over 300 MB, and its output is committed.
