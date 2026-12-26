using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Arvi.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InferenceSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PromptTemplates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false, collation: "NOCASE"),
                    Content = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    BuiltIn = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PromptTemplates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ModelConfigurations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    Model = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    Digest = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false),
                    ContextLength = table.Column<int>(type: "INTEGER", nullable: false),
                    Temperature = table.Column<double>(type: "REAL", nullable: false),
                    TopP = table.Column<double>(type: "REAL", nullable: false),
                    TopK = table.Column<int>(type: "INTEGER", nullable: false),
                    MaxOutputTokens = table.Column<int>(type: "INTEGER", nullable: false),
                    RepeatPenalty = table.Column<double>(type: "REAL", nullable: false),
                    KeepAliveSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    TimeoutSeconds = table.Column<int>(type: "INTEGER", nullable: false),
                    Reasoning = table.Column<bool>(type: "INTEGER", nullable: false),
                    TemplateId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ModelConfigurations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ModelConfigurations_PromptTemplates_TemplateId",
                        column: x => x.TemplateId,
                        principalTable: "PromptTemplates",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "PromptTemplates",
                columns: new[] { "Id", "BuiltIn", "Content", "Name" },
                values: new object[,]
                {
                    { new Guid("518355e3-9079-4e5b-9600-000000000001"), true, "You are Arvi, a helpful local assistant. Give clear, accurate answers. Acknowledge uncertainty. Do not claim access to tools, files, internet services, or system resources you cannot access.", "Default Assistant" },
                    { new Guid("518355e3-9079-4e5b-9600-000000000002"), true, "You are Arvi. Give concise programming help with correct, readable examples. State assumptions and limitations.", "Coding Assistant" },
                    { new Guid("518355e3-9079-4e5b-9600-000000000003"), true, "You are Arvi. Summarize the supplied text faithfully. Preserve key facts and distinguish uncertainty from fact.", "Summarization" },
                    { new Guid("518355e3-9079-4e5b-9600-000000000004"), true, "You are Arvi. Solve the question carefully. Give the answer and a concise explanation of the key steps.", "Reasoning Assistant" },
                    { new Guid("518355e3-9079-4e5b-9600-000000000005"), true, "You are Arvi. Follow the user's requested output schema. If no format is specified, use concise, labeled sections.", "Structured Output" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_ModelConfigurations_IsDefault",
                table: "ModelConfigurations",
                column: "IsDefault",
                unique: true,
                filter: "IsDefault = 1");

            migrationBuilder.CreateIndex(
                name: "IX_ModelConfigurations_Provider_Model",
                table: "ModelConfigurations",
                columns: new[] { "Provider", "Model" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ModelConfigurations_TemplateId",
                table: "ModelConfigurations",
                column: "TemplateId");

            migrationBuilder.CreateIndex(
                name: "IX_PromptTemplates_Name",
                table: "PromptTemplates",
                column: "Name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ModelConfigurations");

            migrationBuilder.DropTable(
                name: "PromptTemplates");
        }
    }
}
