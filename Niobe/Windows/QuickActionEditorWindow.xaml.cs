using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Niobe.Helpers;
using Niobe.Services;

namespace Niobe.Windows
{
    public partial class QuickActionEditorWindow : Window
    {
        private static readonly string[] PaletteHex = { "#8EA2FF", "#30D158", "#FF9F0A", "#5AC8FA", "#BF5AF2", "#FF453A" };

        private readonly QuickActionItem _workingItem;
        private readonly List<DisplayMonitorModeInfo> _monitors;
        private List<DisplayModeOption> _modes = new();
        private readonly List<AudioOutputDeviceInfo> _audioDevices;
        private int _selectedMonitorIdx = -1;
        private int _selectedModeIdx = -1;
        private int _selectedAudioAIdx = -1;
        private int _selectedAudioBIdx = -1;

        public QuickActionItem? SavedItem { get; private set; }

        public QuickActionEditorWindow(QuickActionItem? existing, SystemAudioService audioService)
        {
            InitializeComponent();

            _workingItem = existing != null
                ? CloneItem(existing)
                : new QuickActionItem { Kind = QuickActionKind.DisplayResolution, AccentHex = PaletteHex[0] };

            DialogTitleText.Text = existing != null ? "Изменить кнопку" : "Новая быстрая кнопка";
            NameBox.Text = existing != null ? existing.Name : string.Empty;

            _monitors = QuickActionsService.GetMonitors();
            _audioDevices = audioService.GetOutputDevices();

            BuildColorDots();
            PopulateMonitors();
            PopulateAudioDevices();
            LoadExistingFields();
            SelectKind(_workingItem.Kind);
        }

        private static QuickActionItem CloneItem(QuickActionItem src) => new()
        {
            Id = src.Id,
            Name = src.Name,
            Kind = src.Kind,
            AccentHex = src.AccentHex,
            IconGlyph = src.IconGlyph,
            MonitorDeviceName = src.MonitorDeviceName,
            TargetWidth = src.TargetWidth,
            TargetHeight = src.TargetHeight,
            TargetHz = src.TargetHz,
            RestoreWidth = src.RestoreWidth,
            RestoreHeight = src.RestoreHeight,
            RestoreHz = src.RestoreHz,
            TargetPath = src.TargetPath,
            Arguments = src.Arguments,
            IsShellCommand = src.IsShellCommand,
            RunHidden = src.RunHidden,
            AudioDeviceIdA = src.AudioDeviceIdA,
            AudioDeviceNameA = src.AudioDeviceNameA,
            AudioDeviceIdB = src.AudioDeviceIdB,
            AudioDeviceNameB = src.AudioDeviceNameB,
            Url = src.Url,
            SnippetText = src.SnippetText
        };

        private void BuildColorDots()
        {
            ColorDotsPanel.Children.Clear();
            foreach (var hex in PaletteHex)
            {
                string captured = hex;
                var c = (Color)ColorConverter.ConvertFromString(hex);
                var dot = new Border
                {
                    Width = 20,
                    Height = 20,
                    CornerRadius = new CornerRadius(10),
                    Margin = new Thickness(0, 0, 5, 0),
                    Background = UiBrushes.Get(c),
                    BorderBrush = string.Equals(_workingItem.AccentHex, hex, StringComparison.OrdinalIgnoreCase)
                        ? Brushes.White
                        : Brushes.Transparent,
                    BorderThickness = new Thickness(2),
                    Cursor = Cursors.Hand
                };
                dot.MouseLeftButtonDown += (s, e) =>
                {
                    _workingItem.AccentHex = captured;
                    BuildColorDots();
                };
                ColorDotsPanel.Children.Add(dot);
            }
        }

