# ADR-014：MCP Client 桥接与实时联网能力

- 状态：已接受并落地（演进 [ADR-011](./ADR-011-maf-agent-harness-and-tool-plugins.md)）
- 决策：
  1. **零新增 NuGet 依赖的 MCP Client 桥接（`McpToolPlugin` + `McpJsonRpcClient`）**：
     - 鉴于仓库启用 `RestorePackagesWithLockFile=true` 且严格限制 Clean Architecture 依赖方向，基于 .NET 10 原生 `Process` 与 `HttpClient` 实现 JSON-RPC 2.0 MCP Client，支持 **Stdio** 与 **Streamable HTTP / SSE**（含 `Mcp-Session-Id` 传递）两种传输方式。
     - 新增 `McpServers` 数据表（按 `(UserId, Name)` 唯一索引），环境变量（`ProtectedEnvJson`）与请求头（`ProtectedHeadersJson`）通过 ASP.NET Core Data Protection（用途 `Jarvis.McpServers.Secrets.v1`）加密存储；API 仅返回脱敏后的键名列表（`envKeys` / `headerKeys`）。
     - 每个 MCP 服务配置独立工具权限策略 `ToolPolicy`（`readOnlyAutoApprove` 默认 / `allowAll` / `disabled`）。只读判定优先读取 MCP `annotations.readOnlyHint` / `destructiveHint`，缺失时按工具名前缀启发式判定；处于 `readOnlyAutoApprove` 时拦截写操作工具并提示用户在设置中显式开启。
     - 扩展 `IAgentToolPlugin.CreateToolsAsync` 以支持异步工具发现，配合 60 秒按用户隔离的内存发现缓存（增删改测时主动失效）；每个发现的 MCP 工具以 `mcp__{server}__{tool}` 名称及原始 `JsonSchema` 动态注册为 `AIFunction`。
  2. **公共互联网检索与网页正文抓取（`WebToolsPlugin`）**：
     - 主脑新增 `web_search` 与 `fetch_webpage` 两个工具：`web_search` 支持 `Auto` 路由（`Tavily` → `Brave` → `DuckDuckGo` 零密钥兜底）；`fetch_webpage` 强制执行 `WebUrlGuard`（禁用内网/回环/CGNAT/云元数据 IP 与非公网域名）、关闭自动跳转并对每跳重定向与 DNS 解析结果复验公网 IP，限制读取字节数与正文长度。
     - 同步修复 `ResponsesWorker` 与 `OpenAiResponsesRuntime` 中 `networkResearch` 能力：当任务包含 `networkResearch` 时通过 `ResponseTool.CreateWebSearchTool()` 真正挂载 OpenAI 联网检索工具。
- 影响：
  - 新增 EF Core 迁移 `AddMcpServers` 与管理端点 `/api/v1/mcp/servers`（含 `POST /api/v1/mcp/servers/{serverId}/test` 连通性探测）。
  - 同步更新 `artifacts/openapi/openapi.json`、`packages/contracts-ts` 与 `@jarvis/api-client-ts`。
  - 桌面端设置中心新增「MCP 工具」标签页，支持 Stdio/HTTP MCP 服务的增删改查、权限策略切换与一键测试。
