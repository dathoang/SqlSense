# SqlSense for Zed

SqlSense's T-SQL engine in [Zed](https://zed.dev), on Linux, macOS and Windows: schema-aware suggestions, the safe
formatter, folding, hover information, INSERT column/value highlights and `SELECT *` expansion.

It has two parts:

- **`sqlsense-ls`**, the SqlSense language server (`src/SqlSense.LanguageServer`). It speaks the Language Server
  Protocol, so any LSP editor can use it; nothing in it is specific to Zed.
- **This extension**, which only starts the server for SQL files and passes it your settings.

Zed has no SQL Server connections of its own, so SqlSense brings a small connection manager
(`sqlsense-ls connection …`) and a query runner (`sqlsense-ls run`) that prints results in Zed's terminal panel.

## Install

1. Build and install the server (needs the [.NET 10 SDK](https://dot.net/download); the result needs no .NET):

   ```sh
   deploy/Build-LanguageServer.sh --install     # → ~/.local/bin/sqlsense-ls
   ```

2. In Zed, install the **SQL** extension (Extensions page): it provides the SQL language and highlighting.
3. Install this folder as a dev extension: Extensions page › **Install Dev Extension** › `src/SqlSense.Zed`.
   Zed compiles it, which needs Rust installed with [rustup](https://rustup.rs).
4. Save a connection: `sqlsense-ls connection add` in a terminal (it asks for server, database and login, and tests
   the connection before saving).
5. In Zed's settings (`zed: open settings file`), let SqlSense format and fold SQL:

   ```json
   {
     "languages": {
       "SQL": {
         "formatter": "language_server",
         "document_folding_ranges": "on"
       }
     }
   }
   ```

Open a `.sql` file and type `SELECT * FROM `. Without a connection you still get keywords, functions, snippets, the
formatter and folding.

## Connections

```sh
sqlsense-ls connection add [name]       # asks for server, database, login; tests it; saves it
sqlsense-ls connection list             # * marks the default; passwords are never shown
sqlsense-ls connection test [name]
sqlsense-ls connection default <name>
sqlsense-ls connection remove <name>
```

- Connections are saved in `~/.config/sqlsense/connections.json`, readable by you only. Passwords are not in it: on
  Linux they go to the desktop keyring through the Secret Service (KWallet, GNOME Keyring, KeePassXC) and the file
  keeps `Password=${keyring:name}`. `sqlsense-ls connection keyring` checks the keyring and moves passwords an older
  version left in the file. Without a keyring, `--plain-password` keeps the password in the file, or leave it empty
  when adding to name an environment variable (`${env:NAME}`).
- Files use the default connection. A file picks another one with a comment in its first lines:

  ```sql
  -- sqlsense: prod
  SELECT …
  ```

  In Zed: type `-- sqlsense: ` and choose from the list, or press `ctrl-.` on the file's first line and pick
  *SqlSense: use connection '…' for this file*. Hovering that line shows the server, database, login and whether the
  metadata is loaded.
- Connections can also be written in Zed's settings, as `"connections": { "name": "connection string" }` and
  `"connection": "name"` under `lsp.sqlsense.settings.sqlSense`; those win over saved ones of the same name, but the
  query runner only knows the saved ones.
- `USE OtherDb` in a script switches the suggestions to that database, as in SSMS.
- SQL logins work everywhere. `Integrated Security=true` works off Windows only with Kerberos set up (`kinit`).
  Microsoft Entra authentication is not supported yet.
- Metadata loads in the background and is kept for 30 minutes (`general.schemaCacheMinutes`). Saving a script that
  contains CREATE/ALTER/DROP reloads the databases it touches; `editor: restart language server` reloads everything.

## Running queries

`sqlsense-ls run --file script.sql` executes the script on the file's connection and prints each result set as a text
table, with messages, errors (with line numbers) and row counts; batches split on `GO`. Up to 1000 rows per result are
printed (`--max-rows`). To run from the editor, add a task to `~/.config/zed/tasks.json` and bind it in `keymap.json`:

```json
{
  "label": "SqlSense: run query",
  "command": "sqlsense-ls",
  "args": ["run", "--file", "$ZED_FILE", "--selection-env", "ZED_SELECTED_TEXT"],
  "save": "current", "allow_concurrent_runs": true, "reveal": "no_focus", "show_command": false
}
```

```json
{ "context": "Editor && extension == sql", "bindings": { "f5": ["task::Spawn", { "task_name": "SqlSense: run query" }] } }
```

F5 then runs the selected text, or the whole file when nothing is selected, as in SSMS; the first output line says which.
It is a text view, not a grid: no sorting, copying cells or export.

## Using it

| Feature | In Zed |
|---|---|
| Suggestions | While typing, or `ctrl-space`. Matching is SqlSense's: prefix, then initials (`soh` → `SalesOrderHeader`), then substring. |
| Snippets (`ssf`, `st100`, `be`, …) and your own `~/Documents/SqlSense/Snippets/*.sql` | In the same list |
| JOIN conditions, INSERT column lists, EXEC parameters | Picked from the list, as in SSMS |
| `ALTER PROCEDURE│` in an empty batch | Picking the object replaces the statement with its definition |
| Format | `editor: format` (`ctrl-shift-i`), or format on save |
| Expand `SELECT *` | `editor: toggle code actions` (`ctrl-.`) on the line › *Expand \* to the column list* |
| Object info | Hover |
| INSERT column ↔ value | Put the caret on one; its partner is highlighted |
| Folding | BEGIN…END, statements, procedures, parentheses, comments, `-- #region` |

## Options

The options and their names are the SSMS extension's (Tools › Options › SqlSense there), under `sqlSense` in
`lsp.sqlsense.settings`:

```json
"sqlSense": {
  "general": { "quickInfo": true, "folding": true, "foldStatements": true, "highlightInsertPairs": true,
               "refreshAfterDdl": true, "schemaCacheMinutes": 30, "snippetsFolder": "" },
  "suggestions": { "addTableAlias": false, "aliasAsKeyword": false, "alwaysQualifySchema": true,
                   "insertGeneratesColumns": true, "execGeneratesParameters": true, "alterScriptsDefinition": true,
                   "suggestJoinConditions": true, "suggestSameNameJoins": true, "rankRecentlyUsed": true,
                   "includeSystemObjects": true, "uppercaseKeywords": true },
  "formatting": { "indentSize": 4, "keywordCase": "Upper", "functionCase": "Upper", "dataTypeCase": "Lower",
                  "leadingCommas": false, "oneItemPerLine": true, "breakOnAndOr": true, "indentJoins": true,
                  "alignAliases": false, "collapse": { "statementsShorterThan": 0 } }
}
```

The values above are the defaults; the user guide (`deploy/USER-GUIDE.md`, section 3.3) describes every formatting
option. Not available outside SSMS: connection colours and the result grid with its export.

## Troubleshooting

- `zed: open language server logs` › SqlSense shows what the server did (which connection, how many objects loaded,
  why a load failed). Add `"initialization_options": { "trace": true, "sqlSense": { … } }` for per-request detail.
- "sqlsense-ls was not found on PATH": run the install script, or set
  `"lsp": { "sqlsense": { "binary": { "path": "/full/path/to/sqlsense-ls" } } }`.
- Two suggestion lists or another formatter: another SQL language server is running too. Choose with
  `"languages": { "SQL": { "language_servers": ["sqlsense"] } }`.

## Other editors

`sqlsense-ls --stdio` works with any LSP client (Neovim, Helix, VS Code, …). Send the `sqlSense` object above as
`initializationOptions` or in `workspace/didChangeConfiguration`. A client that knows each document's connection can
send `sqlsense/connection { uri, connectionString, database }` instead of using named connections.
