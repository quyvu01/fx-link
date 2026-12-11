using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobConsumerTest.Migrations
{
    /// <inheritdoc />
    public partial class updateEntities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AttemptId",
                table: "JobStateMachineInstance",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<string>(
                name: "JobState",
                table: "JobStateMachineInstance",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "JobTypeId",
                table: "JobStateMachineInstance",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<long>(
                name: "LastProgressLimit",
                table: "JobStateMachineInstance",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "LastProgressSequenceNumber",
                table: "JobStateMachineInstance",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "LastProgressValue",
                table: "JobStateMachineInstance",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "JobStateMachineInstance",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "RetryDelay",
                table: "JobStateMachineInstance",
                type: "interval",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RetryDelayToken",
                table: "JobStateMachineInstance",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SlotWaitToken",
                table: "JobStateMachineInstance",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "StartedTime",
                table: "JobStateMachineInstance",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "JobStateMachineInstance",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.CreateTable(
                name: "JobAttemptStateMachineInstance",
                columns: table => new
                {
                    CorrelationId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    InstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    RetryAttempt = table.Column<int>(type: "integer", nullable: false),
                    StatusCheckToken = table.Column<Guid>(type: "uuid", nullable: true),
                    State = table.Column<string>(type: "text", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobAttemptStateMachineInstance", x => x.CorrelationId);
                });

            migrationBuilder.CreateTable(
                name: "JobTypeStateMachineInstance",
                columns: table => new
                {
                    CorrelationId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConcurrentJobLimit = table.Column<int>(type: "integer", nullable: false),
                    GlobalConcurrentJobLimit = table.Column<int>(type: "integer", nullable: true),
                    ActiveJobs = table.Column<string>(type: "text", nullable: true),
                    Instances = table.Column<string>(type: "text", nullable: true),
                    State = table.Column<string>(type: "text", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobTypeStateMachineInstance", x => x.CorrelationId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JobAttemptStateMachineInstance");

            migrationBuilder.DropTable(
                name: "JobTypeStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "AttemptId",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "JobState",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "JobTypeId",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "LastProgressLimit",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "LastProgressSequenceNumber",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "LastProgressValue",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "Reason",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "RetryDelay",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "RetryDelayToken",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "SlotWaitToken",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "StartedTime",
                table: "JobStateMachineInstance");

            migrationBuilder.DropColumn(
                name: "Version",
                table: "JobStateMachineInstance");
        }
    }
}
