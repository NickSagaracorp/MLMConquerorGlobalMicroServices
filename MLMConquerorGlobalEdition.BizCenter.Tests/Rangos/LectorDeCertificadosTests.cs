using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Logging.Abstractions;
using MLMConquerorGlobalEdition.BizCenter.Services;

namespace MLMConquerorGlobalEdition.BizCenter.Tests.Rangos;

/// <summary>
/// Los certificados que RankEngine guarda en S3 se leen con las credenciales del servicio (el bucket no tiene por que ser
/// publico); las URL de disco (desarrollo) se leen con un GET.
/// </summary>
public class LectorDeCertificadosTests
{
    [Theory]
    [InlineData("https://mlm-files.s3.us-east-1.amazonaws.com/certificates/a_b.pdf", "mlm-files", "certificates/a_b.pdf")]
    [InlineData("https://localhost:7009/certificates/a_b.pdf", null, null)]
    [InlineData("http://mlm-files.s3.us-east-1.amazonaws.com/certificates/a_b.pdf", null, null)]
    public void Reconoce_la_url_de_un_objeto_de_S3(string url, string? bucket, string? key)
    {
        var objeto = CertificatePdfReader.S3Object(url);

        if (bucket is null) objeto.Should().BeNull();
        else objeto.Should().Be((bucket, key!));
    }

    [Fact]
    public async Task Un_objeto_de_S3_se_lee_con_el_cliente_de_S3()
    {
        var s3 = new Mock<IAmazonS3>();
        s3.Setup(x => x.GetObjectAsync("mlm-files", "certificates/a.pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetObjectResponse { ResponseStream = new MemoryStream(new byte[] { 7, 8 }) });
        var lector = new CertificatePdfReader(s3.Object, Mock.Of<IHttpClientFactory>(), NullLogger<CertificatePdfReader>.Instance);

        var pdf = await lector.ReadAsync("https://mlm-files.s3.us-east-1.amazonaws.com/certificates/a.pdf");

        pdf.Should().Equal(7, 8);
    }
}
