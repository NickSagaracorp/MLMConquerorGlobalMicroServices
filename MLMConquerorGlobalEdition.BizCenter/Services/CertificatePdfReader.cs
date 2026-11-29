using Amazon.S3;

namespace MLMConquerorGlobalEdition.BizCenter.Services;

/// <summary>Lee el PDF de un certificado desde la URL que guardo RankEngine.</summary>
public interface ICertificatePdfReader
{
    /// <summary>Los bytes del PDF, o null si no se pudo leer.</summary>
    Task<byte[]?> ReadAsync(string url, CancellationToken ct = default);
}

/// <summary>
/// RankEngine guarda los certificados en S3 (https://{bucket}.s3.{region}.amazonaws.com/{clave}) o, en desarrollo, en su
/// disco servido por HTTP. Un objeto de S3 se lee con las credenciales del servicio (el bucket no tiene por que ser
/// publico); cualquier otra URL, con un GET.
/// </summary>
public sealed class CertificatePdfReader : ICertificatePdfReader
{
    private readonly IAmazonS3 _s3;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<CertificatePdfReader> _logger;

    public CertificatePdfReader(IAmazonS3 s3, IHttpClientFactory http, ILogger<CertificatePdfReader> logger)
    {
        _s3 = s3;
        _http = http;
        _logger = logger;
    }

    /// <summary>El bucket y la clave de una URL de objeto de S3 (estilo virtual-hosted); null si no lo es.</summary>
    public static (string Bucket, string Key)? S3Object(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        var host = uri.Host;
        var marca = host.IndexOf(".s3.", StringComparison.OrdinalIgnoreCase);
        if (marca <= 0 || !host.EndsWith(".amazonaws.com", StringComparison.OrdinalIgnoreCase)) return null;
        var key = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        return key.Length == 0 ? null : (host[..marca], key);
    }

    public async Task<byte[]?> ReadAsync(string url, CancellationToken ct = default)
    {
        try
        {
            if (S3Object(url) is { } objeto)
            {
                using var response = await _s3.GetObjectAsync(objeto.Bucket, objeto.Key, ct);
                using var memoria = new MemoryStream();
                await response.ResponseStream.CopyToAsync(memoria, ct);
                return memoria.ToArray();
            }

            var client = _http.CreateClient("certificates");
            using var pdf = await client.GetAsync(url, ct);
            return pdf.IsSuccessStatusCode ? await pdf.Content.ReadAsByteArrayAsync(ct) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "No se pudo leer el certificado {Url}.", url);
            return null;
        }
    }
}
