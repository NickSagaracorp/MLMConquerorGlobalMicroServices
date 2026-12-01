using Microsoft.Extensions.Configuration;
using MLMConquerorGlobalEdition.Repository.Services.Signup;
using MLMConquerorGlobalEdition.SharedKernel.Billing;
using MLMConquerorGlobalEdition.SignupAPI.Services;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Helpers;

/// <summary>
/// Los interruptores de pago del alta que fija el admin (GlobalParameters), fijos para una prueba. Sin lector, el
/// alta los toma apagados (falla cerrada).
/// </summary>
internal sealed class PagosDelAltaFijos : ILectorDePagosDelAlta
{
    public PagosDelAltaFijos(InterruptoresDePagoDelAlta valores) => Valores = valores;

    public InterruptoresDePagoDelAlta Valores { get; }

    public int Lecturas { get; private set; }

    public Task<InterruptoresDePagoDelAlta> LeerAsync(CancellationToken ct = default)
    {
        Lecturas++;
        return Task.FromResult(Valores);
    }

    /// <summary>Lo que diría el admin con estos valores crudos en GlobalParameters.</summary>
    public static PagosDelAltaFijos Guardados(Dictionary<string, string?> valores) => new(InterruptoresDePagoDelAlta.Desde(valores));

    /// <summary>Entrax encendido en el admin para esos países (vacío = los de por defecto, RU).</summary>
    public static PagosDelAltaFijos ConEntrax(string? paises = null) => Guardados(new()
    {
        [InterruptoresDePagoDelAlta.ClaveEntrax]       = "true",
        [InterruptoresDePagoDelAlta.ClavePaisesEntrax] = paises
    });
}

/// <summary>
/// El interruptor de la tarjeta del alta (GlobalParameters <c>Signup.CardEnabled</c>) para las pruebas. Va apagado
/// por defecto: una prueba que necesita que la tarjeta complete el alta la enciende a propósito.
/// </summary>
internal static class TarjetaDelAlta
{
    public static PagosDelAltaFijos Encendida() => Con("true");

    public static PagosDelAltaFijos Apagada() => Con("false");

    /// <summary>Sin la fila en GlobalParameters: tiene que valer lo mismo que apagada.</summary>
    public static PagosDelAltaFijos SinOpcion() => PagosDelAltaFijos.Guardados(new());

    public static PagosDelAltaFijos Con(string? valor)
        => PagosDelAltaFijos.Guardados(new() { [InterruptoresDePagoDelAlta.ClaveTarjeta] = valor });
}

/// <summary>La configuración del interruptor <c>Membership:UpgradeEnabled</c> para las pruebas.</summary>
internal static class SubidaDeNivel
{
    public static IConfiguration Encendida() => Con("true");

    public static IConfiguration Apagada() => Con("false");

    public static IConfiguration Con(string? valor) => Interruptor.Con(MembershipUpgrades.EnabledConfigKey, valor);
}

internal static class Interruptor
{
    public static IConfiguration Con(string clave, string? valor)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [clave] = valor })
            .Build();
}
