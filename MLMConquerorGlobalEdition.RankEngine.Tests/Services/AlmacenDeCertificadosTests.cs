using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;
using MLMConquerorGlobalEdition.RankEngine.Services;

namespace MLMConquerorGlobalEdition.RankEngine.Tests.Services;

/// <summary>
/// Los certificados van al S3 del proyecto; el disco del contenedor solo en desarrollo (o con permiso explicito y un
/// volumen persistente): en EKS se perdian entre replicas y reinicios.
/// </summary>
public class AlmacenDeCertificadosTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] valores) =>
        new ConfigurationBuilder().AddInMemoryCollection(valores.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value))).Build();

    [Fact]
    public void Fuera_de_desarrollo_el_defecto_es_S3()
    {
        CertificateStorageSelection.Choose(Config(("AWS:S3:BucketName", "b")), isDevelopment: false).Should().Be("S3");
    }

    [Fact]
    public void En_desarrollo_el_defecto_es_el_disco()
    {
        CertificateStorageSelection.Choose(Config(), isDevelopment: true).Should().Be("Local");
    }

    [Fact]
    public void El_disco_fuera_de_desarrollo_no_arranca_sin_permiso_explicito()
    {
        var sinPermiso = () => CertificateStorageSelection.Choose(Config(("CertificateStorage:Provider", "Local")), isDevelopment: false);
        sinPermiso.Should().Throw<InvalidOperationException>();

        CertificateStorageSelection.Choose(Config(("CertificateStorage:Provider", "Local"),
            ("CertificateStorage:AllowLocalOutsideDevelopment", "true")), isDevelopment: false).Should().Be("Local");
    }

    [Fact]
    public void S3_sin_bucket_no_arranca()
    {
        var sinBucket = () => CertificateStorageSelection.Choose(Config(("CertificateStorage:Provider", "S3")), isDevelopment: false);
        sinBucket.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task Guarda_el_pdf_bajo_certificates_y_devuelve_la_url_del_objeto()
    {
        var s3 = new Mock<IAmazonS3>();
        PutObjectRequest? enviado = null;
        s3.Setup(x => x.PutObjectAsync(It.IsAny<PutObjectRequest>(), It.IsAny<CancellationToken>()))
            .Callback<PutObjectRequest, CancellationToken>((r, _) => enviado = r)
            .ReturnsAsync(new PutObjectResponse());
        var almacen = new S3CertificateStorage(s3.Object, "mlm-files", "us-east-1");

        var url = await almacen.SaveAsync("../x/abc_AMB-1_Silver.pdf", new byte[] { 1, 2, 3 });

        url.Should().Be("https://mlm-files.s3.us-east-1.amazonaws.com/certificates/abc_AMB-1_Silver.pdf");
        enviado!.BucketName.Should().Be("mlm-files");
        enviado.Key.Should().Be("certificates/abc_AMB-1_Silver.pdf", "sin rutas: solo el nombre del archivo");
        enviado.ContentType.Should().Be("application/pdf");
    }

    [Fact]
    public async Task Borrar_elimina_el_objeto()
    {
        var s3 = new Mock<IAmazonS3>();
        s3.Setup(x => x.DeleteObjectAsync(It.IsAny<DeleteObjectRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DeleteObjectResponse());

        await new S3CertificateStorage(s3.Object, "mlm-files", "us-east-1").DeleteAsync("abc.pdf");

        s3.Verify(x => x.DeleteObjectAsync(
            It.Is<DeleteObjectRequest>(r => r.BucketName == "mlm-files" && r.Key == "certificates/abc.pdf"), It.IsAny<CancellationToken>()));
    }
}
