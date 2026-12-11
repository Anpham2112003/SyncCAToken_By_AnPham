using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using SyncCAToken_By_AnPham.Models;

namespace SyncCAToken_By_AnPham.Services;

public class CertificateService : ICertificateService
{
    private const uint CertKeyProvInfoPropId = 2;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(3);

    private static readonly string[] KnownVietnameseCaKeywords =
    [
        "VIETTEL", "VNPT", "BKAV", "FPT", "MISA", "CA2", "NACENCOMM",
        "EASYCA", "FASTCA", "SMARTSIGN", "VINACA", "NEWTEL", "SAFE-CA",
        "NC-CA", "I-CA", "CMC-CA"
    ];

    private static readonly string[] HardwareProviderKeywords =
    [
        "SMART CARD", "TOKEN", "CSP", "PKCS11", "SAFESIGN", "ETOKEN"
    ];

    private readonly object _cacheLock = new();
    private List<CertificateDto>? _cachedCertificates;
    private DateTime _cacheExpiresAtUtc = DateTime.MinValue;

    public IEnumerable<CertificateDto> GetCertificates(bool validOnly = true, bool hardwareOnly = false, bool refresh = false)
    {
        var allCerts = GetOrRefreshAllCertificates(refresh);

        return allCerts
            .Where(c => (!validOnly || c.IsValid) && (!hardwareOnly || c.IsHardwareToken))
            .ToList();
    }

    public CertificateDto? GetCertificateDetail(string thumbprint)
    {
        using var cert = FindCertificate(thumbprint);
        if (cert == null)
            return null;

        bool isValid = DateTime.Now >= cert.NotBefore && DateTime.Now <= cert.NotAfter;
        bool isHardware = IsSmartCardOrHardwareToken(cert);

        var detail = MapToDto(cert, isValid, isHardware);
        detail.CertificateBase64 = Convert.ToBase64String(cert.RawData);
        return detail;
    }

    public X509Certificate2? FindCertificate(string thumbprint)
    {
        if (string.IsNullOrWhiteSpace(thumbprint))
            return null;

        string cleanThumbprint = CleanThumbprint(thumbprint);

        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

        var matches = store.Certificates.Find(X509FindType.FindByThumbprint, cleanThumbprint, false);
        if (matches.Count > 0)
        {
            var matched = matches[0];
            for (int i = 1; i < matches.Count; i++)
            {
                matches[i].Dispose();
            }
            return matched;
        }

        // Thử tìm thủ công nếu FindByThumbprint không bắt được do định dạng chuỗi
        X509Certificate2? found = null;
        foreach (var cert in store.Certificates)
        {
            if (found == null && string.Equals(CleanThumbprint(cert.Thumbprint), cleanThumbprint, StringComparison.OrdinalIgnoreCase))
            {
                found = cert;
                continue;
            }
            cert.Dispose();
        }

        return found;
    }

    public TokenStatusDto GetStatus(bool refresh = false)
    {
        var allCerts = GetOrRefreshAllCertificates(refresh);
        return new TokenStatusDto
        {
            IsRunning = true,
            ActiveCertificatesCount = allCerts.Count(c => c.IsValid),
            HardwareTokensCount = allCerts.Count(c => c.IsHardwareToken),
            ServerTime = DateTime.UtcNow
        };
    }

    private List<CertificateDto> GetOrRefreshAllCertificates(bool forceRefresh)
    {
        lock (_cacheLock)
        {
            var nowUtc = DateTime.UtcNow;
            if (!forceRefresh && _cachedCertificates != null && nowUtc < _cacheExpiresAtUtc)
            {
                return _cachedCertificates;
            }

            var scanned = ScanCertificatesFromStore();
            _cachedCertificates = scanned;
            _cacheExpiresAtUtc = DateTime.UtcNow.Add(CacheDuration);
            return scanned;
        }
    }

    private static List<CertificateDto> ScanCertificatesFromStore()
    {
        var result = new List<CertificateDto>();

        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

        var now = DateTime.Now;
        foreach (var cert in store.Certificates)
        {
            try
            {
                // Chỉ quan tâm chứng thư có Private Key (kiểm tra qua metadata Windows Store, không chạm phần cứng)
                if (!cert.HasPrivateKey)
                    continue;

                bool isValid = now >= cert.NotBefore && now <= cert.NotAfter;
                bool isHardware = IsSmartCardOrHardwareToken(cert);

                result.Add(MapToDto(cert, isValid, isHardware));
            }
            catch
            {
                // Bỏ qua chứng thư bị lỗi truy cập hoặc không tương thích
            }
            finally
            {
                cert.Dispose();
            }
        }

        return result;
    }

