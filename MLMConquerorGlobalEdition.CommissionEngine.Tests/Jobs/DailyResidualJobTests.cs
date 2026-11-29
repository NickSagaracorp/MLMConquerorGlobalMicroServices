using System.Globalization;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.CommissionEngine.DTOs;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateDailyResidual;
using MLMConquerorGlobalEdition.CommissionEngine.Features.CalculateMatchingBonus;
using MLMConquerorGlobalEdition.CommissionEngine.Features.EvaluateRankAchievements;
using MLMConquerorGlobalEdition.CommissionEngine.Jobs;
using MLMConquerorGlobalEdition.CommissionEngine.Services;
using MLMConquerorGlobalEdition.SharedKernel;

namespace MLMConquerorGlobalEdition.CommissionEngine.Tests.Jobs;

/// <summary>
/// El job nocturno corre a las 00:30 hora de Nueva York: el residual, el Matching y el Rank Achievement son del dia que
/// acaba de cerrar (ayer), no del que empieza.
/// </summary>
public class DailyResidualJobTests
{
    [Theory]
    [InlineData("2026-11-28 00:30", "2026-11-27")]
    [InlineData("2026-12-01 00:30", "2026-11-30")]   // cambio de mes
    [InlineData("2027-01-01 00:30", "2026-12-31")]   // cambio de anio
    [InlineData("2026-03-08 00:30", "2026-03-07")]   // noche del cambio a horario de verano
    public void El_dia_cerrado_es_el_anterior_a_la_corrida(string ahora, string dia)
        => DailyResidualJob.DiaCerrado(DateTime.Parse(ahora, CultureInfo.InvariantCulture)).Should().Be(DateTime.Parse(dia, CultureInfo.InvariantCulture));

    [Fact]
    public async Task Pasa_el_dia_cerrado_a_los_tres_calculos()
    {
        var ahora = new DateTime(2026, 12, 1, 0, 30, 0);   // 00:30 NY del dia 1
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(r => r.Now).Returns(ahora);

        var ok = Result<CalculationResultResponse>.Success(new CalculationResultResponse());
        var mediador = new Mock<IMediator>();
        DateTime? residual = null, matching = null, logros = null;
        mediador.Setup(m => m.Send(It.IsAny<CalculateDailyResidualCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<Result<CalculationResultResponse>>, CancellationToken>((c, _) => residual = ((CalculateDailyResidualCommand)c).PeriodDate)
            .ReturnsAsync(ok);
        mediador.Setup(m => m.Send(It.IsAny<CalculateMatchingBonusCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<Result<CalculationResultResponse>>, CancellationToken>((c, _) => matching = ((CalculateMatchingBonusCommand)c).PeriodDate)
            .ReturnsAsync(ok);
        mediador.Setup(m => m.Send(It.IsAny<EvaluateRankAchievementsCommand>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<Result<CalculationResultResponse>>, CancellationToken>((c, _) => logros = ((EvaluateRankAchievementsCommand)c).PeriodDate)
            .ReturnsAsync(ok);

        await new DailyResidualJob(mediador.Object, NullLogger<DailyResidualJob>.Instance, reloj.Object).ExecuteAsync();

        var esperado = new DateTime(2026, 11, 30);
        residual.Should().Be(esperado);
        matching.Should().Be(esperado);
        logros.Should().Be(esperado);
    }
}
