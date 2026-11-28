using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace MLMConquerorGlobalEdition.Repository.Migrations
{
    /// <inheritdoc />
    public partial class RecompraYLogroDeRango : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "RebillDeadline",
                table: "CommissionEarnings",
                type: "datetime2",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MemberRankAchievementStates",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MemberId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    HighestAwardedSortOrder = table.Column<int>(type: "int", nullable: false),
                    IsBaseline = table.Column<bool>(type: "bit", nullable: false),
                    LastUpdateDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreationDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MemberRankAchievementStates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MemberRankStreaks",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    MemberId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    RankDefinitionId = table.Column<int>(type: "int", nullable: false),
                    StreakStart = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastQualifiedDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreationDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MemberRankStreaks", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "CommissionCategories",
                columns: new[] { "Id", "CreatedBy", "CreationDate", "Description", "IsActive", "LastUpdateBy", "LastUpdateDate", "Name" },
                values: new object[] { 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), "One-time bonus per rank once its qualification period of consecutive days is met (comp plan p. 12, 14, 16).", true, null, null, "Rank Achievement Bonus" });

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 5,
                column: "LifetimeHoldingDuration",
                value: 7);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 6,
                column: "LifetimeHoldingDuration",
                value: 14);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 7,
                column: "LifetimeHoldingDuration",
                value: 14);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 8,
                column: "LifetimeHoldingDuration",
                value: 14);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 9,
                column: "LifetimeHoldingDuration",
                value: 14);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 10,
                column: "LifetimeHoldingDuration",
                value: 21);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 11,
                column: "LifetimeHoldingDuration",
                value: 28);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 12,
                column: "LifetimeHoldingDuration",
                value: 35);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 13,
                column: "LifetimeHoldingDuration",
                value: 42);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 14,
                column: "LifetimeHoldingDuration",
                value: 42);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 15,
                column: "LifetimeHoldingDuration",
                value: 56);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 16,
                column: "LifetimeHoldingDuration",
                value: 63);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 17,
                column: "LifetimeHoldingDuration",
                value: 70);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 18,
                column: "LifetimeHoldingDuration",
                value: 84);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 19,
                column: "LifetimeHoldingDuration",
                value: 84);

            migrationBuilder.InsertData(
                table: "CommissionTypes",
                columns: new[] { "Id", "Amount", "AmountPromo", "CommissionCategoryId", "CreatedBy", "CreationDate", "Cummulative", "CurrentRank", "DaysAfterJoining", "Description", "EnrollmentTeam", "ExternalMembers", "IsActive", "IsEnrollmentBased", "IsPaidOnRenewal", "IsPaidOnSignup", "IsRealTime", "IsSponsorBonus", "LastUpdateBy", "LastUpdateDate", "LevelNo", "LifeTimeRank", "MaxEnrollmentTeamPointsPerBranch", "MaxTeamPointsPerBranch", "MembersRebill", "Name", "NewMembers", "PaymentDelayDays", "Percentage", "PersonalPoints", "ResidualBased", "ResidualOverCommissionType", "ResidualPercentage", "ReverseId", "SponsoredMembers", "TeamPoints", "TriggerOrder" },
                values: new object[,]
                {
                    { 105, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Silver (rank 1) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 1, 0.5, 0.5, 0, "Rank Achievement Bonus – Silver", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 106, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Gold (rank 2) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 2, 0.5, 0.5, 0, "Rank Achievement Bonus – Gold", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 107, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Platinum (rank 3) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 3, 0.5, 0.5, 0, "Rank Achievement Bonus – Platinum", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 108, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Titanium (rank 4) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 4, 0.5, 0.5, 0, "Rank Achievement Bonus – Titanium", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 109, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Jade (rank 5) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 5, 0.5, 0.5, 0, "Rank Achievement Bonus – Jade", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 110, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Pearl (rank 6) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 6, 0.5, 0.5, 0, "Rank Achievement Bonus – Pearl", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 111, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Emerald (rank 7) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 7, 0.5, 0.5, 0, "Rank Achievement Bonus – Emerald", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 112, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Ruby (rank 8) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 8, 0.5, 0.5, 0, "Rank Achievement Bonus – Ruby", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 113, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Sapphire (rank 9) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 9, 0.5, 0.5, 0, "Rank Achievement Bonus – Sapphire", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 114, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Diamond (rank 10) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 10, 0.5, 0.5, 0, "Rank Achievement Bonus – Diamond", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 115, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Double Diamond (rank 11) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 11, 0.5, 0.5, 0, "Rank Achievement Bonus – Double Diamond", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 116, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Triple Diamond (rank 12) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 12, 0.5, 0.5, 0, "Rank Achievement Bonus – Triple Diamond", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 117, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Blue Diamond (rank 13) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 13, 0.5, 0.5, 0, "Rank Achievement Bonus – Blue Diamond", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 118, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Black Diamond (rank 14) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 14, 0.5, 0.5, 0, "Rank Achievement Bonus – Black Diamond", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 119, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Royal (rank 15) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 15, 0.5, 0.5, 0, "Rank Achievement Bonus – Royal", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 120, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Double Royal (rank 16) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 16, 0.5, 0.5, 0, "Rank Achievement Bonus – Double Royal", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 121, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Triple Royal (rank 17) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 17, 0.5, 0.5, 0, "Rank Achievement Bonus – Triple Royal", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 122, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Blue Royal (rank 18) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 18, 0.5, 0.5, 0, "Rank Achievement Bonus – Blue Royal", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 },
                    { 123, 0m, null, 10, "seed", new DateTime(2026, 3, 16, 0, 0, 0, 0, DateTimeKind.Utc), false, 0, 0, "One-time bonus when Black Royal (rank 19) is achieved: qualified the consecutive days of its qualification period. Amount from RankRequirement.RankBonus.", 0, 0, true, false, false, false, false, false, null, null, 0, 19, 0.5, 0.5, 0, "Rank Achievement Bonus – Black Royal", 0, 0, 0m, 0, false, 0, 0.0, 0, 0, 0, 0 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_CommissionEarnings_OnHold_Deadline",
                table: "CommissionEarnings",
                column: "RebillDeadline",
                filter: "[Status] = 4 AND [IsDeleted] = 0")
                .Annotation("SqlServer:Include", new[] { "SourceMemberId", "EarnedDate" });

            migrationBuilder.CreateIndex(
                name: "IX_MemberRankAchievementStates_MemberId",
                table: "MemberRankAchievementStates",
                column: "MemberId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MemberRankStreaks_MemberId_RankDefinitionId",
                table: "MemberRankStreaks",
                columns: new[] { "MemberId", "RankDefinitionId" },
                unique: true);

            // Punto de partida del Rank Achievement Bonus: el rango de por vida de cada uno cuenta como ya
            // logrado. Sin esto, el primer cierre pagaria de golpe todos los rangos alcanzados antes.
            migrationBuilder.Sql(@"
INSERT INTO MemberRankAchievementStates (MemberId, HighestAwardedSortOrder, IsBaseline, LastUpdateDate, CreationDate, CreatedBy)
SELECT h.MemberId, MAX(d.SortOrder), 1, GETDATE(), GETDATE(), 'baseline'
FROM MemberRankHistories h
JOIN RankDefinitions d ON d.Id = h.RankDefinitionId
WHERE h.IsDeleted = 0 AND d.SortOrder > 0
  AND NOT EXISTS (SELECT 1 FROM MemberRankAchievementStates s WHERE s.MemberId = h.MemberId)
GROUP BY h.MemberId;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MemberRankAchievementStates");

            migrationBuilder.DropTable(
                name: "MemberRankStreaks");

            migrationBuilder.DropIndex(
                name: "IX_CommissionEarnings_OnHold_Deadline",
                table: "CommissionEarnings");

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 105);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 106);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 107);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 108);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 109);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 110);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 111);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 112);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 113);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 114);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 115);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 116);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 117);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 118);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 119);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 120);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 121);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 122);

            migrationBuilder.DeleteData(
                table: "CommissionTypes",
                keyColumn: "Id",
                keyValue: 123);

            migrationBuilder.DeleteData(
                table: "CommissionCategories",
                keyColumn: "Id",
                keyValue: 10);

            migrationBuilder.DropColumn(
                name: "RebillDeadline",
                table: "CommissionEarnings");

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 5,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 6,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 7,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 8,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 9,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 10,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 11,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 12,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 13,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 14,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 15,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 16,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 17,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 18,
                column: "LifetimeHoldingDuration",
                value: 0);

            migrationBuilder.UpdateData(
                table: "RankRequirements",
                keyColumn: "Id",
                keyValue: 19,
                column: "LifetimeHoldingDuration",
                value: 0);
        }
    }
}
