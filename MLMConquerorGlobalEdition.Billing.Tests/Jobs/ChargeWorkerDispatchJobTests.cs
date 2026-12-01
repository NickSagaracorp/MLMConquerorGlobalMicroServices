using System.Text.RegularExpressions;
using FluentAssertions;
using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Microsoft.Extensions.Logging;
using Moq;
using MLMConquerorGlobalEdition.Billing.Jobs;
using MLMConquerorGlobalEdition.Billing.Services;
using MLMConquerorGlobalEdition.Billing.Tests.Helpers;
using MLMConquerorGlobalEdition.Domain.Entities.Billing;
using MLMConquerorGlobalEdition.Domain.Enums;
using MLMConquerorGlobalEdition.Repository.Services.Billing;
using MLMConquerorGlobalEdition.SharedKernel.Billing;

namespace MLMConquerorGlobalEdition.Billing.Tests.Jobs;

/// <summary>
/// Con Spreedly ruteando, el planificador agrupa los cobros en lotes <see cref="CardProcessor.SpreedlyWorkflow"/> y el
/// despacho los manda a la cola "billing-spreedly", que el servidor de Hangfire de Billing atiende.
/// </summary>
public class ChargeWorkerDispatchJobTests
{
    private static readonly DateTime Hoy = new(2026, 11, 30, 5, 0, 0);

    /// <summary>Logger que guarda los mensajes ya formateados.</summary>
    private sealed class Apuntes<T> : ILogger<T>
    {
        public List<string> Mensajes { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Mensajes.Add(formatter(state, exception));
    }

    private static ILectorDeRuteoDeTarjeta Ruteo(ModoDeRuteoDeTarjeta modo)
    {
        var m = new Mock<ILectorDeRuteoDeTarjeta>();
        m.Setup(r => r.LeerAsync(It.IsAny<CancellationToken>())).ReturnsAsync(modo);
        return m.Object;
    }

    [Fact]
    public void SpreedlyWorkflow_tiene_su_cola()
    {
        ChargeWorkerDispatchJob.QueueFor(CardProcessor.SpreedlyWorkflow).Should().Be("billing-spreedly");
        ChargeWorkerDispatchJob.QueueFor(CardProcessor.NmiSpreedly).Should().Be("billing-nmi-spreedly");
        Enum.GetValues<CardProcessor>().Should().OnlyContain(p => ChargeWorkerDispatchJob.ProcessorQueueMap.ContainsKey(p),
            "cada procesador tiene su cola");
    }

    [Fact]
    public void El_servidor_de_Hangfire_atiende_todas_las_colas_de_procesador()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MLMConquerorGlobalEdition.slnx"))) dir = dir.Parent;
        var program = File.ReadAllText(Path.Combine(dir!.FullName, "MLMConquerorGlobalEdition.Billing", "Program.cs"));
        var bloque = Regex.Match(program, @"options\.Queues\s*=\s*new\[\]\s*\{(?<colas>[^}]*)\}").Groups["colas"].Value;
        var colas = Regex.Matches(bloque, "\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();

        colas.Should().Contain("billing").And.Contain(ChargeWorkerDispatchJob.ProcessorQueueMap.Values);
    }

    [Fact]
    public async Task Un_lote_de_SpreedlyWorkflow_se_despacha_a_billing_spreedly()
    {
        await using var db = TestDbContextFactory.Create();
        db.RecurringBillingBatches.Add(new RecurringBillingBatch
        {
            Id = "lote-1", RunDate = Hoy.Date, Gateway = CardProcessor.SpreedlyWorkflow, WorkerCount = 2, CaseCount = 10,
            ScheduledStartTime = Hoy, CreatedBy = "prueba", CreationDate = Hoy
        });
        db.RecurringBillingBatchShards.Add(new RecurringBillingBatchShard
        {
            Id = "shard-1", BatchId = "lote-1", ShardIndex = 0, IdRangeStart = 0, IdRangeEnd = 100,
            CreatedBy = "prueba", CreationDate = Hoy
        });
        await db.SaveChangesAsync();

        var hangfire = new Mock<IBackgroundJobClient>();
        hangfire.Setup(h => h.Create(It.IsAny<Job>(), It.IsAny<IState>())).Returns("job-1");
        var log = new Apuntes<ChargeWorkerDispatchJob>();
        var reloj = new Mock<IDateTimeProvider>();
        reloj.Setup(r => r.Now).Returns(Hoy);

        await new ChargeWorkerDispatchJob(db, hangfire.Object, reloj.Object, log, Ruteo(ModoDeRuteoDeTarjeta.Spreedly))
            .EnqueueShardsForDateAsync(Hoy);

        log.Mensajes.Should().Contain(m => m.Contains("shard shard-1") && m.Contains("'billing-spreedly'"));
        hangfire.Verify(h => h.Create(It.Is<Job>(j => j.Type == typeof(ChargeWorkerJob)), It.IsAny<IState>()), Times.Once);
    }
}
