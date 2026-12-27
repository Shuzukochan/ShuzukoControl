using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShuzukoControl.Core.Hardware;
using ShuzukoControl.Core.Models;
using SkiaSharp;
using Win32OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace ShuzukoControl.App.Views;

public partial class KeyboardView : System.Windows.Controls.UserControl
{
    private bool _suppress = true;
    private string _activeBrushHex = "#8B5CF6";
    private bool _isPaintingDrag;
    private readonly Dictionary<int, Border> _perKeyBorders = new();
    private readonly Dictionary<int, (Border Border, TextBlock Label)> _remapKeyWidgets = new();
    private XinmengKeyDef? _selectedRemapKey;
    private int _currentLayer; // 0 = Top, 1 = Fn

    // TFT interactive preview state
    private SKBitmap? _tftSourceBitmap;
    private bool _isDraggingTft;
    private System.Windows.Point _tftDragStart;
    private double _tftStartOffsetX;
    private double _tftStartOffsetY;
    private CancellationTokenSource? _tftUploadCts;

    public KeyboardView()
    {
        InitializeComponent();

        // Populate HID key combos
        foreach (var (label, code) in XinmengM75Layout.CommonHidKeys)
        {
            RemapTargetKeyCombo.Items.Add(new ComboBoxItem { Content = label, Tag = code });
            MacroKeyPicker.Items.Add(new ComboBoxItem { Content = label, Tag = code });
        }
        RemapTargetKeyCombo.SelectedIndex = 0;
        MacroKeyPicker.SelectedIndex = 0;
        RemapMediaCombo.SelectedIndex = 0;
        RemapMouseCombo.SelectedIndex = 0;
        RemapShortcutCombo.SelectedIndex = 0;
        RemapMacroModeCombo.SelectedIndex = 0;

        KbColorPicker.ColorChanged += hex =>
        {
            if (_suppress) return;
            App.Engine.Settings.XinmengKeyboard.ColorHex = hex;
        };
        KbColorPicker.ColorCommitted += hex =>
        {
            if (_suppress) return;
            var cfg = App.Engine.Settings.XinmengKeyboard;
            cfg.ColorHex = hex;
            cfg.Colorful = false;
            ChkKbColorful.IsChecked = false;
            if (cfg.LightMode == 0 || cfg.LightMode == (int)XinmengLightMode.UserLight)
            {
                cfg.LightMode = (int)XinmengLightMode.Static;
                SelectComboByTag(KbLightModeCombo, "1");
            }
            ApplyLightingToKeyboard();
        };

        BuildKeyboardCanvases();
        LoadFromSettings();
    }

