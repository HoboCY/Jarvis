# ADR-021：个人知识库（SQLite FTS5 + Embedding 混合检索）与长期记忆语义召回

- 状态：已接受
- 日期：2026-12-09
- 关联：[ADR-007](./ADR-007-sqlite-postgresql.md)、[ADR-011](./ADR-011-maf-agent-harness-and-tool-plugins.md)、[ADR-016](./ADR-016-scheduled-routines-and-memory-management.md)、[ADR-017](./ADR-017-multimodal-attachments-and-project-profiles.md)

## 背景

在 V1 阶段，Jarvis 通过 `MemoryFacts`、`ConversationSummaries` 和单轮 `Attachments` 处理个人偏好与临时文档，缺少独立的可检索个人知识库（笔记、PDF/代码文档、本地 Obsidian 等目录）以及对大量长期记忆的相关性召回。

同时，Jarvis 单机版采用单进程 `Jarvis.Api` + 单文件 SQLite（[ADR-007](./ADR-007-sqlite-postgresql.md)），不适合在本地额外引入独立向量数据库进程（如 Milvus / Qdrant / Chroma）增加运维复杂度与双写一致性风险。

## 决策

1. **单库内嵌混合检索引擎（SQLite FTS5 + SIMD 向量扫描）**：
   - 新增 `KnowledgeDocuments`、`KnowledgeChunks`、`KnowledgeFolderSources` 三张业务表与 `KnowledgeChunksFts`（SQLite `fts5` 虚拟表）。
   - 文档分块内容通过 `CjkSearchTokenizer` 生成空格切分的 CJK unigram/bigram + ASCII 小写词元写入 `KnowledgeChunksFts`（`unicode61 remove_diacritics 2`），解决中文无分词器时的精确召回与短语匹配问题。
   - 向量以小端 `float32` 字节流（`EmbeddingBytes` BLOB）同库存储于 `KnowledgeChunks`，检索时使用 `System.Numerics.Vector<float>` SIMD 余弦相似度计算；与业务表同事务写入与删除，保证 ACID 一致性。
   - 通过 `IKnowledgeStore` 端口隔离存储实现，后续迁往 PostgreSQL 时可平滑替换为 `pgvector` + 全文检索。
   - FTS5 候选集与向量候选集通过 Reciprocal Rank Fusion（RRF，`k = 60`，`ftsWeight = 1.0`，`vectorWeight = 1.2`）融合排序。

2. **多源入库与增量目录同步**：
   - 支持四类来源：`Note`（手动/Agent 写入笔记）、`Upload`（上传 MD/TXT/PDF/代码文件，复用 `PdfTextExtractor`）、`Attachment`（从已上传附件一键转入知识库）、`LocalFolder`（本地目录如 Obsidian 仓库增量同步）。
   - `KnowledgeFolderSource` 配合 `KnowledgeSyncHostedService` 按配置周期扫描本地目录，基于 `ContentSha256` 增量新增、更新或清理已删除文件，跳过 `.git`、`node_modules`、`bin`、`obj`、`.obsidian` 等目录并拒绝符号链接逃逸。

3. **可配置 Embedding 生成与优雅降级**：
   - 新增 `IKnowledgeEmbeddingGenerator` 与 `OpenAiCompatibleEmbeddingGenerator`，默认配置 `EmbeddingProvider = "Auto"`、`EmbeddingModel = "text-embedding-3-small"`，自动复用现有 `OpenAI:ApiKey`（当 Key 为空或为测试/OpenAPI 占位符时自动视作未配置）。
   - 支持切换为 `OpenAICompatible` 或本地 `Ollama`（默认 `http://127.0.0.1:11434/v1/`），当未配置或调用失败时自动降级为纯 FTS5 检索（`SearchMode = "fts"`），不阻塞入库与查询。

4. **长期记忆（`MemoryFacts`）语义召回升级**：
   - 为 `MemoryFact` 增加可选 `EmbeddingBytes`、`EmbeddingModel`、`EmbeddingDimensions` 字段。
   - `MemoryService.SaveAsync` 写入成功后尽力补充向量；`EfTextAgentStore` 与 `ContextAssembler` 在装配上下文时结合当前轮次指令的向量相似度与词法重叠度按相关性排序召回（无向量时自动回退原有按 `Key` 排序逻辑）。

5. **Agent 工具与桌面端管理界面**：
   - 新增 `KnowledgeToolsPlugin`（`search_knowledge`、`read_knowledge_document`、`save_knowledge_note`、`list_knowledge_documents`、`sync_knowledge_folder`）。
   - 新增 `/api/v1/knowledge/*` REST 端点、TypeScript 契约，以及桌面端设置中心「知识库」标签页（状态统计、混合检索验证、本地目录同步、笔记/文件上传与管理、附件一键存入知识库）。

## 影响

- 新增 EF Core 迁移 `AddKnowledgeBaseAndMemoryEmbeddings`（含 `KnowledgeChunksFts` 虚拟表）。
- 同步更新 OpenAPI 规范、TypeScript 契约包、桌面端 IPC 与设置界面。
