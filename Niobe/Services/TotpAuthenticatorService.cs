using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using ZXing;
using ZXing.Windows.Compatibility;

namespace Niobe.Services
{
    public sealed class TotpAccount
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Issuer { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public string SecretBase32 { get; set; } = string.Empty;
        public string Algorithm { get; set; } = "SHA1"; // SHA1 | SHA256 | SHA512
        public int Digits { get; set; } = 6;
        public int Period { get; set; } = 30;
    }

    /// <summary>
    /// Local RFC 6238 TOTP authenticator service encrypted with Windows DPAPI (crypt32.dll).
    /// Supports Google Authenticator multi-account export URIs (otpauth-migration://),
    /// standard otpauth:// URIs, raw Base32 keys, and QR code decoding via ZXing.
    /// </summary>
    public sealed class TotpAuthenticatorService
    {
        private static readonly string VaultPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Niobe",
            "totp_vault.dat");

        private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;
        private readonly object _lock = new();
        private List<TotpAccount> _accounts = new();

        public IReadOnlyList<TotpAccount> Accounts
        {
            get
            {
                lock (_lock) return _accounts.ToList();
            }
        }

        public void Load()
        {
            lock (_lock)
            {
                _accounts = new List<TotpAccount>();
                try
                {
                    if (!File.Exists(VaultPath)) return;
                    byte[] protectedBytes = File.ReadAllBytes(VaultPath);
                    if (protectedBytes.Length == 0) return;

                    byte[] plainBytes = DpapiUnprotect(protectedBytes);
                    try
                    {
                        string json = Encoding.UTF8.GetString(plainBytes);
                        var loaded = JsonSerializer.Deserialize<List<TotpAccount>>(json);
                        if (loaded != null)
                            _accounts = loaded.Where(a => !string.IsNullOrWhiteSpace(a.SecretBase32)).ToList();
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(plainBytes);
                    }
                }
                catch
                {
                    _accounts = new List<TotpAccount>();
                }
            }
        }

