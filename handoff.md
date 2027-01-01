# Handoff: SqlSense on Linux (SqlSense Studio)

Updated 2027-01-02.

## Where things stand

- **Direction:** the owner moved to Linux and chose a desktop app of their own, **SqlSense Studio** (`src/SqlSense.App`,
  C# + Avalonia 12, published as Native AOT, "light and performance"). The language server and Zed extension were
  built first, rejected, and removed from the repo. Don't propose LSP or editor-extension routes again unless asked.
  Entra ID sign-in is not wanted either.
- **Git:** `main` = `origin/main` = `a6fa8a4`, plus the commit that adds this file. `studio-features` (local) and
  `linux-studio` (local and on origin) are fully merged into `main` and can be deleted. No worktrees are left.
- **Installed on this machine:** SqlSense Studio (`~/.local/share/sqlsense-studio`, `~/.local/bin/sqlsense-studio`,
  launcher entry), built from `eb8606e`; the commits after it only touch tests. Its self-check passes:
  `keyring=ok formatted=True suggestions=1 list=shown first=SELECT accepted=True rendering=auto … objects=True`.
- **Tests at `a6fa8a4`:** 1033 engine, 59 shared library (`tests/SqlSense.Data.Tests`), 173 app. All pass.

## How the work is done

The owner wants a coordinator: split work among parallel subagents, each in its own git worktree; every piece of
subagent work is reviewed at high effort by a separate, fresh agent and all findings fixed before it is merged.
Website, user guides and the VSIX were out of scope for this round. Commit and push only when asked.

Lessons from this round:

- A review of a fix is as necessary as the review of the feature: most fix rounds introduced something.
- Tell reviewers to wait for their whole review pass before reporting; one reported early and missed two regressions.
- `/tmp` is a 12 GB RAM disk. Agents that copy the repo or build output into the scratchpad fill it, and then
  commands and tests fail with "No space left on device". Bulky scratch goes under the git-ignored `.artifacts/`.
- Agents running load experiments or Native AOT builds distort each other's timing measurements: say so in briefs.

## Machine setup

- .NET 10 SDK is in `~/.dotnet` and **not on PATH**:
  `export PATH=$HOME/.dotnet:$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1`
- No clang: Native AOT links with gcc, which `deploy/Build-App.sh` handles itself.
- Node and Rust were removed. Node 22+ is needed again only to regenerate the Vietnamese .docx guide.
- The checkout is on NTFS with CRLF files: plain `git status` shows dozens of false modifications.
  Use `git -c core.autocrlf=true status|add|diff|commit`.
- Git has no identity configured here. Commits are made with `-c user.name=… -c user.email=…` copied from
  `git log -1`. GitHub pushes work over HTTPS with the stored token.
- Saved connections: `~/.config/sqlsense/connections.json` (the owner's real connections; don't read the file aloud,
  don't connect to a server unless asked). App log: `~/.local/state/sqlsense/studio.log`.
- GNOME Keyring, not KWallet, owns the Secret Service here, so passwords land there.

## Commands

```sh
dotnet test tests/SqlSense.Core.Tests && dotnet test tests/SqlSense.Data.Tests && dotnet test tests/SqlSense.App.Tests
deploy/Build-App.sh --install            # tests, Native AOT publish to dist/, install + launcher entry
sqlsense-studio --screenshot /path/x.png # self-check of a published build: picture + one-line report (x.png.txt)
```

Don't start `sqlsense-studio` with unknown flags to "check" it: anything but `--screenshot <file>` opens the real
window. The self-check logs in to the default saved connection to load metadata (by design); it runs no query, moves
no password, and honours the rendering choice in `settings.json`.

## What was added after `097dce4`

- Results: sort (Shift+click for more columns), filter bar (Ctrl+F), copy cell, View value…, copy as INSERT, INSERT
  script in a new query, save as Excel/CSV, all results into one workbook (`Data/ResultExport`, `Views/ResultsView`).
- Editor: own T-SQL colouring (`Core/Language/SqlClassifier`, `Editor/SqlColorizer`), ALTER on pick, Tab expands
  `SELECT *`, INSERT column/value highlights, right-click menu.
- Object list (F8): CREATE TABLE, SELECT/INSERT/UPDATE/DELETE/EXEC/DROP templates, Script as CREATE/ALTER
  (`Core/Scripting/ObjectScripts`). Names that are reserved words are bracketed everywhere
  (`SqlVocabulary.IsReservedWord`), in completion too.
- Settings dialog, `state.json` (window, recent files, object list), colour menu with custom colours and a rules editor.
- Settings › Display › Rendering (`"app": { "rendering": … }`, read before Avalonia starts; `SQLSENSE_RENDERING`
  wins, and `auto` there undoes a saved choice). Software rendering: about 115 MB instead of 190 MB here, because
  the OpenGL driver stays out of the process. Not the default; not tried in real use (large grids, CPU while typing).
- Keyring back-ends for Windows and macOS (never run: no machine).
- A generated script belongs to the connection object and database it was made for (`ScriptOrigin` in `MainWindow`;
  result sets are stamped with connection and database when read): tab closed or moved to another connection = the
  script opens with no connection, a `USE` line and a status message.
- `ScriptBatches` (GO splitting) reads the script as the server does: a GO line inside a block comment, a string or
  a delimited name over lines is not a separator. Before, the rest of a commented-out block could be sent as live
  SQL. Verified against a server-model reference on a million generated scripts.
- Self-check: the suggestion step no longer depends on the window keeping the desktop focus (that was the
  one-in-twelve `suggestions=0`); report fields `list=` and `rendering=`; `readyMs` is now the time until the list
  is drawn.
- Tests: `HangWatch` names a test that runs over 120 s and stops the run (exit code 86); 60 s timeouts on the async
  tests; the INSERT-script tests control when the script arrives.
- `SchemaLoader` query changed (type schema, cursor parameters, index column filter, generated columns in a second
  query). `SchemaLoader.cs`, `SchemaService.cs` and `Core` are shared with the VSIX.

## Never verified

1. **By hand in the running window:** the Settings dialog (with Rendering), Colour menu, results filter bar, View
   value…, the object list's script menus, the light theme, the unlock prompt of a locked keyring.
2. **Windows and macOS:** keyring back-ends, window-position handling on Windows, macOS shortcuts.
3. **The VSIX on Windows:** not built or smoke-tested in SSMS since the shared files changed. Include an export
   (`Core/Export/CellValue.cs` changed) and a schema load.
4. **Metadata paths the owner's `master` has no objects for:** user-defined types, cursor parameters, partitioned
   indexes, temporal columns.
5. **The database a result set is stamped with** when one batch has several `USE`: reasoned from SqlClient, no test.
6. **The app test suite hang** one agent saw (about 1 run in 4): not reproduced in some 230 runs, cause unknown.
   It may have been the `/tmp`-full period or an INSERT-script test race since fixed. A recurrence names its test.

## Known gaps in the app

- Only SQL logins (and Kerberos) work.
- The object list is flat (no tree), one database, no server-level view.
- Metadata is cached in memory only: every start loads it again; no disk cache, no cheap change check.
- `*/ GO`, `GO /* x */` and `GO;` are not separators (batches merge and the server reports it; nothing extra runs).
- `Core/Analysis/ScriptText.GetBatchAt` still finds GO lines without regard to comments: it only narrows what
  suggestions see, in the VSIX too. Sharing one splitter would fix it.
- Colouring decides one line at a time: a few layouts stay plain on purpose (see the tests that pin them).
- Tooltips say "Ctrl+…" on macOS too; the editor's Ctrl+Space is not the platform's.
- `SQLSENSE_CONNECTIONS=/` stops the app from starting.

## Loose ends

- User guides (`deploy/USER-GUIDE.md`, `deploy/HUONG-DAN-SU-DUNG.md`), README and the website do not describe what
  was added after the first batch of features; the Vietnamese .docx is not regenerated.
- The system still holds a crash dump of the app from a crash fixed long ago; it may contain a database password in
  memory. Needs root: `sudo rm /var/lib/systemd/coredump/core.sqlsense-studio.*`

## Suggested next steps

1. Try the new dialogs and menus by hand in a real session; read `studio.log` first.
2. Update both user guides, README and the website.
3. Build and smoke-test the VSIX on Windows.
4. Then, by how much an SSMS user would miss them: a disk cache for metadata, a server-level object view.

Architecture, layout and the rules that matter are in `CLAUDE.md`.
