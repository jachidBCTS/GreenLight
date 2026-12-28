# Greenlight (code name SchoolFlow) — start here

School workflow app: staff fill in forms, requests go through approvals/tasks, some go to the
Freshservice help desk. ASP.NET Core 10 (LTS) Razor Pages, EF Core (SQL Server in production, SQLite in
dev/tests), Entra sign-in, Graph email. Rule-based only — **no AI in workflows** (owner's choice).
Shown to people as **Greenlight**; code, namespaces, IIS site/app pool/folder stay "SchoolFlow".

**Detailed notes: `docs/NOTES.md`** (how each feature works, owner decisions with dates, what is
unverified, open items). Search it for the topic at hand (`grep -n "Locations" docs/NOTES.md`)
instead of reading it whole. Add new decisions there, not here. `README.md` is for site admins.

## Layout and commands

```
src/SchoolFlow.Core    formulas, form logic (FormEvaluator), workflow engine, checker, Freshservice client
src/SchoolFlow.Web     Razor Pages, API controllers, EF Core + migrations (Sqlite and SqlServer), wwwroot js/css
tests/SchoolFlow.Tests xUnit      tests/e2e/run.js  Playwright browser test (fresh SQLite db; areas/ one file per area)
deploy/                Install/Update scripts, SQL, templates      docs/DEPLOY-IIS.md  server guide
```

- `dotnet test` must stay green. Browser test: run the app in Development with
  `Freshservice__WebhookSecret=test-secret-1234567890`, `PdfExport__BrowserPath=/opt/pw-browsers/chromium`,
  `PdfExport__SiteUrl=<app url>` and a new SQLite file (`Database__ConnectionString`), then
  `node tests/e2e/run.js <out-dir> <app url>` (seeded workflow IDs 1–5 must stay stable; areas share state, so it always runs all of them).
- Entity change → migration for **both** engines (`--context SqliteAppDbContext` /
  `SqlServerAppDbContext`, output `Migrations/Sqlite|SqlServer`); `MigrationTests` checks they agree.
- CI (`.github/workflows/build.yml`) tests on Windows, starts the package under real IIS, then
  uploads the ready-to-install update package as a run artifact.

## Rules that matter

- CSP `script-src 'self'`: no inline scripts/styles-in-JS; build DOM with `SF.h`, never `innerHTML` with data.
- API controllers: `[AutoValidateAntiforgeryToken]`; all access checks through `AccessService`; things a
  person may not touch return 404. Never trust the browser for identity, lists or read-only values.
- Formulas run **on the server only** (`FormEvaluator`); no JS copy of the engine.
- All run state changes go through `RunService`; keep `run.Version++` on every save.
- Links to a request: `run.Url` (random code, #163), never the number; handlers take `[RunCode] int id`.
- Reserved formula names: see `DefinitionValidator.Reserved` (mirrored in `builder.js`).
- Student data: only the ID is stored; access per person; see NOTES before touching it.
- **The repo is public** (owner, Dec 4, 2026): never commit real people's names or email addresses (staff,
  students) — not in templates, examples, tests or notes. Templates use `[Team name]`; examples use made-up names.
- Phones: list tables `class="table stack"` + `data-label`; grid tracks `minmax(0, 1fr)`.
- Owner's UI taste: fold-out sections, tight spacing, instructions behind ⓘ tips, suggestion lists
  under the box. Look: design direction B ("Bold"), see NOTES "Look".

## Working with the owner

- School IT admin, not a .NET developer, follows from a phone: plain language, say what was and was
  not verified. Site is in **testing mode** (data may be cleared; help scrap test data at go-live).
- Ask before big features. Owner's email is private — never send it to outside services.
- **Change queue** (owner, Nov 23, 2026): new requests go into `docs/QUEUE.md` as numbered items —
  reply in one line ("Added as #N"), don't start them, don't run tests. On **"start making the
  changes"**, do all open items as one batch. **Show the queue** (owner, Dec 2, 2026): every "Added as #N"
  reply also lists all open items (number + short title, one line each); at the start of a session, list
  them too; when a batch is pushed, end with "Queue is clear" (or what is still open). Questions, quick answers and urgent fixes are done at once.
- **Always start from the newest branch** (owner, Dec 16, 2026): `.claude/hooks/session-start.sh` fetches and
  fast-forwards the work branch at session start and prints what it did. Before reading `docs/QUEUE.md`, check that
  line; if it says it could not update, run `git fetch origin claude/school-agentic-workflow-5wdvee` and compare first.
  The repository is now `jachidBCTS/GreenLight` (old name `legendary-octo-umbrella` redirects).
- **Keep usage low** (owner, Nov 22, 2026): batch work; run the full unit + browser tests and
  screenshots **once per batch** before pushing (not after every small edit); read only the parts of
  files and notes you need; suggest a fresh session when the topic changes.
  **Clear after each batch** (owner, Dec 6, 2026): when a batch is pushed, end the report with a reminder to
  `/clear` (queue, NOTES and CLAUDE.md carry the state). Send quick how-to questions to the "Questions" session.
  Only look at screenshots of screens the batch changed.
- **Ponytail plugin** (owner, Nov 24, 2026): enabled in `.claude/settings.json`, pinned to v5.3.3 after a
  review of its hooks (no network unless a webhook is set — never set one). Decline its status-line offer.
  Project rules here still win (tests, security, owner's UI taste). Off: set it to false there.
- **Claude Docs** (owner, Nov 24, 2026): `.claude/settings.json` allows every Claude Docs tool without asking
  (`mcp__Claude_Docs`), so docs can be read and updated freely. Remove that line to ask again.
- GitHub repo: **`jachidBCTS/GreenLight`** (renamed from `legendary-octo-umbrella`, Dec 11, 2026; old URLs redirect, but
  `gh api` calls must use the new name — attach it with `add_repo` if a session only has the old one).
- Develop on `claude/school-agentic-workflow-5wdvee`. PR #1 was merged into `main` on Nov 29, 2026, so
  `main` holds everything. CI builds only for pull requests and pushes to `main`: a push to the work
  branch alone makes no update package. **Each batch: push, then open a new PR from
  this branch into `main`** (owner, Nov 29, 2026); its CI run makes the update package. **The owner merges
  the PR themselves** — don't merge it unless they ask (Dec 4, 2026: they may ask when away from their PC). When
  reporting a batch, skip how-to-merge/where-to-download/install steps — the owner knows them (Dec 4, 2026). Notes-only pushes need no PR. Don't watch or report CI runs — the owner checks GitHub Actions
  themselves (Nov 23, 2026). Build a zip only when asked.
