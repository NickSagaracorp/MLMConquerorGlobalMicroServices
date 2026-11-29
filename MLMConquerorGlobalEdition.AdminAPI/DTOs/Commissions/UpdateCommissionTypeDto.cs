namespace MLMConquerorGlobalEdition.AdminAPI.DTOs.Commissions;

/// <summary>
/// PUT de un tipo de comision. Solo se cambia lo que llega: un campo que no viene en el cuerpo (null) conserva su
/// valor. Antes el API copiaba todos los campos y la pantalla mandaba solo algunos, asi que guardar el Presidential le
/// ponia LifeTimeRank = 0 (dejaba de pagarse) y guardar un Matching le ponia ResidualOverCommissionType = 0 (se apagaba).
/// </summary>
/// <remarks>
/// <see cref="Description"/>, <see cref="Amount"/> y <see cref="AmountPromo"/> admiten null como valor (sin descripcion,
/// solo porcentaje, sin promocion): para ellos cuenta si el campo VINO en el JSON (el deserializador solo llama al
/// setter de lo que viene), no si es null. Asi <c>{ "amountPromo": null }</c> termina la promocion y un cuerpo sin
/// <c>amount</c> no lo borra. La pantalla del admin manda siempre todos los campos.
/// </remarks>
public class UpdateCommissionTypeDto
{
    public int? CommissionCategoryId { get; set; }
    public string? Name { get; set; }
    public string? Description { get => _description; set { _description = value; DescriptionSent = true; } }
    public decimal? Percentage { get; set; }
    public decimal? Amount { get => _amount; set { _amount = value; AmountSent = true; } }
    public decimal? AmountPromo { get => _amountPromo; set { _amountPromo = value; AmountPromoSent = true; } }
    public int? PaymentDelayDays { get; set; }
    public bool? IsActive { get; set; }
    public bool? IsRealTime { get; set; }
    public bool? IsPaidOnSignup { get; set; }
    public bool? IsPaidOnRenewal { get; set; }
    public bool? Cummulative { get; set; }
    public int? TriggerOrder { get; set; }
    public int? NewMembers { get; set; }
    public int? DaysAfterJoining { get; set; }
    public int? MembersRebill { get; set; }
    public int? LifeTimeRank { get; set; }
    public int? CurrentRank { get; set; }
    public int? LevelNo { get; set; }
    public bool? ResidualBased { get; set; }
    public int? ResidualOverCommissionType { get; set; }
    public double? ResidualPercentage { get; set; }
    public int? PersonalPoints { get; set; }
    public int? TeamPoints { get; set; }
    public double? MaxTeamPointsPerBranch { get; set; }
    public int? EnrollmentTeam { get; set; }
    public double? MaxEnrollmentTeamPointsPerBranch { get; set; }
    public int? ExternalMembers { get; set; }
    public int? SponsoredMembers { get; set; }
    public int? ReverseId { get; set; }

    private string? _description;
    private decimal? _amount;
    private decimal? _amountPromo;

    /// <summary>True si el cuerpo traia <see cref="Description"/> (aunque fuera null).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool DescriptionSent { get; private set; }
    /// <summary>True si el cuerpo traia <see cref="Amount"/> (aunque fuera null).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool AmountSent { get; private set; }
    /// <summary>True si el cuerpo traia <see cref="AmountPromo"/> (aunque fuera null).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool AmountPromoSent { get; private set; }
}
