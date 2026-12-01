using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MLMConquerorGlobalEdition.Repository.Migrations
{
    /// <summary>
    /// Los interruptores de pago del alta pasan de appsettings (Signup:CardEnabled, Entrax:Enabled, Entrax:Countries)
    /// a GlobalParameters, editables en el admin (Métodos de pago del alta). Nacen como estaban: tarjeta y Entrax
    /// apagados, Entrax solo para Rusia. Si un entorno ya tiene la fila, no se toca.
    /// </summary>
    public partial class PagosDelAltaEnElAdmin : Migration
    {
        private static readonly (string Clave, string Valor, string Descripcion)[] Filas =
        [
            ("Signup.CardEnabled", "false",
             "Alta: ofrecer pago con tarjeta. Ademas hace falta una pasarela que cobre de verdad (Spreedly con 3DS); sin ella no se ofrece aunque este en true."),
            ("Signup.EntraxEnabled", "false",
             "Alta: ofrecer pago en rublos por SBP (Entrax). Ademas hacen falta las credenciales de Entrax en el servidor."),
            ("Signup.EntraxCountries", "RU",
             "Alta: paises (ISO2, separados por coma) donde se ofrece Entrax.")
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var (clave, valor, descripcion) in Filas)
                migrationBuilder.Sql($"""
                    IF NOT EXISTS (SELECT 1 FROM GlobalParameters WHERE [Key] = N'{clave}')
                        INSERT INTO GlobalParameters ([Key], [Value], [Description], CreatedBy, CreationDate)
                        VALUES (N'{clave}', N'{valor}', N'{descripcion}', N'migracion',
                                CAST(SYSDATETIMEOFFSET() AT TIME ZONE 'Eastern Standard Time' AS datetime2));
                    """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (clave, _, _) in Filas)
                migrationBuilder.Sql($"DELETE FROM GlobalParameters WHERE [Key] = N'{clave}';");
        }
    }
}
