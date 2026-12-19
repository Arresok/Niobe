using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Niobe.Services;

namespace Niobe.Windows
{
    public partial class TotpAddWindow : Window
    {
        public List<TotpAccount> ImportedAccounts { get; } = new();
        public bool RequestScreenScan { get; private set; }

        public TotpAddWindow()
        {
            InitializeComponent();
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void Close_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Close();
        }

        private void ScanScreen_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            RequestScreenScan = true;
            Close();
        }

        private void ImportClipboard_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ErrorText.Text = string.Empty;

            try
            {
                if (Clipboard.ContainsImage())
                {
                    BitmapSource? bmp = null;
                    try
                    {
                        if (Clipboard.GetData("PNG") is Stream s)
                        {
                            using var ms = new MemoryStream();
                            s.CopyTo(ms);
                            ms.Position = 0;
                            var frame = BitmapFrame.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                            frame.Freeze();
                            bmp = frame;
                        }
                    }
                    catch { }
                    bmp ??= Clipboard.GetImage();

                    if (bmp != null)
                    {
                        string? decoded = TotpAuthenticatorService.DecodeQrFromBitmap(bmp);
                        if (!string.IsNullOrWhiteSpace(decoded))
                        {
                            TryFinishWithParsedText(decoded);
                            return;
                        }
                        ErrorText.Text = "QR-код на картинке не распознан";
                        return;
                    }
                }

                if (Clipboard.ContainsText())
                {
                    string txt = Clipboard.GetText().Trim();
                    if (!string.IsNullOrWhiteSpace(txt))
                    {
                        var parsed = TotpAuthenticatorService.ParseUriOrSecret(txt, IssuerBox.Text, AccountBox.Text);
                        if (parsed.Count > 1 || txt.StartsWith("otpauth", StringComparison.OrdinalIgnoreCase))
                        {
                            TryFinishWithParsedText(txt);
                            return;
                        }
                        SecretBox.Text = txt;
                        return;
                    }
                }

                ErrorText.Text = "В буфере нет QR-картинки или ключа";
            }
            catch (Exception ex)
            {
                ErrorText.Text = $"Ошибка: {ex.Message}";
            }
        }

        private void ImportFile_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ErrorText.Text = string.Empty;

            var dlg = new OpenFileDialog
            {
                Title = "Выберите изображение с QR-кодом 2FA",
                Filter = "Изображения|*.png;*.jpg;*.jpeg;*.webp;*.bmp"
            };
            if (dlg.ShowDialog(this) != true) return;

            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(dlg.FileName, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                string? decoded = TotpAuthenticatorService.DecodeQrFromBitmap(bmp);
                if (string.IsNullOrWhiteSpace(decoded))
                {
                    ErrorText.Text = "QR-код в выбранном файле не найден";
                    return;
                }
                TryFinishWithParsedText(decoded);
            }
            catch (Exception ex)
            {
                ErrorText.Text = $"Не удалось прочитать файл: {ex.Message}";
            }
        }

        private void TryFinishWithParsedText(string text)
        {
            var parsed = TotpAuthenticatorService.ParseUriOrSecret(text, IssuerBox.Text, AccountBox.Text);
            if (parsed.Count == 0)
            {
                ErrorText.Text = "QR-код не содержит данных 2FA";
                return;
            }
            ImportedAccounts.Clear();
            ImportedAccounts.AddRange(parsed);
            Close();
        }

        private void SecretBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ErrorText.Text = string.Empty;
            string raw = SecretBox.Text.Trim();
            if (string.IsNullOrEmpty(raw))
            {
                PreviewStatusText.Text = "Поддерживается экспорт нескольких аккаунтов из Google Authenticator";
                PreviewStatusText.Foreground = new SolidColorBrush(Color.FromRgb(114, 114, 127));
                PreviewCodeText.Text = string.Empty;
                return;
            }

            var parsed = TotpAuthenticatorService.ParseUriOrSecret(raw, IssuerBox.Text, AccountBox.Text);
            if (parsed.Count == 0)
            {
                PreviewStatusText.Text = "Неверный ключ Base32 или ссылка otpauth://";
                PreviewStatusText.Foreground = new SolidColorBrush(Color.FromRgb(255, 105, 97));
                PreviewCodeText.Text = string.Empty;
            }
            else if (parsed.Count == 1)
            {
                var (_, formatted, rem, _) = TotpAuthenticatorService.ComputeCode(parsed[0]);
                PreviewStatusText.Text = $"Готово: {parsed[0].Issuer} (обновится через {rem}с)";
                PreviewStatusText.Foreground = new SolidColorBrush(Color.FromRgb(160, 160, 174));
                PreviewCodeText.Text = formatted;
            }
            else
            {
                PreviewStatusText.Text = $"Найдено аккаунтов для импорта: {parsed.Count}";
                PreviewStatusText.Foreground = new SolidColorBrush(Color.FromRgb(48, 209, 88));
                PreviewCodeText.Text = $"+{parsed.Count}";
            }
        }

        private void Save_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            var parsed = TotpAuthenticatorService.ParseUriOrSecret(SecretBox.Text, IssuerBox.Text, AccountBox.Text);
            if (parsed.Count == 0)
            {
                ErrorText.Text = "Введите корректный ключ Base32 или ссылку otpauth://";
                return;
            }
            ImportedAccounts.Clear();
            ImportedAccounts.AddRange(parsed);
            Close();
        }
    }
}
