# SqlSense

T-SQL suggestions, autocomplete and formatter extension for **SSMS 22** (x64, Visual Studio 18 shell), plus a language
server (`sqlsense-ls`, with a Zed extension) and a desktop app (SqlSense Studio) that bring the same engine to Linux/macOS.
Independent implementation: never copy, decompile into, or load Redgate SQL Prompt code or binaries.

## Commands

```powershell
# Engine tests (fast; run after any change in SqlSense.Core)
dotnet test tests\SqlSense.Core.Tests

# Build the VSIX (needs VS MSBuild + VSSDK; dotnet build can't build the VSIX project)
& "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" src\SqlSense.Vsix\SqlSense.Vsix.csproj -restore -p:Configuration=Release

# Install into SSMS 22 (SSMS 22 must be closed; 04cbd0c1 = this machine's instance id from SSMS.isolation.ini)
& "C:\Program Files\Microsoft SQL Server Management Studio 22\Release\Common7\IDE\VSIXInstaller.exe" /quiet /instanceIds:04cbd0c1 src\SqlSense.Vsix\bin\Release\SqlSense.vsix
```

```sh
# Linux/macOS: engine + language server tests, then a self-contained sqlsense-ls in dist/ (--install links ~/.local/bin/sqlsense-ls)
dotnet test tests/SqlSense.Core.Tests && dotnet test tests/SqlSense.LanguageServer.Tests
deploy/Build-LanguageServer.sh --install
# Desktop app: tests, then a Native AOT build in dist/ (--install: ~/.local/bin/sqlsense-studio + launcher entry)
dotnet test tests/SqlSense.App.Tests && deploy/Build-App.sh --install --skip-tests
# Zed extension compile check (Zed itself builds it on Install Dev Extension › src/SqlSense.Zed)
(cd src/SqlSense.Zed && cargo build --release --target wasm32-wasip2)
```

Off Windows, `Directory.Build.props` sends build output to `.artifacts/` (a checkout shared with Windows keeps its own
bin/obj); the VSIX project builds only on Windows.

Bump `Version` in `source.extension.vsixmanifest` before reinstalling over an existing install.

Release package: `.\deploy\Build-Package.ps1 -Version x.y.z [-Install]` (tests, Rebuild, `dist\SqlSense-x.y.z.zip`).
`deploy\package\*` ships to users as-is (Install/Uninstall scripts; Windows PowerShell 5.1, saved as UTF-8 with BOM
because of the Vietnamese messages). The user guide exists in two languages with the same sections:
`deploy\HUONG-DAN-SU-DUNG.md` (Vietnamese) and `deploy\USER-GUIDE.md` (English); update both with new features.
The package carries the Vietnamese one as .docx, rendered by `deploy\tools\md-to-docx.js` (Node 22+, `docx` + `marked`, pinned in
`deploy\tools\package.json`); it handles only the Markdown the guide uses, so check the .docx after adding new constructs.
Website: `website/` (MkDocs Material, pinned in `website/requirements.txt`), English (default) at the root
(`mkdocs.yml`, pages in `src/en`) and Vietnamese under `/vi/` (`mkdocs.vi.yml`, `src/vi`), both INHERIT `base.yml`.
`hooks.py` serves each language's guide from `deploy/`, adds `website/assets`, fixes "đ" in heading anchors and writes
redirect pages for moved URLs (`/huong-dan/` is printed in released guides). `assets/language.js` (loaded in `<head>` by
`overrides/main.html`) sends first-time visitors whose browser prefers Vietnamese to `/vi/`, remembers the selector
choice, and points the selector guide ↔ guide. Published to https://dathoang.github.io/SqlSense/ by
`.github/workflows/pages.yml` on push to main. Never use `docs/` for it (private, git-ignored). Check locally with
`mkdocs build --strict -f website/mkdocs.yml` then `-f website/mkdocs.vi.yml` (in that order: the first cleans dist/site).
`Directory.Build.props` redirects bin/obj to `%TEMP%\ssb` only when the checkout path is over 100 chars; here they're normal.

## Layout

