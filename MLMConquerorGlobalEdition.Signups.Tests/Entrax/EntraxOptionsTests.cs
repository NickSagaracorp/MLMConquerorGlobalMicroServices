using MLMConquerorGlobalEdition.Repository.Services.Entrax;

namespace MLMConquerorGlobalEdition.SignupAPI.Tests.Entrax;

/// <summary>
/// Lo técnico de Entrax. Encenderlo y los países los decide el admin (GlobalParameters); aquí solo se mira si las
/// credenciales sirven (<see cref="EntraxOptions.Listo"/>) y qué impide arrancar (<see cref="EntraxOptionsGuard"/>).
/// </summary>
public class EntraxOptionsTests
{
    private static EntraxOptions Completas() => new()
    {
        KeyId = "key-1", Secret = "s3cr3t",
        CallbackUrl = "https://alta.ejemplo.com/api/v1/signups/entrax/callback"
    };

    [Fact]
    public void Sin_credenciales_arranca_en_produccion_pero_no_esta_listo()
    {
        var o = new EntraxOptions();

        EntraxOptionsGuard.Problems(o, isDevelopment: false).Should().BeEmpty();
        ((Action)(() => EntraxOptionsGuard.ThrowIfInvalid(o, isDevelopment: false))).Should().NotThrow();
        o.Listo.Should().BeFalse("sin credenciales el alta no lo ofrece aunque el admin lo encienda");
        EntraxOptionsGuard.Avisos(o).Should().ContainSingle(a => a.Contains("sin credenciales"));
    }

    [Fact]
    public void Completas_estan_listas_y_sin_avisos()
    {
        var o = Completas();

        o.Listo.Should().BeTrue();
        EntraxOptionsGuard.Problems(o, isDevelopment: false).Should().BeEmpty();
        EntraxOptionsGuard.Avisos(o).Should().BeEmpty();
    }

    [Theory]
    [InlineData("http://alta.ejemplo.com/cb")]
    [InlineData("/api/v1/signups/entrax/callback")]
    [InlineData("")]
    public void Sin_callback_https_absoluto_arranca_con_aviso_y_no_esta_listo(string url)
    {
        var o = Completas();
        o.CallbackUrl = url;

        EntraxOptionsGuard.Problems(o, isDevelopment: false).Should().BeEmpty();
        EntraxOptionsGuard.Avisos(o).Should().ContainSingle(a => a.Contains("CallbackUrl"));
        o.Listo.Should().BeFalse();
    }

    [Theory]
    [InlineData("key-1", null)]
    [InlineData(null, "s3cr3t")]
    public void Credenciales_a_medias_en_produccion_no_arranca(string? keyId, string? secret)
    {
        // El barrido liquida los pagos en vuelo con estas credenciales: si las hay, que sirvan.
        var o = new EntraxOptions { KeyId = keyId, Secret = secret };

        var act = () => EntraxOptionsGuard.ThrowIfInvalid(o, isDevelopment: false);

        act.Should().Throw<InvalidOperationException>().WithMessage("*credenciales a medias*");
        o.Listo.Should().BeFalse();
    }

    [Fact]
    public void Credenciales_con_BaseUrl_http_en_produccion_no_arranca()
    {
        var o = Completas();
        o.BaseUrl = "http://entrax.pro/api";

        EntraxOptionsGuard.Problems(o, isDevelopment: false).Should().ContainSingle(p => p.Contains("BaseUrl"));
        o.Listo.Should().BeFalse();
    }

    [Fact]
    public void Credenciales_completas_sin_callback_arrancan()
    {
        // Apagar Entrax es apagarlo en el admin, no quitar credenciales: el barrido las necesita.
        var o = new EntraxOptions { KeyId = "key-1", Secret = "s3cr3t" };

        EntraxOptionsGuard.Problems(o, isDevelopment: false).Should().BeEmpty();
    }

    [Fact]
    public void Completas_arrancan_en_produccion()
        => ((Action)(() => EntraxOptionsGuard.ThrowIfInvalid(Completas(), isDevelopment: false))).Should().NotThrow();

    [Fact]
    public void El_fake_fuera_de_Development_no_arranca()
    {
        var act = () => EntraxOptionsGuard.ThrowIfInvalid(new EntraxOptions { UseFake = true }, isDevelopment: false);
        act.Should().Throw<InvalidOperationException>().WithMessage("*UseFake*");
    }

    [Fact]
    public void En_Development_el_fake_no_necesita_credenciales_y_esta_listo()
    {
        var o = new EntraxOptions { UseFake = true };

        EntraxOptionsGuard.Problems(o, isDevelopment: true).Should().BeEmpty();
        o.Listo.Should().BeTrue();
        EntraxOptionsGuard.Avisos(o).Should().BeEmpty();
    }

    [Fact]
    public void En_Development_avisa_pero_no_tumba_el_arranque()
    {
        var o = new EntraxOptions { KeyId = "key-1" };

        EntraxOptionsGuard.Problems(o, isDevelopment: true).Should().NotBeEmpty();
        ((Action)(() => EntraxOptionsGuard.ThrowIfInvalid(o, isDevelopment: true))).Should().NotThrow();
    }

    [Fact]
    public void La_tolerancia_del_callback_nunca_baja_de_40_minutos()
        => new EntraxOptions { CallbackToleranceMinutes = 5 }.CallbackTolerance.Should().Be(TimeSpan.FromMinutes(40));
}
