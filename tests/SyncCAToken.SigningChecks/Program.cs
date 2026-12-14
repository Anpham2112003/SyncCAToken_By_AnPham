using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SyncCAToken_By_AnPham.Models;
using SyncCAToken_By_AnPham.Services;

int passed = 0;
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
SignBatchDataRequest Request(int count = 1) => new()
{
    Thumbprint = "test", Items = Enumerable.Range(1, count).Select(i => new BatchDataItem
    { Id = i.ToString(), DataBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }) }).ToList()
};
using var certificates = new TestCertificates();
foreach (var (nativeCode, expected) in new (uint, string)[]
{
    (0x8010006E, "USER_CANCELLED"), (0x80100002, "USER_CANCELLED"),
    (0x80090036, "USER_CANCELLED"), (0x800704C7, "USER_CANCELLED"),
    (0x8010006B, "PIN_INCORRECT"), (0x8010006C, "PIN_BLOCKED"), (0x8010000C, "TOKEN_NOT_FOUND")
})
{
    var service = new TestSignatureService(certificates) { OpenError = new CryptographicException(unchecked((int)nativeCode)) };
    var result = await service.SignBatchDataAtomicAsync(Request());
    Check(!result.Success && result.ErrorCode == expected && result.Data == null, "Wrong key-opening error classification: " + expected);
    service.OpenError = null;
    var retry = await service.SignBatchDataAtomicAsync(Request());
    Check(retry.Success && retry.Data?.TotalSigned == 1, "Retry failed after " + expected);
    Console.WriteLine("PASS key acquisition " + expected + " then immediate retry"); passed++;
}
{
    var service = new TestSignatureService(certificates) { FailAtSignature = 2 };
    var result = await service.SignBatchDataAtomicAsync(Request(3));
    Check(!result.Success && result.ErrorCode == "USER_CANCELLED" && result.Data == null, "A cancelled batch exposed partial signatures.");
    var retry = await service.SignBatchDataAtomicAsync(Request(3));
    Check(retry.Success && retry.Data?.Signatures.Count == 3, "Batch retry failed after PIN cancellation.");
    Check(service.DisposedKeys == 2, "Signing keys were not disposed after cancellation/retry.");
    Console.WriteLine("PASS cancellation mid-batch discards response signatures, disposes keys and permits retry"); passed++;
}
{
    var service = new TestSignatureService(certificates) { OpenError = new OperationCanceledException() };
    var result = await service.SignDataAsync(new SignDataRequest { Thumbprint = "test", DataBase64 = "AQID" });
    Check(!result.Success && result.ErrorCode == "USER_CANCELLED", "Single-sign cancellation lost its code.");
    var response = ApiResponse<SignResult>.Fail(result.Error!, result.ErrorCode);
    using var json = JsonDocument.Parse(JsonSerializer.Serialize(response, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    Check(json.RootElement.GetProperty("errorCode").GetString() == "USER_CANCELLED" &&
        json.RootElement.TryGetProperty("message", out _) && json.RootElement.GetProperty("success").GetBoolean() == false,
        "Response compatibility or error code was lost.");
    Console.WriteLine("PASS single-sign cancellation and camelCase response compatibility"); passed++;
}
{
    var service = new TestSignatureService(certificates) { OpenError = new CryptographicException("PIN blocked") };
    var result = await service.SignBatchDataAtomicAsync(Request());
    Check(result.ErrorCode == "PIN_BLOCKED", "Blocked PIN was misclassified as incorrect PIN.");
    Console.WriteLine("PASS blocked PIN takes priority over generic PIN text"); passed++;
}
Console.WriteLine($"{passed} signing checks passed; only generated software certificates were used.");

sealed class TestCertificates : ICertificateService, IDisposable
{
    private readonly RSA key = RSA.Create(2048);
    private readonly X509Certificate2 certificate;
    public TestCertificates() => certificate = new CertificateRequest("CN=Test signing", key, HashAlgorithmName.SHA256,
        RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    public X509Certificate2 FindCertificate(string thumbprint) => X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    public IEnumerable<CertificateDto> GetCertificates(bool validOnly = true, bool hardwareOnly = false, bool refresh = false) => [];
    public CertificateDto? GetCertificateDetail(string thumbprint) => null;
    public TokenStatusDto GetStatus(bool refresh = false) => new();
    public void Dispose() { certificate.Dispose(); key.Dispose(); }
}
sealed class TestSignatureService(ICertificateService certificates) : SignatureService(certificates, NullLogger<SignatureService>.Instance)
{
    public Exception? OpenError;
    public int FailAtSignature;
    public int DisposedKeys;
    private int signatureCount;
    protected override RSA? GetRsaPrivateKey(X509Certificate2 certificate)
    {
        if (OpenError != null) throw OpenError;
        return new TestRsa(certificate.GetRSAPrivateKey()!, () => ++signatureCount == FailAtSignature, () => DisposedKeys++);
    }
}
sealed class TestRsa(RSA inner, Func<bool> cancel, Action disposed) : RSA
{
    public override byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding)
    {
        if (cancel()) throw new CryptographicException(unchecked((int)0x8010006E));
        return inner.SignHash(hash, hashAlgorithm, padding);
    }
    public override RSAParameters ExportParameters(bool includePrivateParameters) => inner.ExportParameters(includePrivateParameters);
    public override void ImportParameters(RSAParameters parameters) => inner.ImportParameters(parameters);
    public override byte[] Encrypt(byte[] data, RSAEncryptionPadding padding) => inner.Encrypt(data, padding);
    public override byte[] Decrypt(byte[] data, RSAEncryptionPadding padding) => inner.Decrypt(data, padding);
    public override bool VerifyHash(byte[] hash, byte[] signature, HashAlgorithmName hashAlgorithm, RSASignaturePadding padding) => inner.VerifyHash(hash, signature, hashAlgorithm, padding);
    protected override void Dispose(bool disposing) { if (disposing) { inner.Dispose(); disposed(); } base.Dispose(disposing); }
}
