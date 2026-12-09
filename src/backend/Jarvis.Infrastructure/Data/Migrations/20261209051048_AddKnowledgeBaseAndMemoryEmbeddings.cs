using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jarvis.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddKnowledgeBaseAndMemoryEmbeddings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "EmbeddingBytes",
                table: "MemoryFacts",
                type: "BLOB",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EmbeddingDimensions",
                table: "MemoryFacts",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EmbeddingModel",
                table: "MemoryFacts",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "KnowledgeFolderSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    RootPath = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    IncludeExtensionsJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    Enabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    AutoSyncIntervalMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSyncedAtMs = table.Column<long>(type: "INTEGER", nullable: true),
                    LastSyncSummary = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    LastSyncError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedAtMs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAtMs = table.Column<long>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnowledgeFolderSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KnowledgeFolderSources_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KnowledgeDocuments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FolderSourceId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SourceKind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Content = table.Column<string>(type: "TEXT", maxLength: 500000, nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    SourceRef = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ContentSha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    TagsJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    ChunkCount = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedAtMs = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAtMs = table.Column<long>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false, defaultValue: 0L)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnowledgeDocuments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KnowledgeDocuments_KnowledgeFolderSources_FolderSourceId",
                        column: x => x.FolderSourceId,
                        principalTable: "KnowledgeFolderSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_KnowledgeDocuments_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KnowledgeChunks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DocumentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChunkIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    HeadingPath = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Content = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false),
                    CharOffset = table.Column<int>(type: "INTEGER", nullable: false),
                    TokenEstimate = table.Column<int>(type: "INTEGER", nullable: false),
                    EmbeddingBytes = table.Column<byte[]>(type: "BLOB", nullable: true),
                    EmbeddingModel = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    EmbeddingDimensions = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAtMs = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KnowledgeChunks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KnowledgeChunks_KnowledgeDocuments_DocumentId",
                        column: x => x.DocumentId,
                        principalTable: "KnowledgeDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_KnowledgeChunks_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeChunks_DocumentId_ChunkIndex",
                table: "KnowledgeChunks",
                columns: new[] { "DocumentId", "ChunkIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeChunks_UserId_EmbeddingModel",
                table: "KnowledgeChunks",
                columns: new[] { "UserId", "EmbeddingModel" });

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeDocuments_FolderSourceId",
                table: "KnowledgeDocuments",
                column: "FolderSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeDocuments_UserId_FolderSourceId",
                table: "KnowledgeDocuments",
                columns: new[] { "UserId", "FolderSourceId" });

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeDocuments_UserId_SourceKind_SourceRef",
                table: "KnowledgeDocuments",
                columns: new[] { "UserId", "SourceKind", "SourceRef" },
                unique: true,
                filter: "\"SourceRef\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeDocuments_UserId_UpdatedAtMs",
                table: "KnowledgeDocuments",
                columns: new[] { "UserId", "UpdatedAtMs" });

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeFolderSources_Enabled_LastSyncedAtMs",
                table: "KnowledgeFolderSources",
                columns: new[] { "Enabled", "LastSyncedAtMs" });

            migrationBuilder.CreateIndex(
                name: "IX_KnowledgeFolderSources_UserId_Name",
                table: "KnowledgeFolderSources",
                columns: new[] { "UserId", "Name" },
                unique: true);

            migrationBuilder.Sql("""
                CREATE VIRTUAL TABLE IF NOT EXISTS "KnowledgeChunksFts" USING fts5(
                    "ChunkId" UNINDEXED,
                    "UserId" UNINDEXED,
                    "DocumentId" UNINDEXED,
                    "Title",
                    "HeadingPath",
                    "SearchText",
                    tokenize='unicode61 remove_diacritics 2'
                );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE IF EXISTS \"KnowledgeChunksFts\";");

            migrationBuilder.DropTable(
                name: "KnowledgeChunks");

            migrationBuilder.DropTable(
                name: "KnowledgeDocuments");

            migrationBuilder.DropTable(
                name: "KnowledgeFolderSources");

            migrationBuilder.DropColumn(
                name: "EmbeddingBytes",
                table: "MemoryFacts");

            migrationBuilder.DropColumn(
                name: "EmbeddingDimensions",
                table: "MemoryFacts");

            migrationBuilder.DropColumn(
                name: "EmbeddingModel",
                table: "MemoryFacts");
        }
    }
}
