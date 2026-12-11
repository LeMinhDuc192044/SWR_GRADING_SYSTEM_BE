using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemapAssignmentStatuses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE assignments SET assignment_status = 1 WHERE assignment_status = 2;
                UPDATE assignments SET assignment_status = 2 WHERE assignment_status = 3;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE assignments SET assignment_status = 3 WHERE assignment_status = 2;
                """);
        }
    }
}
