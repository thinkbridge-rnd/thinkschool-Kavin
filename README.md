# Thinkschool Apprentice Software Engineer Workspace

A professional assessment and learning workspace for the six-week Thinkschool
Apprentice Software Engineer program at thinkbridge. This repository supports
focused delivery, honest progress tracking, code review, and independent learning.

## Training objectives

- Translate assessment requirements into small, verifiable implementation plans.
- Build maintainable, secure software using SOLID, Clean Code, and architecture
  appropriate to the assessment—not unnecessary layers or abstractions.
- Develop practical backend, frontend, database, testing, and debugging skills.
- Use Git and GitHub for traceable changes and constructive code review.
- Explain, modify, and reproduce solutions independently rather than rely on AI.

## Technology stack

| Area | Technologies |
| --- | --- |
| Backend | C#, .NET 10, ASP.NET Core, Entity Framework Core |
| Data | SQL; database engine specified by each assessment |
| Frontend | TypeScript, Angular |
| Collaboration | Git, GitHub |
| Learning assistance | Claude Code and GitHub Copilot, only where policy permits |

These are intended technologies, not installed dependencies. Select compatible
framework, SDK, database, and Node.js versions when an actual assessment requires
them; record the exact prerequisites with that assessment.

## Repository structure

```text
README.md                         Workspace overview and validation guidance
CLAUDE.md                         Claude Code mentoring and delivery guidance
DAILY_PROGRESS.md                 Six-week tracker and reusable daily record
LEARNING_NOTES.md                 Concepts, examples, mistakes, and revision
.editorconfig                     Shared formatting and C# naming conventions
.gitignore                        Build output, local files, and secret exclusions
.github/
  copilot-instructions.md         Copilot mentoring and independent review guidance
  pull_request_template.md        Assessment review and evidence checklist
```

No sample application, assessment implementation, or speculative architecture is
included. Add code, folders, dependencies, and tooling only when actual assessment
requirements justify them.

## Working agreement

Both AI assistants and the learner follow:

**Understand → Analyze → Plan → Implement → Test → Review → Explain → Submit → Practice**

Read the assessment and thinkbridge AI usage policies first. If requirements or
permitted assistance are unclear, ask the trainer before proceeding. Company
instructions and assessment restrictions take precedence over workspace defaults.
Do not upload credentials, confidential company information, or restricted
assessment materials to AI tools or commit them to Git.

Keep changes focused, preserve existing behavior, avoid unnecessary dependencies,
and verify all generated code. Never invent test results, commits, or assessment
completion. Submit changes through a pull request for human review; do not merge
automatically.

## Daily assessment tracking

Use [DAILY_PROGRESS.md](DAILY_PROGRESS.md) for each training day's requirements,
completed and pending tasks, debugging record, and actual verification evidence.
Use [LEARNING_NOTES.md](LEARNING_NOTES.md) for reusable knowledge and revision.
Only mark work complete when the required evidence exists; record trainer
acceptance separately from implementation completion.

## Build and testing

**Current state:** documentation and configuration only. There is no solution,
application, package manifest, test suite, or application CI workflow. Application
builds and tests are **not applicable** at this stage.

For this setup, review Markdown links and content, run `git diff --check`, and
check ignore behavior with `git check-ignore -v --no-index <local-file-path>`.
An editor with EditorConfig support can apply the formatting defaults.

When an assessment adds executable code, document exact project paths,
prerequisites, configuration, and existing scripts before running commands.
Typical .NET commands, run from the documented solution/project directory, are:

```sh
dotnet restore
dotnet build --no-restore
dotnet test --no-build
```

Use the assessment's test project and configuration; a build without test
discovery is not test evidence. For an Angular project, use its committed package
manager lockfile and defined package scripts. For example, use `npm ci` only with
a committed npm lockfile, then `npm run build` or `npm test` only if those scripts
exist. Run linting only when configured. Never create infrastructure solely to
claim a passing check.

Record each actual command, working directory, result, and any unrun checks in
the daily record and pull request. Never place real secrets in tracked
configuration; use approved local secret storage. Ignore rules are a safety net,
not a secret scanner, and do not protect files already tracked by Git.
