//! Zed extension for SqlSense: starts the SqlSense language server (`sqlsense-ls`, built from
//! `src/SqlSense.LanguageServer`) for SQL files and hands it the user's settings.
//!
//! Everything else (suggestions, formatting, folding, hover, INSERT highlights, SELECT * expansion) is the
//! server's; Zed talks to it over the Language Server Protocol.

use zed_extension_api::{self as zed, serde_json, settings::LspSettings, LanguageServerId, Result};

/// Key under `"lsp"` in Zed's settings, and the id in extension.toml.
const SERVER: &str = "sqlsense";
const BINARY: &str = "sqlsense-ls";

struct SqlSenseExtension;

impl zed::Extension for SqlSenseExtension {
    fn new() -> Self {
        Self
    }

    fn language_server_command(
        &mut self,
        _language_server_id: &LanguageServerId,
        worktree: &zed::Worktree,
    ) -> Result<zed::Command> {
        let binary = LspSettings::for_worktree(SERVER, worktree)
            .ok()
            .and_then(|settings| settings.binary);

        // The shell's environment, so "${env:NAME}" in a connection string finds the variable.
        let mut env = worktree.shell_env();
        let mut path = None;
        let mut args = vec!["--stdio".to_string()];
        if let Some(binary) = binary {
            path = binary.path;
            if let Some(arguments) = binary.arguments {
                args = arguments;
            }
            if let Some(extra) = binary.env {
                env.retain(|(name, _)| !extra.contains_key(name));
                env.extend(extra);
            }
        }

        let command = path.or_else(|| worktree.which(BINARY)).ok_or_else(|| {
            format!(
                "{BINARY} was not found on PATH. Install it with deploy/Build-LanguageServer.sh --install \
                 from the SqlSense repository, or set \"lsp\": {{ \"{SERVER}\": {{ \"binary\": {{ \"path\": \"…\" }} }} }} \
                 in Zed's settings."
            )
        })?;

        Ok(zed::Command { command, args, env })
    }

    /// `"lsp": { "sqlsense": { "initialization_options": … } }`, or the settings when there are none, so the
    /// server has its configuration (connections included) before the first file opens.
    fn language_server_initialization_options(
        &mut self,
        _language_server_id: &LanguageServerId,
        worktree: &zed::Worktree,
    ) -> Result<Option<serde_json::Value>> {
        let settings = LspSettings::for_worktree(SERVER, worktree)?;
        Ok(settings.initialization_options.or(settings.settings))
    }

    /// `"lsp": { "sqlsense": { "settings": { "sqlSense": { … } } } }`, sent again whenever it changes.
    fn language_server_workspace_configuration(
        &mut self,
        _language_server_id: &LanguageServerId,
        worktree: &zed::Worktree,
    ) -> Result<Option<serde_json::Value>> {
        Ok(LspSettings::for_worktree(SERVER, worktree)?.settings)
    }
}

zed::register_extension!(SqlSenseExtension);
