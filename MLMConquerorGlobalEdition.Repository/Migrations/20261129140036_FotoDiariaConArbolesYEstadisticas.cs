using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MLMConquerorGlobalEdition.Repository.Migrations
{
    /// <inheritdoc />
    public partial class FotoDiariaConArbolesYEstadisticas : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "CurrentMonthIncomeGrowth",
                table: "DailyPointsSnapshots",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "CurrentWeekIncomeGrowth",
                table: "DailyPointsSnapshots",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "CurrentYearIncomeGrowth",
                table: "DailyPointsSnapshots",
                type: "decimal(19,4)",
                precision: 19,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<byte>(
                name: "DualSide",
                table: "DailyPointsSnapshots",
                type: "tinyint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DualTeamGrowth",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "DualTeamPoints",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "DualTeamPointsGrowth",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "DualTeamPointsToUpline",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "DualTeamSize",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "DualUplineId",
                table: "DailyPointsSnapshots",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EnrollmentPointsToUpline",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "EnrollmentQualifiedTeamMembers",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "EnrollmentSponsorId",
                table: "DailyPointsSnapshots",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EnrollmentTeamGrowth",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "EnrollmentTeamPointsGrowth",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "EnrollmentTeamSize",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ExternalCustomerPoints",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "PursuedRankId",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QualifiedSponsoredExternalCustomers",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "QualifiedSponsoredMembers",
                table: "DailyPointsSnapshots",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CurrentMonthIncomeGrowth",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "CurrentWeekIncomeGrowth",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "CurrentYearIncomeGrowth",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "DualSide",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "DualTeamGrowth",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "DualTeamPoints",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "DualTeamPointsGrowth",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "DualTeamPointsToUpline",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "DualTeamSize",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "DualUplineId",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "EnrollmentPointsToUpline",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "EnrollmentQualifiedTeamMembers",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "EnrollmentSponsorId",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "EnrollmentTeamGrowth",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "EnrollmentTeamPointsGrowth",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "EnrollmentTeamSize",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "ExternalCustomerPoints",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "PursuedRankId",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "QualifiedSponsoredExternalCustomers",
                table: "DailyPointsSnapshots");

            migrationBuilder.DropColumn(
                name: "QualifiedSponsoredMembers",
                table: "DailyPointsSnapshots");
        }
    }
}
