using Amazon.S3;
using Amazon.S3.Model;

namespace MLMConquerorGlobalEdition.RankEngine.Services;

/// <summary>
/// Guarda los PDF de certificados en el bucket S3 del proyecto (AWS:S3:BucketName), bajo <see cref="Prefix"/>. En EKS el
/// disco del contenedor no se comparte entre replicas ni sobrevive a un reinicio: con el disco local, un certificado
/// generado en una replica no existia en otra. La URL que se guarda es la del objeto; BizCenter la lee con sus
/// credenciales (no se expone al cliente).
/// </summary>
public sealed class S3CertificateStorage : ICertificateStorage
{
    public const string Prefix = "certificates/";

    private readonly IAmazonS3 _s3;
    private readonly string _bucket;
    private readonly string _region;

    public S3CertificateStorage(IAmazonS3 s3, string bucket, string region)
    {
        _s3 = s3;
        _bucket = bucket;
        _region = region;
    }

    public static string KeyOf(string fileName) => Prefix + Path.GetFileName(fileName);   // sin rutas: el nombre y nada mas

    public string UrlOf(string fileName) => $"https://{_bucket}.s3.{_region}.amazonaws.com/{KeyOf(fileName)}";

    public async Task<string> SaveAsync(string fileName, byte[] content, CancellationToken ct = default)
    {
        using var stream = new MemoryStream(content, writable: false);
        await _s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucket,
            Key = KeyOf(fileName),
            InputStream = stream,
            ContentType = "application/pdf",
            AutoCloseStream = false
        }, ct);
        return UrlOf(fileName);
    }

    public async Task DeleteAsync(string fileName, CancellationToken ct = default) =>
        await _s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _bucket, Key = KeyOf(fileName) }, ct);
}

/// <summary>
/// Que almacenamiento de certificados usa RankEngine (CertificateStorage:Provider):
/// <list type="bullet">
/// <item>"S3" (por defecto fuera de desarrollo): el bucket del proyecto; exige AWS:S3:BucketName.</item>
/// <item>"Local" (por defecto en desarrollo): disco del contenedor. Fuera de desarrollo solo con
/// CertificateStorage:AllowLocalOutsideDevelopment = true, para un despliegue de un solo equipo con volumen persistente
/// (docker compose); en EKS no.</item>
/// </list>
/// Se decide al arrancar: una configuracion invalida impide arrancar en lugar de fallar en el primer certificado.
/// </summary>
public static class CertificateStorageSelection
{
    public const string S3 = "S3";
    public const string Local = "Local";

    public static string Choose(IConfiguration cfg, bool isDevelopment)
    {
        var provider = cfg["CertificateStorage:Provider"];
        if (string.IsNullOrWhiteSpace(provider))
            provider = isDevelopment ? Local : S3;

        if (string.Equals(provider, S3, StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(cfg["AWS:S3:BucketName"]))
                throw new InvalidOperationException("CertificateStorage:Provider = S3 requiere AWS:S3:BucketName.");
            return S3;
        }

        if (string.Equals(provider, Local, StringComparison.OrdinalIgnoreCase))
        {
            if (!isDevelopment && !cfg.GetValue("CertificateStorage:AllowLocalOutsideDevelopment", false))
                throw new InvalidOperationException(
                    "CertificateStorage:Provider = Local solo vale en desarrollo: fuera de el los certificados se perderian entre replicas o " +
                    "reinicios. Usar S3, o CertificateStorage:AllowLocalOutsideDevelopment = true con un volumen persistente.");
            return Local;
        }

        throw new NotSupportedException($"CertificateStorage provider '{provider}' is not supported. Use 'S3' or 'Local'.");
    }
}
