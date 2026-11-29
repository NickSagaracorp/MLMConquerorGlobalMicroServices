using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Context;

namespace MLMConquerorGlobalEdition.Repository.Services.Commissions;

/// <summary>
/// Escribe la foto diaria de puntos (<see cref="DailyPointsSnapshot"/>) de un dia completo y saca la que paso de
/// <see cref="DiasQueSeGuardan"/> dias. Repetir un dia lo reemplaza entero.
/// </summary>
/// <remarks>
/// En SQL Server la tabla esta particionada por dia (funcion <see cref="Funcion"/>, migracion FotoDiariaDePuntos):
/// <list type="bullet">
/// <item>antes de escribir se asegura una particion vacia por cada dia de aqui a <see cref="DiasAdelantados"/>, asi
/// que partir la ultima nunca mueve filas;</item>
/// <item>el dia se carga con SqlBulkCopy en una tabla aparte (monton con TABLOCK y despues su clave agrupada
/// comprimida de una vez) y entra con SWITCH tras vaciar la particion: las pantallas solo esperan ese cambio de
/// metadatos. Con el millon de escala la escritura tarda 22 s (cargando directo en la tabla tardaba 53 s y las
/// lecturas esperaban todo ese tiempo);</item>
/// <item>los dias viejos se vacian y se funden con la particion anterior: es cambiar metadatos, no borrar filas.</item>
/// </list>
/// </remarks>
public sealed class DailyPointsSnapshotWriter
{
    public const int DiasQueSeGuardan = 45;
    public const int DiasAdelantados  = 7;

    public const string Tabla   = "DailyPointsSnapshots";
    public const string Funcion = "pf_DailyPointsSnapshots";
    public const string Esquema = "ps_DailyPointsSnapshots";

    private const int FilasPorLote = 50_000;

    private readonly AppDbContext _db;

    public DailyPointsSnapshotWriter(AppDbContext db) => _db = db;

    /// <summary>El dia mas viejo que se conserva cuando la ultima foto es <paramref name="dia"/>.</summary>
    public static DateTime PrimerDiaConservado(DateTime dia) => dia.Date.AddDays(-(DiasQueSeGuardan - 1));

