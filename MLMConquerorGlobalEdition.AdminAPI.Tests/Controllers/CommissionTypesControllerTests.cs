using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using MLMConquerorGlobalEdition.AdminAPI.Controllers;
using MLMConquerorGlobalEdition.AdminAPI.DTOs.Commissions;
using MLMConquerorGlobalEdition.AdminAPI.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Commission;
using MLMConquerorGlobalEdition.Repository.Context;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.AdminAPI.Tests.Controllers;

/// <summary>
/// /admin/config/commission-types: el PUT cambia solo lo que llega. Antes copiaba todos los campos y la pantalla mandaba
/// algunos: guardar el Presidential le ponia LifeTimeRank = 0 (dejaba de pagarse) y guardar un Matching le ponia
/// ResidualOverCommissionType = 0 (se apagaba sin aviso).
/// </summary>
public class CommissionTypesControllerTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Como llega del cuerpo JSON: el deserializador solo pone lo que viene.</summary>
    private static UpdateCommissionTypeDto Cuerpo(string json) => JsonSerializer.Deserialize<UpdateCommissionTypeDto>(json, Web)!;

    private static CommissionTypesController Controlador(AppDbContext db) => new(db, new NoOpCacheService())
    {
        ControllerContext = new ControllerContext { HttpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext() }
    };

    private static CommissionType Presidential() => new()
    {
        Id = 28, CommissionCategoryId = 4, Name = "Presidential Bonus", Description = "20% second leg",
        Percentage = 20, LifeTimeRank = 5, PaymentDelayDays = 15, IsActive = true, CreatedBy = "seed"
    };

    private static CommissionType Matching() => new()
    {
        Id = 90, CommissionCategoryId = 3, Name = "Matching", ResidualBased = true, ResidualOverCommissionType = 7,
        ResidualPercentage = 10, Amount = 0, AmountPromo = 5, IsActive = true, CreatedBy = "seed"
    };

    private static CommissionType Dtr(int id, int rango, bool activo = true) => new()
    {
        Id = id, CommissionCategoryId = 3, Name = $"DTR {id}", ResidualBased = true, CurrentRank = rango, Amount = 4,
        IsActive = activo, CreatedBy = "seed"
    };

    [Fact]
    public async Task Guardar_solo_el_porcentaje_del_Presidential_no_le_borra_el_rango_de_por_vida()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(Presidential());
        await db.SaveChangesAsync();

        var r = await Controlador(db).Update(28, Cuerpo("""{ "percentage": 25 }"""));

        r.Should().BeOfType<OkObjectResult>();
        var t = db.CommissionTypes.Single();
        (t.Percentage, t.LifeTimeRank, t.PaymentDelayDays, t.IsActive, t.Name, t.Description)
            .Should().Be((25m, 5, 15, true, "Presidential Bonus", "20% second leg"));
    }

    [Fact]
    public async Task Guardar_un_Matching_no_lo_apaga_y_se_pueden_editar_su_base_y_su_porcentaje()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.AddRange(Matching(), Dtr(7, 1), Dtr(8, 2));
        await db.SaveChangesAsync();

        await Controlador(db).Update(90, Cuerpo("""{ "name": "Matching 12" }"""));
        var t = db.CommissionTypes.Single(x => x.Id == 90);
        (t.ResidualOverCommissionType, t.ResidualPercentage, t.ResidualBased, t.AmountPromo).Should().Be((7, 10d, true, 5m));

        await Controlador(db).Update(90, Cuerpo("""{ "residualOverCommissionType": 8, "residualPercentage": 12.5 }"""));
        (t.ResidualOverCommissionType, t.ResidualPercentage, t.Name).Should().Be((8, 12.5d, "Matching 12"));
    }

    [Fact]
    public async Task Amount_y_AmountPromo_en_null_se_aplican_solo_si_vienen_en_el_cuerpo()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(Matching());
        await db.SaveChangesAsync();

        await Controlador(db).Update(90, Cuerpo("""{ "percentage": 1 }"""));
        db.CommissionTypes.Single().AmountPromo.Should().Be(5m, "un cuerpo sin amountPromo no lo borra");

        await Controlador(db).Update(90, Cuerpo("""{ "amountPromo": null }"""));
        db.CommissionTypes.Single().AmountPromo.Should().BeNull("null explicito termina la promocion");
        db.CommissionTypes.Single().Amount.Should().Be(0m);
    }

    [Fact]
    public async Task Se_puede_reactivar_un_tipo_sin_tocar_nada_mas()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.Add(Presidential());
        await db.SaveChangesAsync();
        await Controlador(db).Delete(28);
        db.CommissionTypes.Single().IsActive.Should().BeFalse();

        await Controlador(db).Update(28, Cuerpo("""{ "isActive": true }"""));

        var t = db.CommissionTypes.Single();
        (t.IsActive, t.LifeTimeRank, t.Percentage).Should().Be((true, 5, 20m));
    }

    [Fact]
    public async Task No_deja_dos_tipos_del_residual_activos_con_el_mismo_rango()
    {
        await using var db = InMemoryDbHelper.Create();
        db.CommissionTypes.AddRange(Dtr(7, 1), Dtr(30, 1, activo: false));
        await db.SaveChangesAsync();

        var r = await Controlador(db).Update(30, Cuerpo("""{ "isActive": true }"""));

        var bad = r.Should().BeOfType<BadRequestObjectResult>().Subject;
        ((ApiResponse<CommissionTypeDto>)bad.Value!).ErrorCode.Should().Be("AMBIGUOUS_RESIDUAL_TYPES");
        db.ChangeTracker.Clear();
        db.CommissionTypes.Single(x => x.Id == 30).IsActive.Should().BeFalse();

        // Un tipo de Matching (ResidualOverCommissionType > 0) no choca con el DTR aunque tenga el mismo CurrentRank.
        (await Controlador(db).Create(new CreateCommissionTypeDto
        {
            CommissionCategoryId = 3, Name = "Matching 2", ResidualBased = true, ResidualOverCommissionType = 7,
            ResidualPercentage = 5, CurrentRank = 1
        })).Should().BeOfType<CreatedAtActionResult>();
    }
}
