using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MLMConquerorGlobalEdition.Repository.Migrations
{
    /// <summary>
    /// Foto diaria de puntos de todos los miembros (DailyPointsSnapshots), particionada por dia. La funcion nace con
    /// una sola frontera; DailyPointsSnapshotWriter crea la de cada dia antes de escribirlo (siempre sobre una
    /// particion vacia) y funde las de los dias que salen de los 45. Clave agrupada (MemberId, SnapshotDate) alineada
    /// con la particion y comprimida por pagina.
    /// </summary>
    public partial class FotoDiariaDePuntos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("CREATE PARTITION FUNCTION pf_DailyPointsSnapshots (date) AS RANGE RIGHT FOR VALUES ('2026-01-01');");
            migrationBuilder.Sql("CREATE PARTITION SCHEME ps_DailyPointsSnapshots AS PARTITION pf_DailyPointsSnapshots ALL TO ([PRIMARY]);");
            migrationBuilder.Sql("""
                CREATE TABLE dbo.DailyPointsSnapshots (
                    SnapshotDate                 date          NOT NULL,
                    MemberId                     nvarchar(20)  NOT NULL,
                    MemberType                   int           NOT NULL,
                    AccountStatus                int           NOT NULL,
                    MembershipLevelId            int           NULL,
                    MeetsGate                    bit           NOT NULL,
                    PersonalCustomerPoints       int           NOT NULL,
                    PersonalPoints               int           NOT NULL,
                    LeftLegPoints                int           NOT NULL,
                    RightLegPoints               int           NOT NULL,
                    EnrollmentPoints             int           NOT NULL,
                    QualifiedRankId              int           NULL,
                    EligibleDualTeamPoints       int           NOT NULL,
                    EligibleEnrollmentTeamPoints int           NOT NULL,
                    ResidualAmount               decimal(19,4) NOT NULL,
                    CONSTRAINT PK_DailyPointsSnapshots PRIMARY KEY CLUSTERED (MemberId, SnapshotDate)
                        WITH (DATA_COMPRESSION = PAGE)
                ) ON ps_DailyPointsSnapshots (SnapshotDate);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TABLE dbo.DailyPointsSnapshots;");
            migrationBuilder.Sql("DROP PARTITION SCHEME ps_DailyPointsSnapshots;");
            migrationBuilder.Sql("DROP PARTITION FUNCTION pf_DailyPointsSnapshots;");
        }
    }
}