        public void Save()
        {
            lock (_lock)
            {
                try
                {
                    string? dir = Path.GetDirectoryName(VaultPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                    string json = JsonSerializer.Serialize(_accounts, new JsonSerializerOptions { WriteIndented = false });
                    byte[] plainBytes = Encoding.UTF8.GetBytes(json);
                    byte[] protectedBytes;
                    try
                    {
                        protectedBytes = DpapiProtect(plainBytes);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(plainBytes);
                    }

                    string tmp = VaultPath + ".tmp";
                    File.WriteAllBytes(tmp, protectedBytes);
                    File.Move(tmp, VaultPath, overwrite: true);
                }
                catch { }
            }
        }

        public int AddAccounts(IEnumerable<TotpAccount> newAccounts)
        {
            int added = 0;
            lock (_lock)
            {
                foreach (var acc in newAccounts)
                {
                    string cleanSecret = NormalizeBase32(acc.SecretBase32);
                    if (!TryDecodeBase32(cleanSecret, out _)) continue;

                    bool exists = _accounts.Any(a =>
                        string.Equals(NormalizeBase32(a.SecretBase32), cleanSecret, StringComparison.Ordinal) &&
                        string.Equals(a.Issuer, acc.Issuer, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(a.AccountName, acc.AccountName, StringComparison.OrdinalIgnoreCase));
                    if (exists) continue;

                    acc.Id = string.IsNullOrWhiteSpace(acc.Id) ? Guid.NewGuid().ToString("N") : acc.Id;
                    acc.SecretBase32 = cleanSecret;
                    acc.Digits = acc.Digits == 8 ? 8 : 6;
                    acc.Period = acc.Period > 0 ? acc.Period : 30;
                    acc.Algorithm = string.IsNullOrWhiteSpace(acc.Algorithm) ? "SHA1" : acc.Algorithm.ToUpperInvariant();
                    _accounts.Add(acc);
                    added++;
                }
            }
            if (added > 0) Save();
            return added;
        }

        public void RemoveAccount(string id)
        {
            bool changed;
            lock (_lock)
            {
                changed = _accounts.RemoveAll(a => string.Equals(a.Id, id, StringComparison.Ordinal)) > 0;
            }
            if (changed) Save();
        }

        public static (string Code, string FormattedCode, int SecondsRemaining, double Progress) ComputeCode(
            TotpAccount account,
            DateTime? utcNow = null)
        {
            int period = account.Period > 0 ? account.Period : 30;
            int digits = account.Digits == 8 ? 8 : 6;
            long unixSec = new DateTimeOffset(utcNow ?? DateTime.UtcNow).ToUnixTimeSeconds();
            long counter = unixSec / period;
            int remaining = period - (int)(unixSec % period);
            double progress = Math.Clamp((double)remaining / period, 0.0, 1.0);

            if (!TryDecodeBase32(account.SecretBase32, out byte[] secret) || secret.Length == 0)
            {
                string empty = new string('-', digits);
                return (empty, FormatDigits(empty), remaining, progress);
            }

            byte[] counterBytes = BitConverter.GetBytes(counter);
            if (BitConverter.IsLittleEndian) Array.Reverse(counterBytes);

            byte[]? hash = null;
            try
            {
                switch ((account.Algorithm ?? "SHA1").ToUpperInvariant())
                {
                    case "SHA256":
                        using (var h = new HMACSHA256(secret)) hash = h.ComputeHash(counterBytes);
                        break;
                    case "SHA512":
                        using (var h = new HMACSHA512(secret)) hash = h.ComputeHash(counterBytes);
                        break;
                    default:
                        using (var h = new HMACSHA1(secret)) hash = h.ComputeHash(counterBytes);
                        break;
                }

                int offset = hash[^1] & 0x0F;
                int binary = ((hash[offset] & 0x7F) << 24)
                           | ((hash[offset + 1] & 0xFF) << 16)
                           | ((hash[offset + 2] & 0xFF) << 8)
                           | (hash[offset + 3] & 0xFF);

                int mod = digits == 8 ? 100_000_000 : 1_000_000;
                string code = (binary % mod).ToString().PadLeft(digits, '0');
                return (code, FormatDigits(code), remaining, progress);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
                if (hash != null) CryptographicOperations.ZeroMemory(hash);
            }
        }

        private static string FormatDigits(string code)
        {
            if (code.Length == 6) return code.Substring(0, 3) + " " + code.Substring(3, 3);
            if (code.Length == 8) return code.Substring(0, 4) + " " + code.Substring(4, 4);
            return code;
        }

        public static string? DecodeQrFromBitmap(BitmapSource source)
        {
            if (source == null || source.PixelWidth < 8 || source.PixelHeight < 8)
                return null;

            try
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(source));
                using var ms = new MemoryStream();
                enc.Save(ms);
                ms.Position = 0;
                using var bmp = new Bitmap(ms);

                var reader = new BarcodeReader
                {
                    AutoRotate = true,
                    Options = new ZXing.Common.DecodingOptions
                    {
                        TryHarder = true,
                        PossibleFormats = new[] { BarcodeFormat.QR_CODE }
                    }
                };
                var res = reader.Decode(bmp);
                return res?.Text;
            }
            catch
            {
                return null;
            }
        }

        public static List<TotpAccount> ParseUriOrSecret(string? input, string fallbackIssuer = "", string fallbackAccount = "")
        {
            var list = new List<TotpAccount>();
            if (string.IsNullOrWhiteSpace(input)) return list;
            string trimmed = input.Trim();

            if (trimmed.StartsWith("otpauth-migration://", StringComparison.OrdinalIgnoreCase))
            {
                return ParseGoogleMigrationUri(trimmed);
            }

            if (trimmed.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase))
            {
                var acc = ParseSingleOtpAuthUri(trimmed);
                if (acc != null) list.Add(acc);
                return list;
            }

