using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MLMConquerorGlobalEdition.Repository.Migrations
{
    /// <summary>
    /// Decisión de Nick (30-nov-2026): el ruteo de los cobros con tarjeta entre gateways lo hace Spreedly (Workflows),
    /// no el MLM. Siembra el interruptor Billing.CardRouting en "Spreedly"; "Rules" vuelve al motor de ruteo propio
    /// de Billing, que se conserva. Se cambia en el admin (Billing → Gateways). Si un entorno ya tiene la fila, no se
    /// toca. Sin cambio de esquema: CardProcessor.SpreedlyWorkflow (8) se guarda como int, como el resto del enum.
    /// </summary>
    public partial class RuteoDeTarjetaPorSpreedly : Migration
    {
        private const string Clave = "Billing.CardRouting";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"""
                IF NOT EXISTS (SELECT 1 FROM GlobalParameters WHERE [Key] = N'{Clave}')
                    INSERT INTO GlobalParameters ([Key], [Value], [Description], CreatedBy, CreationDate)
                    VALUES (N'{Clave}', N'Spreedly',
                            N'Billing: quien rutea los cobros con tarjeta. Spreedly = Spreedly elige el gateway con sus Workflows (por defecto); Rules = motor de ruteo propio (reglas por pais, splits, fallbacks).',
                            N'migracion',
                            CAST(SYSDATETIMEOFFSET() AT TIME ZONE 'Eastern Standard Time' AS datetime2));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"DELETE FROM GlobalParameters WHERE [Key] = N'{Clave}';");
        }
    }
}