    public async Task WriteAsync(DateTime dia, IReadOnlyList<DailyPointsSnapshot> filas, CancellationToken ct = default)
    {
        dia = dia.Date;
        foreach (var f in filas) f.SnapshotDate = dia;

        if (!_db.Database.IsSqlServer())
        {
            var limite = PrimerDiaConservado(dia);
            _db.DailyPointsSnapshots.RemoveRange(
                await _db.DailyPointsSnapshots.Where(s => s.SnapshotDate == dia || s.SnapshotDate < limite).ToListAsync(ct));
            _db.DailyPointsSnapshots.AddRange(filas);
            await _db.SaveChangesAsync(ct);
            _db.ChangeTracker.Clear();
            return;
        }

        await _db.Database.OpenConnectionAsync(ct);
        try
        {
            await PrepararParticionesAsync(dia, ct);

            // La carga va a una tabla aparte (sin tocar la de las pantallas) y entra con SWITCH, que solo cambia
            // metadatos: las lecturas de la foto esperan milisegundos, no lo que tarda cargar un millon de filas.
            var carga = $"{Tabla}_Carga_{dia:yyyyMMdd}";
            await CrearCargaAsync(carga, dia, ct);
            try
            {
                await CargarAsync(filas, carga, (SqlTransaction?)_db.Database.CurrentTransaction?.GetDbTransaction(), ct);
                await IndexarCargaAsync(carga, ct);

                var estrategia = _db.Database.CreateExecutionStrategy();
                await estrategia.ExecuteAsync(async () =>
                {
                    // Dentro de una transaccion ajena (las pruebas contra SQL Server) se escribe en ella.
                    var propia = _db.Database.CurrentTransaction is null;
                    var tx = _db.Database.CurrentTransaction ?? await _db.Database.BeginTransactionAsync(ct);
                    try
                    {
                        await VaciarDiaAsync(dia, ct);
                        await EntrarCargaAsync(carga, dia, ct);
                        if (propia) await tx.CommitAsync(ct);
                    }
                    finally
                    {
                        if (propia) await tx.DisposeAsync();
                    }
                });
            }
            finally
            {
                // Tras el SWITCH queda vacia. Si algo fallo antes, no se tapa ese error con el del DROP (la siguiente
                // corrida la borra al crearla).
                try { await _db.Database.ExecuteSqlRawAsync($"DROP TABLE IF EXISTS dbo.{carga};", CancellationToken.None); }
                catch (SqlException) { }
            }

            await SacarDiasViejosAsync(dia, ct);
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>Una frontera por cada dia de <paramref name="dia"/> a <paramref name="dia"/> + <see cref="DiasAdelantados"/>.</summary>
    private Task PrepararParticionesAsync(DateTime dia, CancellationToken ct) =>
        _db.Database.ExecuteSqlRawAsync($$"""
            DECLARE @d date = {0}, @fin date = DATEADD(day, {{DiasAdelantados}}, {0});
            WHILE @d <= @fin
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM sys.partition_range_values v
                               JOIN sys.partition_functions f ON f.function_id = v.function_id
                               WHERE f.name = N'{{Funcion}}' AND CAST(v.value AS date) = @d)
                BEGIN
                    ALTER PARTITION SCHEME {{Esquema}} NEXT USED [PRIMARY];
                    ALTER PARTITION FUNCTION {{Funcion}}() SPLIT RANGE (@d);
                END
                SET @d = DATEADD(day, 1, @d);
            END
            """, new object[] { dia }, ct);

    /// <summary>
    /// La tabla de carga: las mismas columnas, la misma clave y compresion, y un CHECK que la limita al dia (lo pide
    /// SWITCH para aceptarla como la particion de ese dia).
    /// </summary>
    private Task CrearCargaAsync(string carga, DateTime dia, CancellationToken ct)
    {
        var d = dia.ToString("yyyy-MM-dd");
        var siguiente = dia.AddDays(1).ToString("yyyy-MM-dd");
        return _db.Database.ExecuteSqlRawAsync($"""
            DROP TABLE IF EXISTS dbo.{carga};
            SELECT TOP (0) * INTO dbo.{carga} FROM dbo.{Tabla};
            ALTER TABLE dbo.{carga} ADD CONSTRAINT CK_{carga}
                CHECK (SnapshotDate IS NOT NULL AND SnapshotDate >= '{d}' AND SnapshotDate < '{siguiente}');
            """, ct);
    }

    /// <summary>
    /// Cargada como monton (lo mas rapido con TABLOCK), se le pone la clave agrupada comprimida de una vez: un solo
    /// ordenamiento en paralelo, en vez de ordenar y comprimir fila por fila al insertar.
    /// </summary>
    private Task IndexarCargaAsync(string carga, CancellationToken ct) =>
        _db.Database.ExecuteSqlRawAsync($"""
            ALTER TABLE dbo.{carga} ADD CONSTRAINT PK_{carga} PRIMARY KEY CLUSTERED (MemberId, SnapshotDate)
                WITH (DATA_COMPRESSION = PAGE, SORT_IN_TEMPDB = ON);
            """, ct);

    /// <summary>La carga pasa a ser la particion del dia (vacia, recien vaciada): solo metadatos.</summary>
    private Task EntrarCargaAsync(string carga, DateTime dia, CancellationToken ct) =>
        _db.Database.ExecuteSqlRawAsync($$"""
            DECLARE @p int = $PARTITION.{{Funcion}}({0});
            DECLARE @sql nvarchar(400) = N'ALTER TABLE dbo.{{carga}} SWITCH TO dbo.{{Tabla}} PARTITION ' + CAST(@p AS nvarchar(10));
            EXEC (@sql);
            """, new object[] { dia }, ct);

    private Task VaciarDiaAsync(DateTime dia, CancellationToken ct) =>
        _db.Database.ExecuteSqlRawAsync($$"""
            DECLARE @p int = $PARTITION.{{Funcion}}({0});
            DECLARE @sql nvarchar(200) = N'TRUNCATE TABLE dbo.{{Tabla}} WITH (PARTITIONS (' + CAST(@p AS nvarchar(10)) + N'))';
            EXEC (@sql);
            """, new object[] { dia }, ct);

    /// <summary>Vacia todo lo anterior a <see cref="PrimerDiaConservado"/> y funde esas fronteras.</summary>
    private Task SacarDiasViejosAsync(DateTime dia, CancellationToken ct) =>
        _db.Database.ExecuteSqlRawAsync($$"""
            DECLARE @limite date = {0}, @b date, @p int, @sql nvarchar(200);
            WHILE 1 = 1
            BEGIN
                SELECT TOP (1) @b = CAST(v.value AS date)
                FROM sys.partition_range_values v
                JOIN sys.partition_functions f ON f.function_id = v.function_id
                WHERE f.name = N'{{Funcion}}' AND CAST(v.value AS date) < @limite
                ORDER BY v.boundary_id;
                IF @@ROWCOUNT = 0 BREAK;

                SET @p = $PARTITION.{{Funcion}}(@b);
                SET @sql = N'TRUNCATE TABLE dbo.{{Tabla}} WITH (PARTITIONS (1 TO ' + CAST(@p AS nvarchar(10)) + N'))';
                EXEC (@sql);
                ALTER PARTITION FUNCTION {{Funcion}}() MERGE RANGE (@b);
            END
            """, new object[] { PrimerDiaConservado(dia) }, ct);

    private async Task CargarAsync(IReadOnlyList<DailyPointsSnapshot> filas, string carga, SqlTransaction? tx, CancellationToken ct)
    {
        // TABLOCK sobre la tabla de carga (nadie mas la usa): carga con registro minimo en el log.
        using var copia = new SqlBulkCopy((SqlConnection)_db.Database.GetDbConnection(),
            SqlBulkCopyOptions.CheckConstraints | SqlBulkCopyOptions.TableLock, tx)
        {
            DestinationTableName = carga,
            BatchSize            = FilasPorLote,
            BulkCopyTimeout      = 0
        };

        var tabla = Estructura();
        foreach (DataColumn c in tabla.Columns) copia.ColumnMappings.Add(c.ColumnName, c.ColumnName);

        for (var i = 0; i < filas.Count; i += FilasPorLote)
        {
            tabla.Clear();
            foreach (var f in filas.Skip(i).Take(FilasPorLote))
                tabla.Rows.Add(
                    f.SnapshotDate, f.MemberId, (int)f.MemberType, (int)f.AccountStatus,
                    f.MembershipLevelId is int nivel ? nivel : DBNull.Value,
                    f.MeetsGate, f.PersonalCustomerPoints, f.PersonalPoints, f.LeftLegPoints, f.RightLegPoints,
                    f.EnrollmentPoints,
                    f.QualifiedRankId is int rango ? rango : DBNull.Value,
                    f.EligibleDualTeamPoints, f.EligibleEnrollmentTeamPoints, f.ResidualAmount,
                    (object?)f.EnrollmentSponsorId ?? DBNull.Value,
                    (object?)f.DualUplineId ?? DBNull.Value,
                    f.DualSide is TreeSide lado ? (byte)lado : DBNull.Value,
                    f.PursuedRankId is int persigue ? persigue : DBNull.Value,
                    f.DualTeamPointsToUpline, f.EnrollmentPointsToUpline,
                    f.ExternalCustomerPoints, f.DualTeamSize, f.EnrollmentTeamSize, f.EnrollmentQualifiedTeamMembers,
                    f.DualTeamPoints, f.QualifiedSponsoredMembers, f.QualifiedSponsoredExternalCustomers,
                    f.EnrollmentTeamGrowth, f.DualTeamGrowth, f.EnrollmentTeamPointsGrowth, f.DualTeamPointsGrowth,
                    f.CurrentWeekIncomeGrowth, f.CurrentMonthIncomeGrowth, f.CurrentYearIncomeGrowth);
            await copia.WriteToServerAsync(tabla, ct);
        }
    }

    private static DataTable Estructura()
    {
        var t = new DataTable();
        t.Columns.Add(nameof(DailyPointsSnapshot.SnapshotDate), typeof(DateTime));
        t.Columns.Add(nameof(DailyPointsSnapshot.MemberId), typeof(string));
        t.Columns.Add(nameof(DailyPointsSnapshot.MemberType), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.AccountStatus), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.MembershipLevelId), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.MeetsGate), typeof(bool));
        t.Columns.Add(nameof(DailyPointsSnapshot.PersonalCustomerPoints), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.PersonalPoints), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.LeftLegPoints), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.RightLegPoints), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.EnrollmentPoints), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.QualifiedRankId), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.EligibleDualTeamPoints), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.EligibleEnrollmentTeamPoints), typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.ResidualAmount), typeof(decimal));
        t.Columns.Add(nameof(DailyPointsSnapshot.EnrollmentSponsorId), typeof(string));
        t.Columns.Add(nameof(DailyPointsSnapshot.DualUplineId), typeof(string));
        t.Columns.Add(nameof(DailyPointsSnapshot.DualSide), typeof(byte));
        t.Columns.Add(nameof(DailyPointsSnapshot.PursuedRankId), typeof(int));
        foreach (var n in new[]
                 {
                     nameof(DailyPointsSnapshot.DualTeamPointsToUpline), nameof(DailyPointsSnapshot.EnrollmentPointsToUpline),
                     nameof(DailyPointsSnapshot.ExternalCustomerPoints), nameof(DailyPointsSnapshot.DualTeamSize),
                     nameof(DailyPointsSnapshot.EnrollmentTeamSize), nameof(DailyPointsSnapshot.EnrollmentQualifiedTeamMembers),
                     nameof(DailyPointsSnapshot.DualTeamPoints), nameof(DailyPointsSnapshot.QualifiedSponsoredMembers),
                     nameof(DailyPointsSnapshot.QualifiedSponsoredExternalCustomers), nameof(DailyPointsSnapshot.EnrollmentTeamGrowth),
                     nameof(DailyPointsSnapshot.DualTeamGrowth), nameof(DailyPointsSnapshot.EnrollmentTeamPointsGrowth),
                     nameof(DailyPointsSnapshot.DualTeamPointsGrowth)
                 })
            t.Columns.Add(n, typeof(int));
        t.Columns.Add(nameof(DailyPointsSnapshot.CurrentWeekIncomeGrowth), typeof(decimal));
        t.Columns.Add(nameof(DailyPointsSnapshot.CurrentMonthIncomeGrowth), typeof(decimal));
        t.Columns.Add(nameof(DailyPointsSnapshot.CurrentYearIncomeGrowth), typeof(decimal));
        return t;
    }
}
