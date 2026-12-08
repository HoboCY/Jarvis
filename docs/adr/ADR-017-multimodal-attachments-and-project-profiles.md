# ADR-017：多模态附件输入与项目工作区预设

- 状态：已接受并落地（演进 [ADR-011](./ADR-011-maf-agent-harness-and-tool-plugins.md)）
- 决策：
  1. **多模态附件输入（图片 / PDF / 文本代码文件）**：
     - 新增 `Attachments` 表与 `FileSystemAttachmentBlobStore`（默认存储于应用数据目录 `attachments/`，单文件上限 10MB，按 MIME 白名单校验）。
     - 文本类附件按 UTF-8 提取正文（上限 32,000 字符）；PDF 附件通过零外部依赖的 `PdfTextExtractor`（支持 `FlateDecode` / 未压缩流 `Tj`/`TJ` 算子）提取正文，避免引入额外 NuGet 依赖。
     - `TextAgentTurnRequest` 新增可选 `attachmentIds`；`JarvisAgentHarness.BuildInputMessages` 为图片附件构建 `DataContent`（多模态视觉输入），为文档附件内联带不可信数据边界提示的提取文本；后台任务委派同步填充 `AttachmentRefs`。
  2. **常用项目预设（Project Profiles）与剪贴板快捷上下文**：
     - 新增 `ProjectProfiles` 表与 `ProjectProfileService`，支持保存常用项目名称、绝对路径及权限（`AllowWriteFiles` / `AllowRunCommands` / `AllowNetwork` / `IsDefault`）。
     - `TextAgentService` 将已保存项目预设注入系统上下文，`TaskToolsPlugin.delegate_task` 支持通过 `projectName` 自动解析预授权根目录与权限。
     - 桌面端输入框支持粘贴图片、选择文件上传、一键贴入系统剪贴板文本，并在设置中心「工作区与权限」下提供项目预设管理与一键切换。
- 影响：
  - 新增 EF Core 迁移 `AddAttachmentsAndProjectProfiles` 与端点 `/api/v1/attachments`、`/api/v1/project-profiles`。
  - 同步更新 OpenAPI、TypeScript 契约与桌面端交互界面。
