using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nexus.TaskManagement.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskSplit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The same idempotent statements the module runs on start-up (TaskManagementSchemaPatcher),
            // so the migration also succeeds on a database that already has the columns.
            migrationBuilder.Sql(TaskManagementSchema.AddTaskSplitSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Tasks_SplitFromTaskId",
                schema: "task_management",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "SplitAtUtc",
                schema: "task_management",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "SplitFromTaskId",
                schema: "task_management",
                table: "Tasks");
        }
    }
}
