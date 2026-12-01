namespace MLMConquerorGlobalEdition.AdminAPI.DTOs.SignupPaymentMethods;

/// <summary>Los interruptores de pago del alta tal como están en GlobalParameters, con el último cambio.</summary>
public sealed class SignupPaymentMethodsDto
{
    public bool                  CardEnabled     { get; set; }
    public bool                  EntraxEnabled   { get; set; }
    public IReadOnlyList<string> EntraxCountries { get; set; } = [];
    public DateTime?             LastUpdateDate  { get; set; }
    public string?               LastUpdateBy    { get; set; }
}

public sealed class UpdateSignupPaymentMethodsRequest
{
    public bool         CardEnabled     { get; set; }
    public bool         EntraxEnabled   { get; set; }
    public List<string> EntraxCountries { get; set; } = [];
}
