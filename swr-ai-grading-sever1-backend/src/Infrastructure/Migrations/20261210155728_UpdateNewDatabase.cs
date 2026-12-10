using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class UpdateNewDatabase : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_failing_rubrics_examinations_examination_id",
                table: "failing_rubrics");

            migrationBuilder.DropColumn(
                name: "updated_date",
                table: "failing_rubrics");

            migrationBuilder.RenameColumn(
                name: "examination_id",
                table: "failing_rubrics",
                newName: "ExaminationId");

            migrationBuilder.RenameIndex(
                name: "IX_failing_rubrics_examination_id",
                table: "failing_rubrics",
                newName: "IX_failing_rubrics_ExaminationId");

            migrationBuilder.AlterColumn<Guid>(
                name: "ExaminationId",
                table: "failing_rubrics",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<bool>(
                name: "is_current",
                table: "failing_rubrics",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "uploaded_by_id",
                table: "failing_rubrics",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "failing_rubrics",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "given_file_id",
                table: "examinations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "given_file",
                columns: table => new
                {
                    given_file_id = table.Column<Guid>(type: "uuid", nullable: false),
                    display_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    storage_path = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    is_current = table.Column<bool>(type: "boolean", nullable: false),
                    created_date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    uploaded_by_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_given_file", x => x.given_file_id);
                    table.ForeignKey(
                        name: "FK_given_file_staff_uploaded_by_id",
                        column: x => x.uploaded_by_id,
                        principalTable: "staff",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_failing_rubrics_uploaded_by_id",
                table: "failing_rubrics",
                column: "uploaded_by_id");

            migrationBuilder.CreateIndex(
                name: "IX_examinations_given_file_id",
                table: "examinations",
                column: "given_file_id");

            migrationBuilder.CreateIndex(
                name: "IX_given_file_uploaded_by_id",
                table: "given_file",
                column: "uploaded_by_id");

            migrationBuilder.AddForeignKey(
                name: "FK_examinations_given_file_given_file_id",
                table: "examinations",
                column: "given_file_id",
                principalTable: "given_file",
                principalColumn: "given_file_id");

            migrationBuilder.AddForeignKey(
                name: "FK_failing_rubrics_examinations_ExaminationId",
                table: "failing_rubrics",
                column: "ExaminationId",
                principalTable: "examinations",
                principalColumn: "examination_id");

            migrationBuilder.AddForeignKey(
                name: "FK_failing_rubrics_staff_uploaded_by_id",
                table: "failing_rubrics",
                column: "uploaded_by_id",
                principalTable: "staff",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_examinations_given_file_given_file_id",
                table: "examinations");

            migrationBuilder.DropForeignKey(
                name: "FK_failing_rubrics_examinations_ExaminationId",
                table: "failing_rubrics");

            migrationBuilder.DropForeignKey(
                name: "FK_failing_rubrics_staff_uploaded_by_id",
                table: "failing_rubrics");

            migrationBuilder.DropTable(
                name: "given_file");

            migrationBuilder.DropIndex(
                name: "IX_failing_rubrics_uploaded_by_id",
                table: "failing_rubrics");

            migrationBuilder.DropIndex(
                name: "IX_examinations_given_file_id",
                table: "examinations");

            migrationBuilder.DropColumn(
                name: "is_current",
                table: "failing_rubrics");

            migrationBuilder.DropColumn(
                name: "uploaded_by_id",
                table: "failing_rubrics");

            migrationBuilder.DropColumn(
                name: "version",
                table: "failing_rubrics");

            migrationBuilder.DropColumn(
                name: "given_file_id",
                table: "examinations");

            migrationBuilder.RenameColumn(
                name: "ExaminationId",
                table: "failing_rubrics",
                newName: "examination_id");

            migrationBuilder.RenameIndex(
                name: "IX_failing_rubrics_ExaminationId",
                table: "failing_rubrics",
                newName: "IX_failing_rubrics_examination_id");

            migrationBuilder.AlterColumn<Guid>(
                name: "examination_id",
                table: "failing_rubrics",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "updated_date",
                table: "failing_rubrics",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddForeignKey(
                name: "FK_failing_rubrics_examinations_examination_id",
                table: "failing_rubrics",
                column: "examination_id",
                principalTable: "examinations",
                principalColumn: "examination_id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