    public void RefreshStatus()
    {
        bool connected = App.Engine.XinmengKeyboard.IsConnected;
        string mode = App.Engine.XinmengKeyboard.ConnectionLabel;
        StatusPillText.Text = mode;
        StatusDot.Fill = connected
            ? (System.Windows.Media.Brush)FindResource("StatusOkBrush")
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68));
    }

    private void LoadFromSettings()
    {
        _suppress = true;
        try
        {
            var cfg = App.Engine.Settings.XinmengKeyboard;
            RefreshStatus();

            ChkSyncWithCase.IsChecked = cfg.SyncWithCaseRgb;
            KbColorPicker.SetHex(cfg.ColorHex);
            ChkKbColorful.IsChecked = cfg.Colorful;
            SelectComboByTag(KbLightModeCombo, (cfg.LightMode == (int)XinmengLightMode.UserLight ? 1 : cfg.LightMode).ToString());
            KbBriSlider.Value = Math.Clamp(cfg.Brightness, 0, 5);
            KbBriValText.Text = $"{cfg.Brightness} / 5";
            KbSpdSlider.Value = Math.Clamp(cfg.Speed, 1, 5);
            KbSpdValText.Text = $"{cfg.Speed} / 5";
            SelectComboByTag(KbDirCombo, Math.Clamp(cfg.Direction, 0, 3).ToString());

            // TFT
            ChkAutoSyncTime.IsChecked = cfg.AutoSyncTimeOnStartup;
            TftZoomSlider.Value = Math.Clamp(cfg.TftZoom, 0.5, 3.5);
            TftZoomText.Text = $"{(int)Math.Round(cfg.TftZoom * 100)}%";
            TftDelaySlider.Value = Math.Clamp(cfg.TftDefaultDelayMs, 30, 300);
            TftDelayText.Text = $"{cfg.TftDefaultDelayMs} ms";
            if (!string.IsNullOrWhiteSpace(cfg.TftMediaPath) && File.Exists(cfg.TftMediaPath))
            {
                TftMediaFileText.Text = Path.GetFileName(cfg.TftMediaPath);
                LoadTftSourceBitmap(cfg.TftMediaPath);
            }

            // System settings
            SelectComboByTag(SleepTimeCombo, Math.Clamp(cfg.SleepTime, 0, 3).ToString());
            SelectComboByTag(DebounceCombo, Math.Clamp(cfg.DebounceLevel, 1, 5).ToString());
            ChkDisableWin.IsChecked = cfg.DisableWin;
            ChkDisableAltF4.IsChecked = cfg.DisableAltF4;
            ChkDisableAltTab.IsChecked = cfg.DisableAltTab;
            ChkFnToggle.IsChecked = cfg.FnToggleMode;

            RefreshPerKeyVisuals();
            RefreshRemapVisuals();
            RefreshMacroList();
        }
        finally
        {
            _suppress = false;
        }
    }

    private static void SelectComboByTag(System.Windows.Controls.ComboBox cb, string tag)
    {
        for (int i = 0; i < cb.Items.Count; i++)
        {
            if (cb.Items[i] is ComboBoxItem item && item.Tag?.ToString() == tag)
            {
                cb.SelectedIndex = i;
                return;
            }
        }
        if (cb.Items.Count > 0 && cb.SelectedIndex < 0) cb.SelectedIndex = 0;
    }

    private void SubTab_Changed(object sender, RoutedEventArgs e)
    {
        if (PanelLighting == null) return;
        PanelLighting.Visibility = TabLighting.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelTft.Visibility = TabTft.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelPerKey.Visibility = TabPerKey.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelRemap.Visibility = TabRemap.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelSettings.Visibility = TabSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RefreshStatus();
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 1. LIGHTING & CASE SYNC
    // ═══════════════════════════════════════════════════════════════════════════

    private void SyncWithCase_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        App.Engine.Settings.XinmengKeyboard.SyncWithCaseRgb = ChkSyncWithCase.IsChecked == true;
        App.Engine.SaveSettings();
        if (App.Engine.Settings.XinmengKeyboard.SyncWithCaseRgb)
        {
            App.Engine.ApplyRgbProfile();
            KbStatusText.Text = "✓ Đã đồng bộ LED Xinmeng M75 Pro cùng 9 quạt & RTX 5060 Ti!";
        }
        else
        {
            KbStatusText.Text = "Đã tắt đồng bộ — bạn có thể chỉnh hiệu ứng riêng cho bàn phím.";
        }
    }

    private void LightSetting_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress) return;
        var cfg = App.Engine.Settings.XinmengKeyboard;
        if (KbLightModeCombo.SelectedItem is ComboBoxItem mi && int.TryParse(mi.Tag?.ToString(), out int m))
            cfg.LightMode = m;
        if (KbDirCombo.SelectedItem is ComboBoxItem di && int.TryParse(di.Tag?.ToString(), out int d))
            cfg.Direction = d;
        ApplyLightingToKeyboard();
    }

    private void LightCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        App.Engine.Settings.XinmengKeyboard.Colorful = ChkKbColorful.IsChecked == true;
        ApplyLightingToKeyboard();
    }

    private void LightSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress) return;
        var cfg = App.Engine.Settings.XinmengKeyboard;
        cfg.Brightness = (int)Math.Round(KbBriSlider.Value);
        cfg.Speed = (int)Math.Round(KbSpdSlider.Value);
        KbBriValText.Text = $"{cfg.Brightness} / 5";
        KbSpdValText.Text = $"{cfg.Speed} / 5";
    }

    private void LightSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_suppress) return;
        ApplyLightingToKeyboard();
    }

    private void ApplyLighting_Click(object sender, RoutedEventArgs e) => ApplyLightingToKeyboard();

    private void ApplyLightingToKeyboard()
    {
        var cfg = App.Engine.Settings.XinmengKeyboard;
        App.Engine.SaveSettings();
        _ = Task.Run(() =>
        {
            bool ok = App.Engine.XinmengKeyboard.ApplyLighting(cfg);
            Dispatcher.BeginInvoke(() =>
            {
                KbStatusText.Text = ok
                    ? $"✓ Đã áp dụng LED bàn phím (Mode {cfg.LightMode}, {cfg.ColorHex}, độ sáng {cfg.Brightness}/5) lúc {DateTime.Now:HH:mm:ss}"
                    : $"⚠ {App.Engine.XinmengKeyboard.LastError}";
            });
        });
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 2. TFT 128x128 SCREEN (TIME SYNC & IMAGE / GIF UPLOAD)
    // ═══════════════════════════════════════════════════════════════════════════

    private void AutoSyncTime_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress) return;
        App.Engine.Settings.XinmengKeyboard.AutoSyncTimeOnStartup = ChkAutoSyncTime.IsChecked == true;
        App.Engine.SaveSettings();
    }

    private void SyncTime_Click(object sender, RoutedEventArgs e)
    {
        _ = Task.Run(() =>
        {
            bool ok = App.Engine.XinmengKeyboard.SyncTimeNow();
            Dispatcher.BeginInvoke(() =>
            {
                KbStatusText.Text = ok
                    ? $"✓ Đã đồng bộ ngày giờ ({DateTime.Now:dd/MM/yyyy HH:mm:ss}) lên màn hình TFT M75 Pro!"
                    : "⚠ Không gửi được lệnh đồng bộ giờ (bấm 1 phím bất kỳ để đánh thức bàn phím khỏi sleep rồi thử lại).";
            });
        });
    }

    private void TftBrowseMedia_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Win32OpenFileDialog
        {
            Title = "Chọn ảnh hoặc GIF cho màn hình TFT 128×128 (Xinmeng M75 Pro)",
            Filter = "Image / GIF (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp"
        };
        if (dlg.ShowDialog() == true)
        {
            var cfg = App.Engine.Settings.XinmengKeyboard;
            cfg.TftMediaPath = dlg.FileName;
            cfg.TftZoom = 1.0;
            cfg.TftOffsetX = 0;
            cfg.TftOffsetY = 0;
            _suppress = true;
            TftZoomSlider.Value = 1.0;
            TftZoomText.Text = "100%";
            _suppress = false;
            TftMediaFileText.Text = Path.GetFileName(dlg.FileName);
            App.Engine.SaveSettings();
            LoadTftSourceBitmap(dlg.FileName);
        }
    }

    private void LoadTftSourceBitmap(string path)
    {
        try
        {
            _tftSourceBitmap?.Dispose();
            _tftSourceBitmap = SKBitmap.Decode(path);
            UpdateTftPreview();
        }
        catch { }
    }

    private void UpdateTftPreview()
    {
        if (_tftSourceBitmap == null)
        {
            TftPreviewImage.Source = null;
            TftEmptyHint.Visibility = Visibility.Visible;
            return;
        }
        TftEmptyHint.Visibility = Visibility.Collapsed;
        var cfg = App.Engine.Settings.XinmengKeyboard;
        // Render preview at crisp 420x420 (2x retina for 210x210 box) while hardware upload uses exact 128x128 RGB565
        using var rendered = XinmengKeyboardController.RenderTransformed(_tftSourceBitmap, 420, cfg.TftZoom, cfg.TftOffsetX, cfg.TftOffsetY);
        using var img = SKImage.FromBitmap(rendered);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        var bi = new BitmapImage();
        using var ms = new MemoryStream(data.ToArray());
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        TftPreviewImage.Source = bi;
    }

    private void TftZoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress) return;
        var cfg = App.Engine.Settings.XinmengKeyboard;
        cfg.TftZoom = TftZoomSlider.Value;
        TftZoomText.Text = $"{(int)Math.Round(cfg.TftZoom * 100)}%";
        UpdateTftPreview();
    }

    private void TftResetFit_Click(object sender, RoutedEventArgs e)
    {
        var cfg = App.Engine.Settings.XinmengKeyboard;
        cfg.TftZoom = 1.0;
        cfg.TftOffsetX = 0;
        cfg.TftOffsetY = 0;
        _suppress = true;
        TftZoomSlider.Value = 1.0;
        TftZoomText.Text = "100%";
        _suppress = false;
        App.Engine.SaveSettings();
        UpdateTftPreview();
    }

    private void TftDelay_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppress) return;
        var cfg = App.Engine.Settings.XinmengKeyboard;
        cfg.TftDefaultDelayMs = (int)Math.Round(TftDelaySlider.Value);
        TftDelayText.Text = $"{cfg.TftDefaultDelayMs} ms";
        App.Engine.SaveSettings();
    }

    private void TftPreview_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_tftSourceBitmap == null) return;
        _isDraggingTft = true;
        _tftDragStart = e.GetPosition(TftPreviewFrame);
        _tftStartOffsetX = App.Engine.Settings.XinmengKeyboard.TftOffsetX;
        _tftStartOffsetY = App.Engine.Settings.XinmengKeyboard.TftOffsetY;
        TftPreviewFrame.CaptureMouse();
    }

    private void TftPreview_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingTft) return;
        var pos = e.GetPosition(TftPreviewFrame);
        double scale = 128.0 / Math.Max(1.0, TftPreviewFrame.ActualWidth);
        var cfg = App.Engine.Settings.XinmengKeyboard;
        cfg.TftOffsetX = _tftStartOffsetX + (pos.X - _tftDragStart.X) * scale;
        cfg.TftOffsetY = _tftStartOffsetY + (pos.Y - _tftDragStart.Y) * scale;
        UpdateTftPreview();
    }

    private void TftPreview_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingTft) return;
        _isDraggingTft = false;
        TftPreviewFrame.ReleaseMouseCapture();
        App.Engine.SaveSettings();
    }

    private void TftPreview_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_tftSourceBitmap == null) return;
        double next = Math.Clamp(TftZoomSlider.Value + (e.Delta > 0 ? 0.1 : -0.1), 0.5, 3.5);
        TftZoomSlider.Value = next;
        e.Handled = true;
    }

    private async void TftUpload_Click(object sender, RoutedEventArgs e)
    {
        var cfg = App.Engine.Settings.XinmengKeyboard;
        if (string.IsNullOrWhiteSpace(cfg.TftMediaPath) || !File.Exists(cfg.TftMediaPath))
        {
            TftUploadStatusText.Text = "⚠ Vui lòng chọn ảnh hoặc GIF trước khi nạp lên bàn phím.";
            return;
        }

        _tftUploadCts?.Cancel();
        _tftUploadCts = new CancellationTokenSource();
        BtnUploadTft.IsEnabled = false;
        BtnCancelTft.Visibility = Visibility.Visible;
        TftUploadProgress.Visibility = Visibility.Visible;
        TftUploadProgress.Value = 0;
        TftUploadStatusText.Text = "Đang chuyển đổi 128×128 RGB565 và nạp lên màn hình TFT...";

        try
        {
            var progress = new Progress<int>(pct =>
            {
                TftUploadProgress.Value = pct;
                TftUploadStatusText.Text = $"Đang nạp lên màn hình TFT M75 Pro... {pct}%";
            });

            var (ok, msg) = await App.Engine.XinmengKeyboard.UploadTftMediaAsync(
                cfg.TftMediaPath, cfg.TftZoom, cfg.TftOffsetX, cfg.TftOffsetY, cfg.TftDefaultDelayMs, progress, _tftUploadCts.Token);

            TftUploadStatusText.Text = ok ? $"✓ {msg}" : $"⚠ {msg}";
            KbStatusText.Text = TftUploadStatusText.Text;
        }
        catch (OperationCanceledException)
        {
            TftUploadStatusText.Text = "Đã hủy quá trình nạp ảnh TFT.";
        }
        catch (Exception ex)
        {
            TftUploadStatusText.Text = $"⚠ Lỗi nạp TFT: {ex.Message}";
        }
        finally
        {
            BtnUploadTft.IsEnabled = true;
            BtnCancelTft.Visibility = Visibility.Collapsed;
        }
    }

    private void TftCancelUpload_Click(object sender, RoutedEventArgs e) => _tftUploadCts?.Cancel();

    // ═══════════════════════════════════════════════════════════════════════════
    // 3. VISUAL 75% KEYBOARD LAYOUT BUILDER (PER-KEY RGB + KEY REMAP)
    // ═══════════════════════════════════════════════════════════════════════════

    private void BuildKeyboardCanvases()
    {
        PerKeyCanvas.Children.Clear();
        RemapCanvas.Children.Clear();
        _perKeyBorders.Clear();
        _remapKeyWidgets.Clear();

        // Normalize XML coordinates (left starts at 96, top at 36) to clean 0-based canvas
        const double ox = 84;
        const double oy = 24;

        // Add decorative TFT screen + knob rectangle on top-right of M75 Pro layout
        void AddTftAndKnobDecor(Canvas target)
        {
            var tftBox = new Border
            {
                Width = 66, Height = 30, CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(18, 24, 42)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(139, 92, 246)),
                BorderThickness = new Thickness(1.2),
                Child = new TextBlock
                {
                    Text = "TFT 128²", FontSize = 9, FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(196, 181, 253)),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Canvas.SetLeft(tftBox, 622 - ox);
            Canvas.SetTop(tftBox, 35 - oy);
            target.Children.Add(tftBox);
        }

        AddTftAndKnobDecor(PerKeyCanvas);
        AddTftAndKnobDecor(RemapCanvas);

        foreach (var k in XinmengM75Layout.Keys)
        {
            // Per-Key RGB Button
            var pkBorder = new Border
            {
                Width = k.Width + 6, Height = k.Height + 4,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(26, 31, 46)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(139, 92, 246)),
                BorderThickness = new Thickness(1.5),
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = k,
                Child = new TextBlock
                {
                    Text = k.Name, FontSize = k.Name.Length > 4 ? 8.5 : 10, FontWeight = FontWeights.SemiBold,
                    Foreground = System.Windows.Media.Brushes.White,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false
                }
            };
            pkBorder.MouseLeftButtonDown += (s, e) =>
            {
                _isPaintingDrag = true;
                PaintSingleKey(k);
            };
            pkBorder.MouseEnter += (s, e) =>
            {
                if (_isPaintingDrag && Mouse.LeftButton == MouseButtonState.Pressed)
                    PaintSingleKey(k);
            };
            pkBorder.MouseLeftButtonUp += (s, e) => _isPaintingDrag = false;

            Canvas.SetLeft(pkBorder, k.Left - ox);
            Canvas.SetTop(pkBorder, k.Top - oy);
            PerKeyCanvas.Children.Add(pkBorder);
            _perKeyBorders[k.LightIndex] = pkBorder;

            // Remap Key Button
            var rmLabel = new TextBlock
            {
                Text = k.Name, FontSize = k.Name.Length > 4 ? 8 : 9.5, FontWeight = FontWeights.SemiBold,
                Foreground = System.Windows.Media.Brushes.White,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            var rmBorder = new Border
            {
                Width = k.Width + 6, Height = k.Height + 4,
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(26, 31, 46)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(60, 70, 95)),
                BorderThickness = new Thickness(1.2),
                Cursor = System.Windows.Input.Cursors.Hand,
                Tag = k,
                Child = rmLabel
            };
            rmBorder.MouseLeftButtonDown += (s, e) => SelectRemapKey(k);

            Canvas.SetLeft(rmBorder, k.Left - ox);
            Canvas.SetTop(rmBorder, k.Top - oy);
            RemapCanvas.Children.Add(rmBorder);
            _remapKeyWidgets[k.KeyIndex] = (rmBorder, rmLabel);
        }
    }

    private void PaintSingleKey(XinmengKeyDef k)
    {
        App.Engine.Settings.XinmengKeyboard.PerKeyColors[k.LightIndex] = _activeBrushHex;
        ApplyVisualKeyColor(k.LightIndex, _activeBrushHex);
    }

    private void ApplyVisualKeyColor(int lightIndex, string hex)
    {
        if (!_perKeyBorders.TryGetValue(lightIndex, out var border)) return;
        var (r, g, b) = RgbZoneConfig.ParseHex(hex);
        bool isOff = r == 0 && g == 0 && b == 0;
        border.BorderBrush = isOff
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(55, 65, 81))
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        border.Background = isOff
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(17, 20, 30))
            : new SolidColorBrush(System.Windows.Media.Color.FromArgb(105, r, g, b));
    }

    private void RefreshPerKeyVisuals()
    {
        var cfg = App.Engine.Settings.XinmengKeyboard;
        foreach (var k in XinmengM75Layout.Keys)
        {
            string hex = cfg.PerKeyColors.TryGetValue(k.LightIndex, out var c) ? c : cfg.ColorHex;
            ApplyVisualKeyColor(k.LightIndex, hex);
        }
    }

    private void BrushSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button b && b.Tag is string hex)
        {
            _activeBrushHex = hex;
            BrushHexBox.Text = hex;
            var (r, g, bl) = RgbZoneConfig.ParseHex(hex);
            ActiveBrushPreview.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, bl));
        }
    }

    private void BrushHexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ActiveBrushPreview == null) return;
        string txt = BrushHexBox.Text.Trim();
        if (txt.Length == 7 && txt.StartsWith('#'))
        {
            _activeBrushHex = txt;
            var (r, g, bl) = RgbZoneConfig.ParseHex(txt);
            ActiveBrushPreview.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, bl));
        }
    }

    private void PerKeyFillAll_Click(object sender, RoutedEventArgs e)
    {
        var cfg = App.Engine.Settings.XinmengKeyboard;
        foreach (var k in XinmengM75Layout.Keys)
        {
            cfg.PerKeyColors[k.LightIndex] = _activeBrushHex;
            ApplyVisualKeyColor(k.LightIndex, _activeBrushHex);
        }
    }

    private void PerKeyClearAll_Click(object sender, RoutedEventArgs e)
    {
        var cfg = App.Engine.Settings.XinmengKeyboard;
        foreach (var k in XinmengM75Layout.Keys)
        {
            cfg.PerKeyColors[k.LightIndex] = "#000000";
            ApplyVisualKeyColor(k.LightIndex, "#000000");
        }
    }

    private void ApplyPerKey_Click(object sender, RoutedEventArgs e)
    {
        var cfg = App.Engine.Settings.XinmengKeyboard;
        cfg.LightMode = (int)XinmengLightMode.UserLight;
        App.Engine.SaveSettings();
        _ = Task.Run(() =>
        {
            bool ok = App.Engine.XinmengKeyboard.ApplyPerKeyLighting(cfg);
            Dispatcher.BeginInvoke(() =>
            {
                KbStatusText.Text = ok
                    ? $"✓ Đã nạp bản đồ LED từng phím (User Lighting) lên Xinmeng M75 Pro lúc {DateTime.Now:HH:mm:ss}!"
                    : "⚠ Không gửi được LED từng phím (kiểm tra kết nối hoặc bấm 1 phím để đánh thức).";
            });
        });
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 4. KEY REMAPPING & MACRO MANAGER
    // ═══════════════════════════════════════════════════════════════════════════

    private void Layer_Changed(object sender, RoutedEventArgs e)
    {
        if (RemapCanvas == null) return;
        _currentLayer = LayerFnBtn.IsChecked == true ? 1 : 0;
        RefreshRemapVisuals();
        if (_selectedRemapKey != null) SelectRemapKey(_selectedRemapKey);
    }

    private void RefreshRemapVisuals()
    {
        var cfg = App.Engine.Settings.XinmengKeyboard;
        var dict = _currentLayer == 1 ? cfg.FnLayerBindings : cfg.TopLayerBindings;

        foreach (var k in XinmengM75Layout.Keys)
        {
            if (!_remapKeyWidgets.TryGetValue(k.KeyIndex, out var w)) continue;
            bool isSelected = _selectedRemapKey?.KeyIndex == k.KeyIndex;
            bool isCustom = dict.TryGetValue(k.KeyIndex, out var b) && b.ActionType != XinmengKeyActionType.Default;

            w.Label.Text = isCustom && !string.IsNullOrWhiteSpace(b!.DisplayLabel) ? b.DisplayLabel : k.Name;
            if (isSelected)
            {
                w.Border.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(236, 72, 153));
                w.Border.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(130, 236, 72, 153));
            }
            else if (isCustom)
            {
                w.Border.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(139, 92, 246));
                w.Border.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(90, 139, 92, 246));
            }
            else
            {
                w.Border.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(60, 70, 95));
                w.Border.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(26, 31, 46));
            }
        }
    }

    private void SelectRemapKey(XinmengKeyDef k)
    {
        _selectedRemapKey = k;
        string layerName = _currentLayer == 1 ? "Fn Layer" : "Top Layer";
        SelectedKeyTitle.Text = $"Phím đang chọn: [{k.Name}] ({layerName})";
        RefreshRemapVisuals();

        var cfg = App.Engine.Settings.XinmengKeyboard;
        var dict = _currentLayer == 1 ? cfg.FnLayerBindings : cfg.TopLayerBindings;
        dict.TryGetValue(k.KeyIndex, out var b);

        _suppress = true;
        try
        {
            var act = b?.ActionType ?? XinmengKeyActionType.Default;
            SelectComboByTag(RemapActionTypeCombo, act.ToString());
            ModCtrl.IsChecked = b != null && (b.ModifierMask & 0x01) != 0;
            ModShift.IsChecked = b != null && (b.ModifierMask & 0x02) != 0;
            ModAlt.IsChecked = b != null && (b.ModifierMask & 0x04) != 0;
            ModWin.IsChecked = b != null && (b.ModifierMask & 0x08) != 0;
            if (b != null && b.TargetHidKey != 0)
            {
                for (int i = 0; i < RemapTargetKeyCombo.Items.Count; i++)
                {
                    if (RemapTargetKeyCombo.Items[i] is ComboBoxItem ci && ci.Tag is byte code && code == b.TargetHidKey)
                    { RemapTargetKeyCombo.SelectedIndex = i; break; }
                }
            }
            UpdateRemapSubPanels(act);
        }
        finally { _suppress = false; }
    }

    private void RemapActionType_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (RemapKeyComboPanel == null) return;
        if (RemapActionTypeCombo.SelectedItem is ComboBoxItem ci && Enum.TryParse<XinmengKeyActionType>(ci.Tag?.ToString(), out var act))
            UpdateRemapSubPanels(act);
    }

    private void UpdateRemapSubPanels(XinmengKeyActionType act)
    {
        RemapKeyComboPanel.Visibility = act == XinmengKeyActionType.KeyCombo ? Visibility.Visible : Visibility.Collapsed;
        RemapMediaPanel.Visibility = act == XinmengKeyActionType.Multimedia ? Visibility.Visible : Visibility.Collapsed;
        RemapMousePanel.Visibility = act == XinmengKeyActionType.Mouse ? Visibility.Visible : Visibility.Collapsed;
        RemapShortcutPanel.Visibility = act == XinmengKeyActionType.Shortcut ? Visibility.Visible : Visibility.Collapsed;
        RemapMacroPanel.Visibility = act == XinmengKeyActionType.Macro ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyKeyRemap_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedRemapKey == null)
        {
            KbStatusText.Text = "⚠ Hãy bấm chọn 1 phím trên sơ đồ bàn phím trước.";
            return;
        }
        if (RemapActionTypeCombo.SelectedItem is not ComboBoxItem actItem ||
            !Enum.TryParse<XinmengKeyActionType>(actItem.Tag?.ToString(), out var act))
            return;

        var binding = new XinmengKeyBinding
        {
            KeyIndex = _selectedRemapKey.KeyIndex,
            OriginalHidCode = _selectedRemapKey.HidCode,
            Layer = _currentLayer,
            ActionType = act
        };

        switch (act)
        {
            case XinmengKeyActionType.Default:
                binding.DisplayLabel = _selectedRemapKey.Name;
                break;
            case XinmengKeyActionType.Disable:
                binding.DisplayLabel = "OFF";
                break;
            case XinmengKeyActionType.KeyCombo:
                byte mod = 0;
                if (ModCtrl.IsChecked == true) mod |= 0x01;
                if (ModShift.IsChecked == true) mod |= 0x02;
                if (ModAlt.IsChecked == true) mod |= 0x04;
                if (ModWin.IsChecked == true) mod |= 0x08;
                binding.ModifierMask = mod;
                if (RemapTargetKeyCombo.SelectedItem is ComboBoxItem kci && kci.Tag is byte kc)
                {
                    binding.TargetHidKey = kc;
                    binding.DisplayLabel = (mod != 0 ? "+" : "") + kci.Content?.ToString();
                }
                break;
            case XinmengKeyActionType.Multimedia:
                if (RemapMediaCombo.SelectedItem is ComboBoxItem mci && int.TryParse(mci.Tag?.ToString(), out int mp))
                {
                    binding.Param1 = mp;
                    binding.DisplayLabel = mp switch { 1 => "⏯", 2 => "⏹", 3 => "⏮", 4 => "⏭", 5 => "🔊", 6 => "🔉", 7 => "🔇", _ => "Media" };
                }
                break;
            case XinmengKeyActionType.Mouse:
                if (RemapMouseCombo.SelectedItem is ComboBoxItem msi && int.TryParse(msi.Tag?.ToString(), out int msp))
                {
                    binding.Param1 = msp;
                    binding.DisplayLabel = $"M{msp}";
                }
                break;
            case XinmengKeyActionType.Shortcut:
                if (RemapShortcutCombo.SelectedItem is ComboBoxItem sci && int.TryParse(sci.Tag?.ToString(), out int sp))
                {
                    binding.Param1 = sp;
                    binding.DisplayLabel = sp switch { 1 => "Desk", 2 => "PC", 3 => "Lock", 4 => "Close", 5 => "AltTab", 6 => "Copy", 7 => "Paste", 8 => "Cut", _ => "SC" };
                }
                break;
            case XinmengKeyActionType.Macro:
                int idx = Math.Max(0, RemapMacroSelectCombo.SelectedIndex);
                binding.Param1 = idx;
                binding.Param2 = RemapMacroModeCombo.SelectedItem is ComboBoxItem mm && int.TryParse(mm.Tag?.ToString(), out int pm) ? pm : 1;
                binding.Param3 = 1;
                binding.DisplayLabel = $"M#{idx + 1}";
                break;
        }

        var cfg = App.Engine.Settings.XinmengKeyboard;
        var dict = _currentLayer == 1 ? cfg.FnLayerBindings : cfg.TopLayerBindings;
        if (act == XinmengKeyActionType.Default) dict.Remove(_selectedRemapKey.KeyIndex);
        else dict[_selectedRemapKey.KeyIndex] = binding;

        App.Engine.SaveSettings();
        RefreshRemapVisuals();

        _ = Task.Run(() =>
        {
            bool ok = App.Engine.XinmengKeyboard.ApplySingleKeyRemap(binding, cfg);
            Dispatcher.BeginInvoke(() =>
            {
                KbStatusText.Text = ok
                    ? $"✓ Đã gán phím [{_selectedRemapKey.Name}] → {binding.DisplayLabel} trực tiếp vào bộ nhớ phím!"
                    : "⚠ Không ghi được phím (kiểm tra kết nối hoặc bấm 1 phím để đánh thức).";
            });
        });
    }

    // Macro UI
    private void RefreshMacroList()
    {
        var macros = App.Engine.Settings.XinmengKeyboard.Macros;
        int prevSel = MacroListBox.SelectedIndex;
        MacroListBox.Items.Clear();
        RemapMacroSelectCombo.Items.Clear();
        for (int i = 0; i < macros.Count; i++)
        {
            string title = $"#{i + 1} {macros[i].Name} ({macros[i].Steps.Count} bước)";
            MacroListBox.Items.Add(title);
            RemapMacroSelectCombo.Items.Add(new ComboBoxItem { Content = macros[i].Name, Tag = i });
        }
        if (macros.Count > 0)
        {
            MacroListBox.SelectedIndex = Math.Clamp(prevSel < 0 ? 0 : prevSel, 0, macros.Count - 1);
            RemapMacroSelectCombo.SelectedIndex = 0;
        }
        RefreshMacroStepsList();
    }

    private void RefreshMacroStepsList()
    {
        MacroStepsListBox.Items.Clear();
        var macros = App.Engine.Settings.XinmengKeyboard.Macros;
        int idx = MacroListBox.SelectedIndex;
        if (idx < 0 || idx >= macros.Count) return;
        foreach (var s in macros[idx].Steps)
        {
            string icon = s.Kind switch
            {
                XinmengMacroStepKind.KeyDown => "↓ Key",
                XinmengMacroStepKind.KeyUp => "↑ Key",
                XinmengMacroStepKind.MouseDown => "↓ Mouse",
                XinmengMacroStepKind.MouseUp => "↑ Mouse",
                _ => "Step"
            };
            MacroStepsListBox.Items.Add($"{icon,-8} [{s.Label}]  ⏱ {s.DelayMs} ms");
        }
    }

    private void MacroList_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshMacroStepsList();

    private void MacroAdd_Click(object sender, RoutedEventArgs e)
    {
        var macros = App.Engine.Settings.XinmengKeyboard.Macros;
        macros.Add(new XinmengMacro { Name = $"Macro {macros.Count + 1}" });
        App.Engine.SaveSettings();
        RefreshMacroList();
        MacroListBox.SelectedIndex = macros.Count - 1;
    }

    private void MacroDelete_Click(object sender, RoutedEventArgs e)
    {
        var macros = App.Engine.Settings.XinmengKeyboard.Macros;
        int idx = MacroListBox.SelectedIndex;
        if (idx < 0 || idx >= macros.Count) return;
        macros.RemoveAt(idx);
        App.Engine.SaveSettings();
        RefreshMacroList();
    }

    private void MacroAddKeyTap_Click(object sender, RoutedEventArgs e)
    {
        var macros = App.Engine.Settings.XinmengKeyboard.Macros;
        if (macros.Count == 0) { MacroAdd_Click(sender, e); }
        int idx = Math.Max(0, MacroListBox.SelectedIndex);
        if (MacroKeyPicker.SelectedItem is not ComboBoxItem ci || ci.Tag is not byte code) return;
        int delay = int.TryParse(MacroDelayBox.Text, out int d) ? Math.Clamp(d, 10, 5000) : 30;
        string lbl = ci.Content?.ToString() ?? $"0x{code:X2}";
        macros[idx].Steps.Add(new XinmengMacroStep { Kind = XinmengMacroStepKind.KeyDown, Code = code, Label = lbl, DelayMs = delay });
        macros[idx].Steps.Add(new XinmengMacroStep { Kind = XinmengMacroStepKind.KeyUp, Code = code, Label = lbl, DelayMs = delay });
        App.Engine.SaveSettings();
        RefreshMacroList();
    }

    private void MacroAddLeftClick_Click(object sender, RoutedEventArgs e)
    {
        var macros = App.Engine.Settings.XinmengKeyboard.Macros;
        if (macros.Count == 0) { MacroAdd_Click(sender, e); }
        int idx = Math.Max(0, MacroListBox.SelectedIndex);
        int delay = int.TryParse(MacroDelayBox.Text, out int d) ? Math.Clamp(d, 10, 5000) : 30;
        macros[idx].Steps.Add(new XinmengMacroStep { Kind = XinmengMacroStepKind.MouseDown, Code = 1, Label = "LeftClick", DelayMs = delay });
        macros[idx].Steps.Add(new XinmengMacroStep { Kind = XinmengMacroStepKind.MouseUp, Code = 1, Label = "LeftClick", DelayMs = delay });
        App.Engine.SaveSettings();
        RefreshMacroList();
    }

    private void MacroRemoveStep_Click(object sender, RoutedEventArgs e)
    {
        var macros = App.Engine.Settings.XinmengKeyboard.Macros;
        int mIdx = MacroListBox.SelectedIndex;
        int sIdx = MacroStepsListBox.SelectedIndex;
        if (mIdx < 0 || mIdx >= macros.Count || sIdx < 0 || sIdx >= macros[mIdx].Steps.Count) return;
        macros[mIdx].Steps.RemoveAt(sIdx);
        App.Engine.SaveSettings();
        RefreshMacroList();
    }

    private void UploadMacros_Click(object sender, RoutedEventArgs e)
    {
        var macros = App.Engine.Settings.XinmengKeyboard.Macros;
        App.Engine.SaveSettings();
        _ = Task.Run(() =>
        {
            bool ok = App.Engine.XinmengKeyboard.UploadMacros(macros);
            Dispatcher.BeginInvoke(() =>
            {
                KbStatusText.Text = ok
                    ? $"✓ Đã nạp {macros.Count} Macro xuống bộ nhớ phần cứng Xinmeng M75 Pro!"
                    : "⚠ Không nạp được Macro (kiểm tra kết nối bàn phím).";
            });
        });
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // 5. SYSTEM SETTINGS & FACTORY RESET
    // ═══════════════════════════════════════════════════════════════════════════

    private void ApplySystemSettings_Click(object sender, RoutedEventArgs e)
    {
        var cfg = App.Engine.Settings.XinmengKeyboard;
        if (SleepTimeCombo.SelectedItem is ComboBoxItem si && int.TryParse(si.Tag?.ToString(), out int sl))
            cfg.SleepTime = sl;
        if (DebounceCombo.SelectedItem is ComboBoxItem di && int.TryParse(di.Tag?.ToString(), out int db))
            cfg.DebounceLevel = db;
        cfg.DisableWin = ChkDisableWin.IsChecked == true;
        cfg.DisableAltF4 = ChkDisableAltF4.IsChecked == true;
        cfg.DisableAltTab = ChkDisableAltTab.IsChecked == true;
        cfg.FnToggleMode = ChkFnToggle.IsChecked == true;
        App.Engine.SaveSettings();

        _ = Task.Run(() =>
        {
            bool ok = App.Engine.XinmengKeyboard.ApplySystemSettings(cfg);
            Dispatcher.BeginInvoke(() =>
            {
                KbStatusText.Text = ok
                    ? $"✓ Đã lưu cài đặt hệ thống phím (Sleep={cfg.SleepTime}, Debounce Lv.{cfg.DebounceLevel}) lúc {DateTime.Now:HH:mm:ss}!"
                    : "⚠ Không gửi được cài đặt hệ thống (bấm 1 phím bất kỳ để đánh thức bàn phím rồi thử lại).";
            });
        });
    }

    private void FactoryReset_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(
            "Khôi phục toàn bộ cài đặt, keymap và LED của Xinmeng M75 Pro về mặc định nhà sản xuất?",
            "Factory Reset — Xinmeng M75 Pro",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (res != MessageBoxResult.Yes) return;

        var cfg = App.Engine.Settings.XinmengKeyboard;
        cfg.TopLayerBindings.Clear();
        cfg.FnLayerBindings.Clear();
        cfg.PerKeyColors.Clear();
        cfg.DisableWin = false;
        cfg.DisableAltF4 = false;
        cfg.DisableAltTab = false;
        App.Engine.SaveSettings();
        LoadFromSettings();

        _ = Task.Run(() =>
        {
            bool ok = App.Engine.XinmengKeyboard.FactoryReset();
            Dispatcher.BeginInvoke(() =>
            {
                KbStatusText.Text = ok
                    ? "✓ Đã gửi lệnh khôi phục mặc định (Factory Reset) xuống bàn phím!"
                    : "⚠ Không gửi được lệnh Factory Reset (kiểm tra kết nối 2.4GHz).";
            });
        });
    }
}
