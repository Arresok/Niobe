using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Niobe.Sync.Protocol
{
    public static class SyncCryptoHelper
    {
        private const int NonceSize = 12;
        private const int TagSize = 16;

        private static readonly Regex OtpKeywordRegex = new(
            @"(код|code|otp|парол|подтвержд|verify|pin|sms|вход|авториз|однораз|security|confirm|пароль)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex OtpDigitsRegex = new(
            @"(?<!\d)(\d{4,8})(?!\d)",
            RegexOptions.Compiled);

        public static string GenerateSecret()
        {
            byte[] bytes = RandomNumberGenerator.GetBytes(32);
            return Convert.ToBase64String(bytes)
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');
        }

        public static string ComputeSha256Hex(string input)
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(input ?? string.Empty);
            return ComputeSha256Hex(utf8);
        }

        public static string ComputeSha256Hex(ReadOnlySpan<byte> bytes)
        {
            byte[] hash = SHA256.HashData(bytes);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public static string ComputeAuthKey(string syncSecret) =>
            ComputeSha256Hex("niobe-auth-v1:" + (syncSecret ?? string.Empty));

        private static byte[] DeriveAesKey(string syncSecret) =>
            SHA256.HashData(Encoding.UTF8.GetBytes("niobe-e2ee-v1:" + (syncSecret ?? string.Empty)));

        public static string EncryptString(string plaintext, string syncSecret)
        {
            byte[] key = DeriveAesKey(syncSecret);
            byte[] plainBytes = Encoding.UTF8.GetBytes(plaintext ?? string.Empty);
            byte[] output = new byte[NonceSize + TagSize + plainBytes.Length];

            RandomNumberGenerator.Fill(output.AsSpan(0, NonceSize));
            var tagSpan = output.AsSpan(NonceSize, TagSize);
            var cipherSpan = output.AsSpan(NonceSize + TagSize, plainBytes.Length);

            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(output.AsSpan(0, NonceSize), plainBytes, cipherSpan, tagSpan);
            return Convert.ToBase64String(output);
        }

        public static bool TryDecryptString(string cipherBase64, string syncSecret, out string plaintext)
        {
            plaintext = string.Empty;
            if (string.IsNullOrWhiteSpace(cipherBase64) || string.IsNullOrWhiteSpace(syncSecret))
                return false;

            try
            {
                byte[] raw = Convert.FromBase64String(cipherBase64);
                if (raw.Length < NonceSize + TagSize)
                    return false;

                byte[] key = DeriveAesKey(syncSecret);
                var nonce = raw.AsSpan(0, NonceSize);
                var tag = raw.AsSpan(NonceSize, TagSize);
                var cipher = raw.AsSpan(NonceSize + TagSize);
                byte[] plainBytes = new byte[cipher.Length];

                using var aes = new AesGcm(key, TagSize);
                aes.Decrypt(nonce, cipher, tag, plainBytes);
                plaintext = Encoding.UTF8.GetString(plainBytes);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static string? ExtractOtpCode(string? title, string? body)
        {
            string combined = string.Concat(title ?? string.Empty, " ", body ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(combined))
                return null;

            bool hasKeyword = OtpKeywordRegex.IsMatch(combined);
            bool isShortSnippet = combined.Length <= 24;
            if (!hasKeyword && !isShortSnippet)
                return null;

            foreach (Match m in OtpDigitsRegex.Matches(combined))
            {
                string candidate = m.Groups[1].Value;
                if (candidate.Length == 4 &&
                    int.TryParse(candidate, out int year) &&
                    year >= 1900 && year <= 2099 &&
                    !hasKeyword)
                {
                    continue;
                }

                if (candidate.Length == 4 &&
                    int.TryParse(candidate, out int strictYear) &&
                    strictYear >= 1900 && strictYear <= 2099 &&
                    !Regex.IsMatch(combined, @"\b(код|code|otp|pin)\b\s*[:\-]?\s*" + candidate, RegexOptions.IgnoreCase))
                {
                    continue;
                }

                return candidate;
            }

            return null;
        }
    }
}