            // Raw Base32 key fallback
            string normalized = NormalizeBase32(trimmed);
            if (TryDecodeBase32(normalized, out byte[] raw) && raw.Length >= 5)
            {
                list.Add(new TotpAccount
                {
                    Issuer = string.IsNullOrWhiteSpace(fallbackIssuer) ? "2FA Аккаунт" : fallbackIssuer.Trim(),
                    AccountName = fallbackAccount.Trim(),
                    SecretBase32 = normalized,
                    Algorithm = "SHA1",
                    Digits = 6,
                    Period = 30
                });
            }
            return list;
        }

        private static TotpAccount? ParseSingleOtpAuthUri(string uriText)
        {
            try
            {
                var uri = new Uri(uriText);
                if (!string.Equals(uri.Host, "totp", StringComparison.OrdinalIgnoreCase))
                    return null;

                var query = ParseQueryString(uri.Query);
                if (!query.TryGetValue("secret", out string? secret) || string.IsNullOrWhiteSpace(secret))
                    return null;

                string cleanSecret = NormalizeBase32(secret);
                if (!TryDecodeBase32(cleanSecret, out _)) return null;

                string label = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
                string issuerFromLabel = string.Empty;
                string accountName = label;
                int colonIdx = label.IndexOf(':');
                if (colonIdx > 0)
                {
                    issuerFromLabel = label.Substring(0, colonIdx).Trim();
                    accountName = label.Substring(colonIdx + 1).Trim();
                }

                query.TryGetValue("issuer", out string? issuerQuery);
                query.TryGetValue("algorithm", out string? algo);
                query.TryGetValue("digits", out string? digitsStr);
                query.TryGetValue("period", out string? periodStr);

                int digits = int.TryParse(digitsStr, out int d) && d == 8 ? 8 : 6;
                int period = int.TryParse(periodStr, out int p) && p > 0 ? p : 30;
                string algorithm = (algo ?? "SHA1").ToUpperInvariant();
                if (algorithm != "SHA1" && algorithm != "SHA256" && algorithm != "SHA512")
                    algorithm = "SHA1";

                string issuer = !string.IsNullOrWhiteSpace(issuerQuery) ? issuerQuery!.Trim() : issuerFromLabel;
                if (string.IsNullOrWhiteSpace(issuer)) issuer = "2FA Аккаунт";

                return new TotpAccount
                {
                    Issuer = issuer,
                    AccountName = accountName,
                    SecretBase32 = cleanSecret,
                    Algorithm = algorithm,
                    Digits = digits,
                    Period = period
                };
            }
            catch
            {
                return null;
            }
        }

        private static List<TotpAccount> ParseGoogleMigrationUri(string uriText)
        {
            var result = new List<TotpAccount>();
            try
            {
                var uri = new Uri(uriText);
                var query = ParseQueryString(uri.Query);
                if (!query.TryGetValue("data", out string? dataParam) || string.IsNullOrWhiteSpace(dataParam))
                    return result;

                // Normalize URL-safe/space-corrupted base64
                string b64 = dataParam.Trim().Replace(' ', '+').Replace('-', '+').Replace('_', '/');
                int mod = b64.Length % 4;
                if (mod == 2) b64 += "==";
                else if (mod == 3) b64 += "=";

                byte[] payload = Convert.FromBase64String(b64);
                int pos = 0;
                while (pos < payload.Length)
                {
                    ulong tag = ReadVarint(payload, ref pos);
                    int fieldNo = (int)(tag >> 3);
                    int wireType = (int)(tag & 0x07);

                    if (fieldNo == 1 && wireType == 2) // repeated OtpParameters
                    {
                        int len = (int)ReadVarint(payload, ref pos);
                        if (pos + len > payload.Length) break;
                        var acc = ParseOtpParameters(payload, pos, pos + len);
                        if (acc != null) result.Add(acc);
                        pos += len;
                    }
                    else
                    {
                        SkipField(payload, ref pos, wireType);
                    }
                }
            }
            catch { }
            return result;
        }

        private static TotpAccount? ParseOtpParameters(byte[] buf, int start, int end)
        {
            byte[] secretBytes = Array.Empty<byte>();
            string name = string.Empty;
            string issuer = string.Empty;
            int algo = 1; // 1=SHA1, 2=SHA256, 3=SHA512
            int digits = 1; // 1=6 digits, 2=8 digits
            int type = 2; // 1=HOTP, 2=TOTP

            int pos = start;
            while (pos < end)
            {
                ulong tag = ReadVarint(buf, ref pos);
                int fieldNo = (int)(tag >> 3);
                int wireType = (int)(tag & 0x07);

                if (wireType == 2)
                {
                    int len = (int)ReadVarint(buf, ref pos);
                    if (pos + len > end) break;
                    if (fieldNo == 1)
                    {
                        secretBytes = new byte[len];
                        Buffer.BlockCopy(buf, pos, secretBytes, 0, len);
                    }
                    else if (fieldNo == 2)
                    {
                        name = Encoding.UTF8.GetString(buf, pos, len);
                    }
                    else if (fieldNo == 3)
                    {
                        issuer = Encoding.UTF8.GetString(buf, pos, len);
                    }
                    pos += len;
                }
                else if (wireType == 0)
                {
                    int v = (int)ReadVarint(buf, ref pos);
                    if (fieldNo == 4) algo = v;
                    else if (fieldNo == 5) digits = v;
                    else if (fieldNo == 6) type = v;
                }
                else
                {
                    SkipField(buf, ref pos, wireType);
                }
            }

            if (secretBytes.Length == 0 || type == 1) return null; // skip HOTP-only

            if (string.IsNullOrWhiteSpace(issuer) && name.Contains(':'))
            {
                int idx = name.IndexOf(':');
                issuer = name.Substring(0, idx).Trim();
                name = name.Substring(idx + 1).Trim();
            }

            return new TotpAccount
            {
                Issuer = string.IsNullOrWhiteSpace(issuer) ? "Google Auth" : issuer.Trim(),
                AccountName = name.Trim(),
                SecretBase32 = EncodeBase32(secretBytes),
                Algorithm = algo switch
                {
                    2 => "SHA256",
                    3 => "SHA512",
                    _ => "SHA1"
                },
                Digits = digits == 2 ? 8 : 6,
                Period = 30
            };
        }

        private static ulong ReadVarint(byte[] buf, ref int pos)
        {
            ulong result = 0;
            int shift = 0;
            while (pos < buf.Length)
            {
                byte b = buf[pos++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
                if (shift > 63) throw new System.FormatException("Varint overflow");
            }
            return result;
        }

        private static void SkipField(byte[] buf, ref int pos, int wireType)
        {
            switch (wireType)
            {
                case 0: ReadVarint(buf, ref pos); break;
                case 1: pos += 8; break;
                case 2:
                    int len = (int)ReadVarint(buf, ref pos);
                    pos += len;
                    break;
                case 5: pos += 4; break;
                default: pos = buf.Length; break;
            }
        }

        private static Dictionary<string, string> ParseQueryString(string query)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string q = query.TrimStart('?');
            if (string.IsNullOrEmpty(q)) return dict;
            foreach (var part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string key = Uri.UnescapeDataString(part.Substring(0, eq));
                string val = Uri.UnescapeDataString(part.Substring(eq + 1));
                dict[key] = val;
            }
            return dict;
        }

        private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        public static string NormalizeBase32(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;
            var sb = new StringBuilder(input.Length);
            foreach (char ch in input)
            {
                if (ch == ' ' || ch == '-' || ch == '=' || ch == '\t' || ch == '\r' || ch == '\n')
                    continue;
                sb.Append(char.ToUpperInvariant(ch));
            }
            return sb.ToString();
        }

        public static bool TryDecodeBase32(string? input, out byte[] bytes)
        {
            bytes = Array.Empty<byte>();
            string clean = NormalizeBase32(input);
            if (clean.Length == 0) return false;

            var output = new List<byte>((clean.Length * 5) / 8);
            int bitBuffer = 0;
            int bitsInBuffer = 0;

            foreach (char ch in clean)
            {
                int val = Base32Alphabet.IndexOf(ch);
                if (val < 0) return false;

                bitBuffer = (bitBuffer << 5) | val;
                bitsInBuffer += 5;

                if (bitsInBuffer >= 8)
                {
                    bitsInBuffer -= 8;
                    output.Add((byte)((bitBuffer >> bitsInBuffer) & 0xFF));
                }
            }

            bytes = output.ToArray();
            return bytes.Length > 0;
        }

        public static string EncodeBase32(byte[] data)
        {
            if (data == null || data.Length == 0) return string.Empty;
            var sb = new StringBuilder((data.Length * 8 + 4) / 5);
            int bitBuffer = 0;
            int bitsInBuffer = 0;

            foreach (byte b in data)
            {
                bitBuffer = (bitBuffer << 8) | b;
                bitsInBuffer += 8;
                while (bitsInBuffer >= 5)
                {
                    bitsInBuffer -= 5;
                    sb.Append(Base32Alphabet[(bitBuffer >> bitsInBuffer) & 0x1F]);
                }
            }
            if (bitsInBuffer > 0)
            {
                sb.Append(Base32Alphabet[(bitBuffer << (5 - bitsInBuffer)) & 0x1F]);
            }
            return sb.ToString();
        }

        // ==================== Windows DPAPI (crypt32.dll) ====================

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DATA_BLOB
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool CryptProtectData(
            ref DATA_BLOB pDataIn,
            string? szDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DATA_BLOB pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool CryptUnprotectData(
            ref DATA_BLOB pDataIn,
            IntPtr ppszDataDescr,
            IntPtr pOptionalEntropy,
            IntPtr pvReserved,
            IntPtr pPromptStruct,
            int dwFlags,
            out DATA_BLOB pDataOut);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        public static byte[] DpapiProtect(byte[] plainBytes)
        {
            var inBlob = new DATA_BLOB();
            try
            {
                inBlob.cbData = plainBytes.Length;
                inBlob.pbData = Marshal.AllocHGlobal(plainBytes.Length);
                Marshal.Copy(plainBytes, 0, inBlob.pbData, plainBytes.Length);

                if (!CryptProtectData(ref inBlob, "Niobe 2FA Vault", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out DATA_BLOB outBlob))
                    throw new InvalidOperationException("DPAPI CryptProtectData failed");

                try
                {
                    byte[] result = new byte[outBlob.cbData];
                    Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                    return result;
                }
                finally
                {
                    if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
                }
            }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
            }
        }

        public static byte[] DpapiUnprotect(byte[] protectedBytes)
        {
            var inBlob = new DATA_BLOB();
            try
            {
                inBlob.cbData = protectedBytes.Length;
                inBlob.pbData = Marshal.AllocHGlobal(protectedBytes.Length);
                Marshal.Copy(protectedBytes, 0, inBlob.pbData, protectedBytes.Length);

                if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out DATA_BLOB outBlob))
                    throw new InvalidOperationException("DPAPI CryptUnprotectData failed");

                try
                {
                    byte[] result = new byte[outBlob.cbData];
                    Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
                    return result;
                }
                finally
                {
                    if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
                }
            }
            finally
            {
                if (inBlob.pbData != IntPtr.Zero) Marshal.FreeHGlobal(inBlob.pbData);
            }
        }
    }
}
