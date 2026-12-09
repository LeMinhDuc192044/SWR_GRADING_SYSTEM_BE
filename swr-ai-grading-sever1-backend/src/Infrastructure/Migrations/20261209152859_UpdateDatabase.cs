using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UpdateDatabase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "name",
                table: "diagrams",
                type: "text",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.CreateTable(
                name: "failing_rubrics",
                columns: table => new
                {
                    failing_rubric_id = table.Column<Guid>(type: "uuid", nullable: false),
                    file_url = table.Column<string>(type: "text", nullable: false),
                    created_date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    updated_date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    file_description = table.Column<string>(type: "text", nullable: true),
                    examination_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_failing_rubrics", x => x.failing_rubric_id);
                    table.ForeignKey(
                        name: "FK_failing_rubrics_examinations_examination_id",
                        column: x => x.examination_id,
                        principalTable: "examinations",
                        principalColumn: "examination_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "grading_session_student_submission",
                columns: table => new
                {
                    submission_id = table.Column<Guid>(type: "uuid", nullable: false),
                    grading_session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    grading_session_type = table.Column<int>(type: "integer", nullable: false),
                    submission_status = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_grading_session_student_submission", x => new { x.submission_id, x.grading_session_id });
                    table.ForeignKey(
                        name: "FK_grading_session_student_submission_grading_sessions_grading~",
                        column: x => x.grading_session_id,
                        principalTable: "grading_sessions",
                        principalColumn: "grading_session_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_grading_session_student_submission_student_submission_submi~",
                        column: x => x.submission_id,
                        principalTable: "student_submission",
                        principalColumn: "submission_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "failing_criteria",
                columns: table => new
                {
                    failing_criteria_id = table.Column<Guid>(type: "uuid", nullable: false),
                    failing_description = table.Column<string>(type: "text", nullable: false),
                    created_date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    failing_rubric_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_failing_criteria", x => x.failing_criteria_id);
                    table.ForeignKey(
                        name: "FK_failing_criteria_failing_rubrics_failing_rubric_id",
                        column: x => x.failing_rubric_id,
                        principalTable: "failing_rubrics",
                        principalColumn: "failing_rubric_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_failing_criteria_failing_rubric_id",
                table: "failing_criteria",
                column: "failing_rubric_id");

            migrationBuilder.CreateIndex(
                name: "IX_failing_rubrics_examination_id",
                table: "failing_rubrics",
                column: "examination_id");

            migrationBuilder.CreateIndex(
                name: "IX_grading_session_student_submission_grading_session_id",
                table: "grading_session_student_submission",
                column: "grading_session_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "failing_criteria");

            migrationBuilder.DropTable(
                name: "grading_session_student_submission");

            migrationBuilder.DropTable(
                name: "failing_rubrics");

            migrationBuilder.AlterColumn<string>(
                name: "name",
                table: "diagrams",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "text");
        }
    }
}
