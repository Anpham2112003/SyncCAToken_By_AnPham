using System.Security.Cryptography;

namespace SyncCAToken_By_AnPham.Services;

internal static class SigningErrors
{
    // Windows crypto/smart-card HRESULTs: https://learn.microsoft.com/en-us/windows/win32/com/com-error-codes-4
    internal static (string Code, string Message) From(Exception error)
    {
        var code = unchecked((uint)error.HResult);
        var message = error.Message.ToLowerInvariant();
        if (error is OperationCanceledException || code is 0x8010006E or 0x80100002 or 0x80090036 or 0x800704C7)
            return ("USER_CANCELLED", "Người dùng đã hủy thao tác nhập mã PIN USB Token.");
        if (code == 0x8010006C)
            return ("PIN_BLOCKED", "USB Token đã bị khóa PIN do nhập sai nhiều lần.");
        if (code == 0x8010006B)
            return ("PIN_INCORRECT", "Mã PIN USB Token không chính xác.");
        if (code is 0x8010000C or 0x80100069)
            return ("TOKEN_NOT_FOUND", "Không tìm thấy USB Token. Vui lòng kiểm tra lại kết nối USB Token.");
        // Some token providers return a generic HRESULT with a localized message.
        if (message.Contains("cancelled") || message.Contains("canceled") || message.Contains("hủy"))
            return ("USER_CANCELLED", "Người dùng đã hủy thao tác nhập mã PIN USB Token.");
        if (message.Contains("blocked") || message.Contains("khóa pin"))
            return ("PIN_BLOCKED", "USB Token đã bị khóa PIN do nhập sai nhiều lần.");
        if (message.Contains("pin") || message.Contains("chv"))
            return ("PIN_INCORRECT", "Mã PIN USB Token không chính xác.");
        if (message.Contains("no smartcard") || message.Contains("smart card removed"))
            return ("TOKEN_NOT_FOUND", "Không tìm thấy USB Token. Vui lòng kiểm tra lại kết nối USB Token.");
        return ("SIGNING_FAILED", $"Lỗi chữ ký số: {error.Message}");
    }
}