        private void PopulateMonitors()
        {
            if (_monitors.Count == 0)
            {
                _selectedMonitorIdx = -1;
                MonitorPickerText.Text = "Мониторы не найдены";
                ModePickerText.Text = "—";
                return;
            }

            int selIdx = 0;
            for (int i = 0; i < _monitors.Count; i++)
            {
                if (!string.IsNullOrEmpty(_workingItem.MonitorDeviceName) &&
                    string.Equals(_monitors[i].DeviceName, _workingItem.MonitorDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    selIdx = i;
                    break;
                }
            }
            ApplySelectedMonitor(selIdx);
        }

        private void ApplySelectedMonitor(int idx)
        {
            if (idx < 0 || idx >= _monitors.Count) return;
            _selectedMonitorIdx = idx;
            var mon = _monitors[idx];
            MonitorPickerText.Text = mon.FriendlyLabel;

            _modes = QuickActionsService.GetSupportedModes(mon.DeviceName);
            _selectedModeIdx = _modes.FindIndex(m => m.Width == _workingItem.TargetWidth && m.Height == _workingItem.TargetHeight);
            if (_selectedModeIdx >= 0)
            {
                var m = _modes[_selectedModeIdx];
                int maxHz = m.Frequencies.Count > 0 ? m.Frequencies[0] : 0;
                ModePickerText.Text = maxHz > 0 ? $"{m.Width}×{m.Height} (до {maxHz} Гц)" : $"{m.Width}×{m.Height}";
            }
            else
            {
                ModePickerText.Text = "Выберите разрешение";
            }

            if (string.IsNullOrWhiteSpace(RestoreWBox.Text) || RestoreWBox.Text == "0")
            {
                RestoreWBox.Text = mon.CurrentWidth.ToString();
                RestoreHBox.Text = mon.CurrentHeight.ToString();
                RestoreHzBox.Text = mon.CurrentHz.ToString();
            }
        }

        private void MonitorPicker_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_monitors.Count == 0) return;
            var labels = _monitors.Select(m => m.FriendlyLabel).ToList();
            ShowDarkDropdown(MonitorPickerBtn, labels, _selectedMonitorIdx, ApplySelectedMonitor);
        }

