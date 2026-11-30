using Microsoft.Data.SqlClient;
using MLMConquerorGlobalEdition.Repository.Migrations.Infraestructura;
using MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Features.Signups;

/// <summary>
/// El SQL de la migracion TraduccionesDeProducto contra SQL Server, dentro de una transaccion que se deshace:
/// compila, el hash de C# es el de HASHBYTES, inserta solo donde la descripcion en ingles es la traducida y
/// no repite filas.
/// </summary>
public class SqlServerTraduccionesInicialesTests
{
    private static async Task<object?> EscalarAsync(SqlConnection c, SqlTransaction tx, string sql)
    {
        await using var cmd = new SqlCommand(sql, c, tx);
        return await cmd.ExecuteScalarAsync();
    }

    [SqlServerFact]
    public async Task El_hash_de_csharp_es_el_de_HASHBYTES_sobre_nvarchar()
    {
        await using var c = new SqlConnection(SqlServerTestDb.ConnectionString);
        await c.OpenAsync();
        await using var cmd = new SqlCommand("SELECT CONVERT(varchar(64), HASHBYTES('SHA2_256', @t), 2)", c);
        const string texto = "Traducción ™ \U0001F525 d'offres";
        cmd.Parameters.Add(new SqlParameter("@t", System.Data.SqlDbType.NVarChar, -1) { Value = texto });

        (await cmd.ExecuteScalarAsync()).Should().Be(TraduccionesInicialesDeProducto.Hash(texto));
    }

    [SqlServerFact]
    public async Task Inserta_solo_si_el_ingles_es_el_traducido_y_no_repite()
    {
        await using var c = new SqlConnection(SqlServerTestDb.ConnectionString);
        await c.OpenAsync();
        if (await EscalarAsync(c, null!, "SELECT OBJECT_ID(N'dbo.ProductTranslations')") is DBNull)
            throw new InvalidOperationException("Falta la migracion TraduccionesDeProducto en la base de pruebas.");

        await using var tx = (SqlTransaction)await c.BeginTransactionAsync();
        try
        {
            var ids = string.Join(",", TraduccionesInicialesDeProducto.Productos.Select(p => $"N'{p.Id}'"));
            await EscalarAsync(c, tx, $"DELETE FROM ProductTranslations WHERE ProductId IN ({ids})");

            // Uno de los productos con otra descripcion en ingles: ese no recibe traducciones.
            var cambiado = TraduccionesInicialesDeProducto.Productos[1];
            await EscalarAsync(c, tx, $"UPDATE Products SET Description = Description + N' (editada)' WHERE Id = N'{cambiado.Id}'");

            // Cuantos productos de la lista tienen hoy EXACTAMENTE el ingles traducido en esta base.
            var coinciden = 0;
            foreach (var p in TraduccionesInicialesDeProducto.Productos)
                if ((int)(await EscalarAsync(c, tx,
                        $"SELECT COUNT(*) FROM Products WHERE Id = N'{p.Id}' AND HASHBYTES('SHA2_256', Description) = 0x{p.HashDelIngles}"))! == 1)
                    coinciden++;

            await EscalarAsync(c, tx, TraduccionesInicialesDeProducto.Sql());
            await EscalarAsync(c, tx, TraduccionesInicialesDeProducto.Sql());

            ((int)(await EscalarAsync(c, tx, $"SELECT COUNT(*) FROM ProductTranslations WHERE ProductId IN ({ids})"))!)
                .Should().Be(coinciden * 8, "ocho idiomas por producto cuyo ingles coincide, sin repetir al correr dos veces");
            ((int)(await EscalarAsync(c, tx, $"SELECT COUNT(*) FROM ProductTranslations WHERE ProductId = N'{cambiado.Id}'"))!)
                .Should().Be(0, "si el ingles cambio, la traduccion ya no dice lo mismo");

            var turbo = TraduccionesInicialesDeProducto.Productos.Single(p => p.Id.EndsWith("4"));
            var guardado = await EscalarAsync(c, tx, $"SELECT Description FROM ProductTranslations WHERE ProductId = N'{turbo.Id}' AND LanguageCode = N'fr'");
            if (guardado is string html)
                html.Should().Be(TraduccionesInicialesDeProducto.Html(turbo, "fr"), "sin perder el emoji ni las comillas");
        }
        finally
        {
            await tx.RollbackAsync();
        }
    }
}