    private static CertificateDto MapToDto(X509Certificate2 cert, bool isValid, bool isHardware)
    {
        string subject = cert.Subject;
        string commonName = cert.GetNameInfo(X509NameType.SimpleName, false) ?? string.Empty;
        string issuerName = cert.GetNameInfo(X509NameType.SimpleName, true) ?? cert.Issuer;

        int keySize = GetPublicKeySize(cert);
        string keyAlgorithm = cert.PublicKey.Oid.FriendlyName ?? cert.PublicKey.Oid.Value ?? "Unknown";

        return new CertificateDto
        {
            Thumbprint = cert.Thumbprint,
            SerialNumber = cert.SerialNumber,
            Subject = subject,
            CommonName = commonName,
            Organization = ExtractOrganization(subject),
            TaxCode = ExtractTaxCode(subject),
            Issuer = cert.Issuer,
            IssuerName = issuerName,
            ValidFrom = cert.NotBefore,
            ValidTo = cert.NotAfter,
            IsValid = isValid,
            HasPrivateKey = cert.HasPrivateKey,
            IsHardwareToken = isHardware,
            KeyAlgorithm = keyAlgorithm,
            KeySize = keySize
        };
    }

    private static int GetPublicKeySize(X509Certificate2 cert)
    {
        try
        {
            // Chỉ đọc từ khóa công khai trên RAM, tuyệt đối không gọi GetRSAPrivateKey() gây treo CSP/USB Token
            using var rsaPublic = cert.GetRSAPublicKey();
            if (rsaPublic != null)
            {
                return rsaPublic.KeySize;
            }

            using var ecdsaPublic = cert.GetECDsaPublicKey();
            if (ecdsaPublic != null)
            {
                return ecdsaPublic.KeySize;
            }
        }
        catch
        {
            // Bỏ qua nếu chứng thư dùng thuật toán khóa công khai không chuẩn RSA/ECDSA
        }

        return 0;
    }

    private static bool IsSmartCardOrHardwareToken(X509Certificate2 cert)
    {
        // 1. Kiểm tra Nhà cung cấp CA phổ biến tại Việt Nam
        string fullInfo = $"{cert.Issuer} {cert.Subject}".ToUpperInvariant();
        if (KnownVietnameseCaKeywords.Any(k => fullInfo.Contains(k)))
        {
            return true;
        }

        // 2. Đọc tên CSP/KSP từ metadata của chứng chỉ trong Windows Store (không mở kết nối xuống thiết bị USB)
        string? providerName = TryGetKeyProviderName(cert);
        if (!string.IsNullOrWhiteSpace(providerName))
        {
            string upperProvider = providerName.ToUpperInvariant();
            if (HardwareProviderKeywords.Any(k => upperProvider.Contains(k)))
            {
                return true;
            }
        }

        return false;
    }

    private static string? TryGetKeyProviderName(X509Certificate2 cert)
    {
        uint size = 0;
        if (!CertGetCertificateContextProperty(cert.Handle, CertKeyProvInfoPropId, IntPtr.Zero, ref size) || size == 0)
        {
            return null;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (!CertGetCertificateContextProperty(cert.Handle, CertKeyProvInfoPropId, buffer, ref size))
            {
                return null;
            }

            var provInfo = Marshal.PtrToStructure<CRYPT_KEY_PROV_INFO>(buffer);
            return provInfo.pwszProvName;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CertGetCertificateContextProperty(
        IntPtr pCertContext,
        uint dwPropId,
        IntPtr pvData,
        ref uint pcbData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CRYPT_KEY_PROV_INFO
    {
        public string? pwszContainerName;
        public string? pwszProvName;
        public uint dwProvType;
        public uint dwFlags;
        public uint cProvParam;
        public IntPtr rgProvParam;
        public uint dwKeySpec;
    }

    private static string? ExtractTaxCode(string subject)
    {
        // Nhận diện MST: dạng MST:010..., UID=010..., OID.2.5.4.5=010...
        var match = Regex.Match(
            subject,
            @"(?:MST|UID|2\.5\.4\.5|0\.9\.2342\.19200300\.100\.1\.1)[\s:=]+([0-9A-Z\-]+)",
            RegexOptions.IgnoreCase
        );

        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static string? ExtractOrganization(string subject)
    {
        var match = Regex.Match(subject, @"(?:^|,\s*)O=([^,]+)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    private static string CleanThumbprint(string thumbprint)
    {
        return Regex.Replace(thumbprint, @"[^0-9a-fA-F]", string.Empty).ToUpperInvariant();
    }
}