        private void ModePicker_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_modes.Count == 0) return;
            var labels = _modes.Select(m =>
            {
                int maxHz = m.Frequencies.Count > 0 ? m.Frequencies[0] : 0;
                return maxHz > 0 ? $"{m.Width}×{m.Height} (до {maxHz} Гц)" : $"{m.Width}×{m.Height}";
            }).ToList();

            ShowDarkDropdown(ModePickerBtn, labels, _selectedModeIdx, idx =>
            {
                _selectedModeIdx = idx;
                var m = _modes[idx];
                int maxHz = m.Frequencies.Count > 0 ? m.Frequencies[0] : 0;
                ModePickerText.Text = maxHz > 0 ? $"{m.Width}×{m.Height} (до {maxHz} Гц)" : $"{m.Width}×{m.Height}";
                TargetWBox.Text = m.Width.ToString();
                TargetHBox.Text = m.Height.ToString();
                TargetHzBox.Text = maxHz.ToString();
                if (string.IsNullOrWhiteSpace(NameBox.Text))
                    NameBox.Text = $"{m.Width}×{m.Height}";
            });
        }

        private void PopulateAudioDevices()
        {
            if (_audioDevices.Count == 0)
            {
                _selectedAudioAIdx = -1;
                _selectedAudioBIdx = -1;
                AudioAPickerText.Text = "Устройства не найдены";
                AudioBPickerText.Text = "Устройства не найдены";
                return;
            }

            int idxA = 0, idxB = _audioDevices.Count > 1 ? 1 : 0;
            for (int i = 0; i < _audioDevices.Count; i++)
            {
                if (!string.IsNullOrEmpty(_workingItem.AudioDeviceIdA) && _audioDevices[i].Id == _workingItem.AudioDeviceIdA)
                    idxA = i;
                if (!string.IsNullOrEmpty(_workingItem.AudioDeviceIdB) && _audioDevices[i].Id == _workingItem.AudioDeviceIdB)
                    idxB = i;
            }
            _selectedAudioAIdx = idxA;
            _selectedAudioBIdx = idxB;
            AudioAPickerText.Text = _audioDevices[idxA].Name;
            AudioBPickerText.Text = _audioDevices[idxB].Name;
        }

        private void AudioAPicker_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_audioDevices.Count == 0) return;
            var labels = _audioDevices.Select(d => d.Name).ToList();
            ShowDarkDropdown(AudioAPickerBtn, labels, _selectedAudioAIdx, idx =>
            {
                _selectedAudioAIdx = idx;
                AudioAPickerText.Text = _audioDevices[idx].Name;
            });
        }

        private void AudioBPicker_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_audioDevices.Count == 0) return;
            var labels = _audioDevices.Select(d => d.Name).ToList();
            ShowDarkDropdown(AudioBPickerBtn, labels, _selectedAudioBIdx, idx =>
            {
                _selectedAudioBIdx = idx;
                AudioBPickerText.Text = _audioDevices[idx].Name;
            });
        }

        private void ShowDarkDropdown(FrameworkElement target, IReadOnlyList<string> labels, int selectedIdx, Action<int> onPick)
        {
            var bgBrush = UiBrushes.Get(Color.FromRgb(17, 17, 22));
            var borderBrush = UiBrushes.Get(Color.FromRgb(42, 42, 53));
            var hoverBrush = UiBrushes.Get(Color.FromRgb(29, 29, 38));
            var selectedBg = UiBrushes.Get(Color.FromArgb(40, 142, 162, 255));
            var accentBrush = UiBrushes.Get(Color.FromRgb(142, 162, 255));
            var textBrush = UiBrushes.Get(Color.FromRgb(244, 244, 247));

            var menu = new ContextMenu
            {
                HasDropShadow = false,
                Background = bgBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(4),
                MinWidth = Math.Max(180, target.ActualWidth),
                PlacementTarget = target,
                Placement = PlacementMode.Bottom
            };

            var menuTmpl = new ControlTemplate(typeof(ContextMenu));
            var outer = new FrameworkElementFactory(typeof(Border));
            outer.SetValue(Border.BackgroundProperty, bgBrush);
            outer.SetValue(Border.BorderBrushProperty, borderBrush);
            outer.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            outer.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
            outer.SetValue(Border.PaddingProperty, new Thickness(4));
            outer.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
            scroll.SetValue(ScrollViewer.MaxHeightProperty, 240.0);
            scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);

            var presenter = new FrameworkElementFactory(typeof(ItemsPresenter));
            scroll.AppendChild(presenter);
            outer.AppendChild(scroll);
            menuTmpl.VisualTree = outer;
            menu.Template = menuTmpl;

            for (int i = 0; i < labels.Count; i++)
            {
                int capturedIdx = i;
                bool isSel = i == selectedIdx;

                var mi = new MenuItem
                {
                    Header = labels[i],
                    Foreground = isSel ? accentBrush : textBrush,
                    FontSize = 11.5,
                    FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal,
                    Cursor = Cursors.Hand
                };

                var itemTmpl = new ControlTemplate(typeof(MenuItem));
                var itemBorder = new FrameworkElementFactory(typeof(Border));
                itemBorder.Name = "ItemBorder";
                itemBorder.SetValue(Border.BackgroundProperty, isSel ? selectedBg : Brushes.Transparent);
                itemBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
                itemBorder.SetValue(Border.PaddingProperty, new Thickness(8, 6, 12, 6));
                itemBorder.SetValue(Border.MarginProperty, new Thickness(0, 1, 0, 1));

                var row = new FrameworkElementFactory(typeof(StackPanel));
                row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
                row.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

                var check = new FrameworkElementFactory(typeof(TextBlock));
                check.SetValue(TextBlock.TextProperty, isSel ? "\uE73E" : string.Empty);
                check.SetValue(TextBlock.FontFamilyProperty, UiBrushes.FluentIconFont);
                check.SetValue(TextBlock.FontSizeProperty, 10.0);
                check.SetValue(TextBlock.WidthProperty, 16.0);
                check.SetValue(TextBlock.ForegroundProperty, accentBrush);
                check.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                row.AppendChild(check);

                var cp = new FrameworkElementFactory(typeof(ContentPresenter));
                cp.SetValue(ContentPresenter.ContentSourceProperty, "Header");
                cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                row.AppendChild(cp);

                itemBorder.AppendChild(row);
                itemTmpl.VisualTree = itemBorder;

                var hoverTrigger = new Trigger { Property = MenuItem.IsHighlightedProperty, Value = true };
                hoverTrigger.Setters.Add(new Setter(Border.BackgroundProperty, hoverBrush, "ItemBorder"));
                itemTmpl.Triggers.Add(hoverTrigger);

                mi.Template = itemTmpl;
                mi.Click += (s, ev) => onPick(capturedIdx);
                menu.Items.Add(mi);
            }

            menu.IsOpen = true;
        }

        private void LoadExistingFields()
        {
            TargetWBox.Text = _workingItem.TargetWidth > 0 ? _workingItem.TargetWidth.ToString() : "1920";
            TargetHBox.Text = _workingItem.TargetHeight > 0 ? _workingItem.TargetHeight.ToString() : "1440";
            TargetHzBox.Text = _workingItem.TargetHz.ToString();
            if (_workingItem.RestoreWidth > 0) RestoreWBox.Text = _workingItem.RestoreWidth.ToString();
            if (_workingItem.RestoreHeight > 0) RestoreHBox.Text = _workingItem.RestoreHeight.ToString();
            if (_workingItem.RestoreHz > 0) RestoreHzBox.Text = _workingItem.RestoreHz.ToString();

            PathBox.Text = _workingItem.TargetPath;
            ArgsBox.Text = _workingItem.Arguments;
            IsShellCheck.IsChecked = _workingItem.IsShellCommand;
            RunHiddenCheck.IsChecked = _workingItem.RunHidden;
            UrlBox.Text = _workingItem.Url;
            SnippetBox.Text = _workingItem.SnippetText;
        }

        private void SelectKind(QuickActionKind kind)
        {
            _workingItem.Kind = kind;
            PanelResolution.Visibility = kind == QuickActionKind.DisplayResolution ? Visibility.Visible : Visibility.Collapsed;
            PanelLaunch.Visibility = kind == QuickActionKind.LaunchOrScript ? Visibility.Visible : Visibility.Collapsed;
            PanelAudio.Visibility = kind == QuickActionKind.AudioOutputToggle ? Visibility.Visible : Visibility.Collapsed;
            PanelUrl.Visibility = kind == QuickActionKind.OpenUrl ? Visibility.Visible : Visibility.Collapsed;
            PanelSnippet.Visibility = kind == QuickActionKind.CopySnippet ? Visibility.Visible : Visibility.Collapsed;

            void StyleChip(Border btn, bool active)
            {
                btn.Background = UiBrushes.Get(active ? Color.FromArgb(46, 142, 162, 255) : Color.FromRgb(20, 20, 24));
                btn.BorderBrush = UiBrushes.Get(active ? Color.FromRgb(142, 162, 255) : Color.FromRgb(37, 37, 45));
            }
            StyleChip(KindResBtn, kind == QuickActionKind.DisplayResolution);
            StyleChip(KindLaunchBtn, kind == QuickActionKind.LaunchOrScript);
            StyleChip(KindAudioBtn, kind == QuickActionKind.AudioOutputToggle);
            StyleChip(KindUrlBtn, kind == QuickActionKind.OpenUrl);
            StyleChip(KindSnippetBtn, kind == QuickActionKind.CopySnippet);
        }

        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }

        private void Close_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Close();
        }

        private void KindRes_Click(object sender, MouseButtonEventArgs e) => SelectKind(QuickActionKind.DisplayResolution);
        private void KindLaunch_Click(object sender, MouseButtonEventArgs e) => SelectKind(QuickActionKind.LaunchOrScript);
        private void KindAudio_Click(object sender, MouseButtonEventArgs e) => SelectKind(QuickActionKind.AudioOutputToggle);
        private void KindUrl_Click(object sender, MouseButtonEventArgs e) => SelectKind(QuickActionKind.OpenUrl);
        private void KindSnippet_Click(object sender, MouseButtonEventArgs e) => SelectKind(QuickActionKind.CopySnippet);

        private void BrowseFile_Click(object sender, MouseButtonEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Выберите программу, скрипт или файл",
                Filter = "Программы и скрипты|*.exe;*.bat;*.cmd;*.ps1;*.lnk|Все файлы|*.*"
            };
            if (dlg.ShowDialog(this) == true)
            {
                PathBox.Text = dlg.FileName;
                if (string.IsNullOrWhiteSpace(NameBox.Text))
                    NameBox.Text = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
            }
        }

        private void Save_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            ErrorText.Text = string.Empty;

            _workingItem.IconGlyph = QuickActionsService.GetDefaultGlyph(_workingItem.Kind);

            switch (_workingItem.Kind)
            {
                case QuickActionKind.DisplayResolution:
                    if (!int.TryParse(TargetWBox.Text.Trim(), out int tw) || tw < 640 ||
                        !int.TryParse(TargetHBox.Text.Trim(), out int th) || th < 480)
                    {
                        ErrorText.Text = "Укажите корректное целевое разрешение (мин. 640×480)";
                        return;
                    }
                    int.TryParse(TargetHzBox.Text.Trim(), out int thz);
                    int.TryParse(RestoreWBox.Text.Trim(), out int rw);
                    int.TryParse(RestoreHBox.Text.Trim(), out int rh);
                    int.TryParse(RestoreHzBox.Text.Trim(), out int rhz);

                    _workingItem.MonitorDeviceName = _selectedMonitorIdx >= 0 && _selectedMonitorIdx < _monitors.Count
                        ? _monitors[_selectedMonitorIdx].DeviceName
                        : string.Empty;
                    _workingItem.TargetWidth = tw;
                    _workingItem.TargetHeight = th;
                    _workingItem.TargetHz = Math.Max(0, thz);
                    _workingItem.RestoreWidth = rw;
                    _workingItem.RestoreHeight = rh;
                    _workingItem.RestoreHz = Math.Max(0, rhz);
                    _workingItem.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? $"{tw}×{th}" : NameBox.Text.Trim();
                    break;

                case QuickActionKind.LaunchOrScript:
                    if (string.IsNullOrWhiteSpace(PathBox.Text))
                    {
                        ErrorText.Text = "Укажите путь к файлу или команду";
                        return;
                    }
                    _workingItem.TargetPath = PathBox.Text.Trim();
                    _workingItem.Arguments = ArgsBox.Text.Trim();
                    _workingItem.IsShellCommand = IsShellCheck.IsChecked == true;
                    _workingItem.RunHidden = RunHiddenCheck.IsChecked == true;
                    _workingItem.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Запуск" : NameBox.Text.Trim();
                    break;

                case QuickActionKind.AudioOutputToggle:
                    if (_audioDevices.Count < 2 || _selectedAudioAIdx < 0 || _selectedAudioBIdx < 0)
                    {
                        ErrorText.Text = "Выберите два устройства вывода звука";
                        return;
                    }
                    var devA = _audioDevices[_selectedAudioAIdx];
                    var devB = _audioDevices[_selectedAudioBIdx];
                    _workingItem.AudioDeviceIdA = devA.Id;
                    _workingItem.AudioDeviceNameA = devA.Name;
                    _workingItem.AudioDeviceIdB = devB.Id;
                    _workingItem.AudioDeviceNameB = devB.Name;
                    _workingItem.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Аудио A⇄B" : NameBox.Text.Trim();
                    break;

                case QuickActionKind.OpenUrl:
                    if (string.IsNullOrWhiteSpace(UrlBox.Text))
                    {
                        ErrorText.Text = "Укажите ссылку (URL)";
                        return;
                    }
                    _workingItem.Url = UrlBox.Text.Trim();
                    _workingItem.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Сайт" : NameBox.Text.Trim();
                    break;

                case QuickActionKind.CopySnippet:
                    if (string.IsNullOrEmpty(SnippetBox.Text))
                    {
                        ErrorText.Text = "Введите текст для копирования";
                        return;
                    }
                    _workingItem.SnippetText = SnippetBox.Text;
                    _workingItem.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? "Текст" : NameBox.Text.Trim();
                    break;
            }

            SavedItem = _workingItem;
            Close();
        }
    }
}
