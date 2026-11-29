using FluentAssertions;
using MLMConquerorGlobalEdition.SharedKernel;
using Xunit;

namespace MLMConquerorGlobalEdition.Domain.Tests;

/// <summary>
/// La hora del negocio es la de Nueva York, con horario de verano, sin depender de la zona del servidor.
/// </summary>
public class HoraNuevaYorkTests
{
    private static DateTime Utc(int y, int m, int d, int h, int min = 0) => new(y, m, d, h, min, 0, DateTimeKind.Utc);

    [Fact]
    public void En_invierno_es_UTC_menos_5()
        => HoraNuevaYork.DesdeUtc(Utc(2026, 1, 15, 17)).Should().Be(new DateTime(2026, 1, 15, 12, 0, 0));

    [Fact]
    public void En_verano_es_UTC_menos_4()
        => HoraNuevaYork.DesdeUtc(Utc(2026, 7, 15, 16)).Should().Be(new DateTime(2026, 7, 15, 12, 0, 0));

    [Fact]
    public void Entra_en_verano_el_segundo_domingo_de_marzo_a_las_2()
    {
        // 8 de marzo de 2026: a las 2:00 EST (07:00 UTC) el reloj salta a las 3:00 EDT.
        HoraNuevaYork.DesdeUtc(Utc(2026, 3, 8, 6, 59)).Should().Be(new DateTime(2026, 3, 8, 1, 59, 0));
        HoraNuevaYork.DesdeUtc(Utc(2026, 3, 8, 7, 0)).Should().Be(new DateTime(2026, 3, 8, 3, 0, 0));
    }

    [Fact]
    public void Sale_del_verano_el_primer_domingo_de_noviembre_a_las_2()
    {
        // 1 de noviembre de 2026: a las 2:00 EDT (06:00 UTC) el reloj vuelve a la 1:00 EST.
        HoraNuevaYork.DesdeUtc(Utc(2026, 11, 1, 5, 59)).Should().Be(new DateTime(2026, 11, 1, 1, 59, 0));
        HoraNuevaYork.DesdeUtc(Utc(2026, 11, 1, 6, 0)).Should().Be(new DateTime(2026, 11, 1, 1, 0, 0));
        HoraNuevaYork.DesdeUtc(Utc(2026, 11, 1, 7, 0)).Should().Be(new DateTime(2026, 11, 1, 2, 0, 0));
    }

    [Fact]
    public void El_cambio_de_mes_en_UTC_no_es_el_de_Nueva_York()
    {
        // El caso del Presidential: el dia 1 a las 04:00 UTC en invierno todavia es el ultimo dia del mes en Nueva York.
        HoraNuevaYork.DesdeUtc(Utc(2026, 12, 1, 4)).Should().Be(new DateTime(2026, 11, 30, 23, 0, 0));
        HoraNuevaYork.DesdeUtc(Utc(2026, 12, 1, 6)).Date.Should().Be(new DateTime(2026, 12, 1));
    }

    [Fact]
    public void Devuelve_hora_de_pared_sin_tipo()
        => HoraNuevaYork.Ahora.Kind.Should().Be(DateTimeKind.Unspecified);

    [Fact]
    public void Ahora_esta_entre_4_y_5_horas_detras_de_UTC()
    {
        var antes = DateTime.UtcNow;
        var ahora = HoraNuevaYork.Ahora;
        var despues = DateTime.UtcNow;
        var desfaseMin = (antes - ahora).TotalHours;
        var desfaseMax = (despues - ahora).TotalHours;
        desfaseMin.Should().BeGreaterThan(3.99);
        desfaseMax.Should().BeLessThan(5.01);
    }

    [Fact]
    public void Hoy_es_la_fecha_de_Ahora()
    {
        var hoy = HoraNuevaYork.Hoy;
        hoy.TimeOfDay.Should().Be(TimeSpan.Zero);
        (HoraNuevaYork.Ahora.Date - hoy).TotalDays.Should().BeInRange(0, 1);
    }

    [Theory]
    [InlineData(2026, 1, 15, 12)]
    [InlineData(2026, 7, 15, 12)]
    [InlineData(2026, 3, 8, 3)]
    [InlineData(2026, 11, 1, 2)]
    public void AUtc_es_la_inversa_de_DesdeUtc(int y, int m, int d, int h)
    {
        var ny = new DateTime(y, m, d, h, 30, 0);
        var utc = HoraNuevaYork.AUtc(ny);
        utc.Kind.Should().Be(DateTimeKind.Utc);
        HoraNuevaYork.DesdeUtc(utc).Should().Be(ny);
    }

    [Fact]
    public void Un_valor_sin_tipo_se_toma_como_UTC()
        => HoraNuevaYork.DesdeUtc(new DateTime(2026, 1, 15, 17, 0, 0, DateTimeKind.Unspecified))
            .Should().Be(new DateTime(2026, 1, 15, 12, 0, 0));

    [Fact]
    public void La_zona_propia_de_respaldo_da_lo_mismo_que_la_del_sistema()
    {
        // Si el sistema no trae datos de zonas se usa la regla de EE. UU. desde 2007; debe coincidir hora a hora.
        var propia = HoraNuevaYork.ZonaPropia();
        for (var t = Utc(2025, 1, 1, 0); t < Utc(2028, 1, 1, 0); t = t.AddHours(1))
            TimeZoneInfo.ConvertTimeFromUtc(t, propia).Should().Be(TimeZoneInfo.ConvertTimeFromUtc(t, HoraNuevaYork.Zona));
    }
}
