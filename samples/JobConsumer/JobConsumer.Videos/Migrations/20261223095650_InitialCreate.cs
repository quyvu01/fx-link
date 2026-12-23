using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JobConsumer.Videos.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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
                name: "JobStateMachineInstance",
                columns: table => new
                {
                    CorrelationId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobTypeId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssemblyQualifiedName = table.Column<string>(type: "text", nullable: true),
                    Properties = table.Column<string>(type: "text", nullable: true),
                    AttemptId = table.Column<Guid>(type: "uuid", nullable: false),
                    RetryAttempt = table.Column<int>(type: "integer", nullable: false),
                    RetryDelay = table.Column<TimeSpan>(type: "interval", nullable: true),
                    Duration = table.Column<TimeSpan>(type: "interval", nullable: true),
                    ReceivedTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartedTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FaultTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "text", nullable: true),
                    ExceptionType = table.Column<string>(type: "text", nullable: true),
                    LastProgressValue = table.Column<long>(type: "bigint", nullable: true),
                    LastProgressLimit = table.Column<long>(type: "bigint", nullable: true),
                    LastProgressSequenceNumber = table.Column<long>(type: "bigint", nullable: true),
                    JobState = table.Column<string>(type: "text", nullable: true),
                    SlotWaitToken = table.Column<Guid>(type: "uuid", nullable: true),
                    RetryDelayToken = table.Column<Guid>(type: "uuid", nullable: true),
                    State = table.Column<string>(type: "text", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobStateMachineInstance", x => x.CorrelationId);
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
                name: "JobStateMachineInstance");

            migrationBuilder.DropTable(
                name: "JobTypeStateMachineInstance");
        }
    }
}