- `src/SqlSense.Core` (netstandard2.0): all language logic, no VS dependencies. Put new behaviour here and unit-test it.
  - `Lexing/SqlLexer` wraps the ScriptDom lexer (`TSql170Parser.GetTokenStream`), which tolerates incomplete SQL. Don't switch to full parsing for editor features.
  - `Analysis/StatementAnalysis`: statement splitting (`SplitStatements` + `IsContinuation`), table refs, CTEs, temp tables, variables.
  - `Analysis/ContextAnalyzer`: classifies the caret into a `ContextKind` and collects tables in scope.
  - `Completion/*`: `CompletionEngine` (items + ranking), `CompletionMatcher` (prefix > initials > substring), `Generators` (aliases, FK join conditions, `StarExpander`), `Snippets`.
  - `Formatting/SqlFormatter`: token-stream formatter with a frame stack (Root/Block/Subquery/ColumnList/Paren/Case).
  - `Folding/FoldingAnalyzer`: folding regions (blocks, statements, modules, parens, comments, `-- #region`) with nesting levels. The VSIX side is `Editor/FoldingTagger` (`IOutliningRegionTag`; `FoldingTag` carries the region) and `Editor/FoldingActions` (VS Code style Fold Level N / Fold All / recursive commands, only on SqlSense's tags; SSMS 22 draws chevrons, not +/−).
- `src/SqlSense.Vsix` (net48, classic csproj): SSMS shell only.
  - `Editor/SqlCommandFilter`: `IOleCommandTarget` added via `IVsTextView.AddCommandFilter`; routes TYPECHAR/TAB/RETURN/arrows/Esc/Ctrl+Space/Format.
  - `Editor/ObjectScripter`: after an object is picked in `ALTER PROCEDURE|FUNCTION|VIEW|TRIGGER` (empty batch; `CompletionItem.ScriptRequest`), loads `OBJECT_DEFINITION` in the background and replaces the statement with `Core/Completion/ModuleScript.Build` (CREATE → ALTER), only if the text is unchanged.
  - `IntelliSense/*`: legacy `ICompletionSource` + custom `SqlCompletionSet` filtering. The source only answers sessions tagged with `SqlCommandFilter.SessionMarker`.
  - `Schema/SsmsConnection`: reads the active window's connection by reflection (`SqlPackageBase` → `ServiceCache.ScriptFactory.CurrentlyActiveWndConnectionInfo.UIConnectionInfo`). `SchemaLoader` is one multi-result-set metadata query; `SchemaService` caches it per server/db/login and loads in the background.
  - `Connections/ConnectionColorService`: every 1 s reads each document frame's DocView (SSMS `SqlScriptEditorControl`) → `ConnectionInfoList[0]` (server, `AdvancedOptions["DATABASE"]`, `CUSTOM_CONNECTION_COLOR`), resolves a colour with `Core/Connections/ConnectionColorRules` (file `Documents\SqlSense\ConnectionColors.txt`), paints the tab via the shell's `DocumentView.IsTabGroupColorized`/`TabAccentBrush` (reflection; the document well's content frame uses the same brush while `ViewManager.Preferences.ColorizeDocumentTabs` is on, which SqlSense turns on in memory) and the status bar via `QEStatusBarManager.singleServerBackColor` + `UpdateStatusBar()`. The document-tab right-click menu (`IDM_VS_CTXT_EZDOCWINTAB` › Connection Color) acts on the active frame (the shell activates a tab before showing its menu), lists `ColorText.Palette` in fixed vsct slots (Database/Server submenus, ids in `PackageIds.Tab*`; keep `TabPaletteSlots` = palette size) and rewrites the file via `ConnectionColorRules.SetRule/RemoveRule`. `SetTabColorBlocker` (priority command target) hides the shell's VsStd17 Set Tab Color commands.
  - `Settings/registration.json` is the Unified Settings manifest (Tools › Options › SqlSense; monikers `sqlSense.*`, one-time migration from the old DialogPage registry values). `Settings/SettingsStore` reads it via `ISettingsManager` (service GUID declared locally; the SDK type is internal), re-reads on change and publishes to `SqlSenseSettings.Current` (read from any thread). Adding an option = JSON entry + read (and write if StyleImport sets it) in `SettingsStore`.
- `src/SqlSense.LanguageServer` (net10.0, `sqlsense-ls`): the LSP host, SqlSense.Vsix's counterpart for every other editor.
  No LSP library: `Rpc/JsonRpcConnection` (framing; a reader thread plus one handler thread, so requests see earlier
  document changes; queued requests can be cancelled), `Documents/Document` (immutable text + UTF-16 positions),
  `Server.cs` (dispatch, connections) and `Server.Features.cs` (completion, hover, format, folding, highlights, code
  action, commands). Completion lists are ranked by Core and sent `isIncomplete` with a `filterText` that starts with
  the typed prefix, so clients keep the server's order and re-ask on every keystroke; each item carries the
  `sqlsense.completionAccepted` command (history, ALTER scripting through `workspace/applyEdit` with the document
  version). Schema loading, settings and the connection store come from `SqlSense.Data`.
  Connections: saved ones (`Connections/ConnectionStore`, `~/.config/sqlsense/connections.json`, mode 600, managed by
  `sqlsense-ls connection add|list|test|default|remove` = `ConnectionCli`) merged with `sqlSense.connections` from
  settings (which win); `${env:NAME}` is expanded per value after parsing; `-- sqlsense: name` in a file's first lines
  picks one (completed, switched by a first-line code action, described on hover), else the default; a client may
  instead push `sqlsense/connection`. `sqlsense-ls run` (`Connections/QueryRunner`) executes a file or selection on a
  saved connection and prints text tables: the stand-in for a results grid in editors without one.
- `src/SqlSense.Zed`: Zed extension (Rust, `zed_extension_api`), only starts `sqlsense-ls` for language "SQL" and
  passes `lsp.sqlsense` settings; user-facing setup is its README.
- `src/SqlSense.Data` (net10.0): what the hosts outside SSMS share. Compiles `SqlSense.Vsix/Schema/SchemaLoader.cs` and
  `SchemaService.cs` as linked files (hence their `#if NET` usings (`NETFRAMEWORK` is not defined in the classic VSIX project): change those with every host in mind) with
  the stand-ins they need in `Hosting/` (`Log`, `SchemaStatus`, `SsmsConnectionInfo`, `SqlSenseSettings`), plus
  `Connections/ConnectionStore` and `ScriptBatches` (GO splitting). `Connections/SecretStore`: passwords live in the
  desktop keyring (`SecretService`, the freedesktop Secret Service over D-Bus with Tmds.DBus.Protocol; Linux only so
  far) and the file keeps `Password=${keyring:name}`, resolved in `SsmsConnectionInfo.FromConnectionString`. Tests
  install `FakeKeyring` by module initializer: never let a test reach the real keyring.
- `src/SqlSense.App` (net10.0, Avalonia 12, "SqlSense Studio"): the desktop query tool. Published as **Native AOT**, so
  nothing in it may need reflection: UI is built in C# (`Views/`, no XAML bindings; `App.axaml` only loads themes),
  JSON is `JsonNode` only, grid cells fill themselves from `object[]` rows (`ResultsView`). `Editor/SqlEditor` is
  AvaloniaEdit driven by Core (the list's own filtering is off; it is refilled from `CompletionEngine` on every
  change). `Data/QuerySession` keeps one connection per tab and runs on a background thread; `Views/SelfCheck`
  (`--screenshot file.png`) exercises a published build and writes a picture and a one-line report: run it after
  changing dependencies, since trimming problems only show in the AOT build. Tests: `tests/SqlSense.App.Tests`
  (Avalonia.Headless, xUnit v3).
- `tests/SqlSense.LanguageServer.Tests`: drives `Server` through in-memory pipes (`TestClient`) with `TestSchema`
  (`Server.SchemaOverride`); one xUnit collection, because the server keeps settings and sinks in statics.
- `tests/SqlSense.Core.Tests`: xUnit; `TestSchema` is the shared fake database. Completion tests mark the caret with `|`.

## Rules that matter

- **Formatter must never change semantics.** `SqlFormatter.Format` runs `Verify` (same non-whitespace tokens, case-insensitive only for words) and returns the original text on mismatch. Keep that check. Every new formatting rule needs a golden test plus an entry in `Formatting_never_changes_tokens_and_is_idempotent`.
- Many T-SQL words are identifiers to the lexer, not keywords (THROW, TRY/CATCH, APPLY, USING, OFFSET, OUTPUT, NOCOUNT …). Handle them through `IsSoftKeyword`/`StatementStarters`, gated on context, so column names aren't upper-cased.
- Never block a keystroke on the network: schema loads only through `SchemaService` (background `Task.Run`), and suggestions must work with `schema == null`.
- `SqlDocument.IsSql` is decided lazily per command, because SSMS can assign the T-SQL language service after the view is created.
- `Log` is safe from any thread; `LogPane` is UI-thread only. Keep the build warning-free (VSTHRD/VSSDK analyzers are on).
- Only Windows and SQL auth produce schema suggestions; Entra ID is a known gap (`SsmsConnectionInfo.Unsupported`).

## Repo notes

- Remote: https://github.com/dathoang/SqlSense (public). `docs/` is git-ignored: it holds private REA notes on SQL Prompt's internals and must not be committed.
- SSMS's built-in IntelliSense should be off while testing (Tools › Options › Text Editor › Transact-SQL › IntelliSense).
- Runtime diagnostics: Tools › SqlSense › Show Log (Output pane "SqlSense").
