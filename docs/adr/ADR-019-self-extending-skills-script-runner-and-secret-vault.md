# ADR-019: Self-Extending Agent Skills, Script Runner & Encrypted Secret Vault

- **Status**: Accepted
- **Date**: 2026-12-08

## Context
Users want Jarvis to handle novel daily workflows ("every week summarize my invoice PDFs into Excel", "connect to Playwright / GitHub / Notion", "call a custom REST API") without writing, compiling, and deploying new C# `IAgentToolPlugin` classes for every use case.

## Decision
1. **Self-Extending Skill Library (`AgentSkill`, `SkillService`, `SkillToolsPlugin`)**:
   - Store reusable user- and agent-created skills in SQLite/EF Core (`AgentSkills` table), combining markdown instructions (`InstructionsMarkdown`) with an optional executable script (`none` | `python3` | `node` | `bash`) and declared secret dependencies (`RequiredSecretsJson`).
   - Expose `list_skills`, `read_skill`, `save_skill`, and `run_skill` to the Agent Harness, and inject `[Installed skills]` + `[Available secret names]` into turn system instructions.
   - **Security invariant**: Agent-created skills default to `RequireApproval`, and `AgentSkill.UpdateByAgent(...)` automatically resets `TrustMode` back to `RequireApproval` whenever `RuntimeKind`, `ScriptContent`, or `RequiredSecretsJson` changes.
2. **Controlled Script Execution & Approval Proposals (`ProcessSkillScriptRunner`, `SkillAndMcpActionExecutors`)**:
   - Execute Python 3, Node.js, or Bash scripts in isolated temporary working directories with bounded stdin/stdout/stderr (32 KB), configurable timeout (default 30s, tree kill on timeout), and Unix `PATH` enrichment (`/opt/homebrew/bin`, `/usr/local/bin`, `~/.local/bin`).
   - One-off scripts (`propose_script_run` -> `script.run`), untrusted skills (`run_skill` -> `skill.run`), and MCP installations (`propose_mcp_server` -> `mcp.install_server`) all route through `ExternalActionService` for explicit user approval before execution.
3. **Encrypted Secret Vault (`UserSecret`, `SecretVaultService`, `DataProtectionSkillSecretProtector`)**:
   - Encrypt API tokens/credentials via ASP.NET Core Data Protection (`UserSecrets` table). Plaintext values are never returned by APIs or shown to the LLM; they are injected only as process environment variables during approved script runs and scrubbed from stdout/stderr/error outputs.
4. **MCP Stdio Hardening & One-Click Presets**:
   - Apply the same Unix `PATH` enrichment and bounded stderr diagnostic buffering to `McpJsonRpcClient.StartStdioProcess`, and surface one-click presets (`playwright`, `filesystem`, `github`, `fetch`, `sqlite`) in Desktop Settings.

## Consequences
- Jarvis can synthesize, propose, persist, and reuse arbitrary automation workflows and install community MCP servers without modifying or recompiling the backend host.
- All code execution and secret usage remains gated by explicit user approval, secret scrubbing, and trust-downgrade invariants.
