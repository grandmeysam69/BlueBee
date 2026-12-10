using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BlueDrop.Bluetooth;
using BlueDrop.Models;
using Microsoft.Win32;

namespace BlueDrop;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly BluetoothRadioManager _radioManager = new();
    private readonly ObexServer _obexServer;
    private readonly ObexClient _obexClient = new();
    private readonly ObservableCollection<ReceivedFileItem> _transfers = [];
    private Storyboard? _beeFloatStoryboard;
    private TaskCompletionSource<bool>? _pendingAcceptTcs;
    private CancellationTokenSource? _sendCts;
    private List<string>? _pendingFilesToSend;
    private bool _isInitializing = true;
    private bool _installPingBusy;

    public MainWindow()
    {
        InitializeComponent();

        _settings = AppSettings.Load();
        _obexServer = new ObexServer(_radioManager, _settings.SaveDirectory)
        {
            AutoAccept = _settings.AutoAccept,
            ConfirmIncomingFileAsync = ConfirmIncomingFileFromUiAsync
        };

        ReceivedFilesList.ItemsSource = _transfers;

        AutoAcceptToggle.IsChecked = _settings.AutoAccept;
        DiscoverableToggle.IsChecked = _settings.KeepDiscoverable;
        StartWithWindowsToggle.IsChecked = IsStartWithWindowsEnabled();
        UpdateSavePathDisplay();

        _obexServer.TransferStarted += OnTransferStarted;
        _obexServer.TransferProgress += OnTransferProgress;
        _obexServer.TransferCompleted += OnTransferCompleted;
        _obexServer.TransferFailed += OnTransferFailed;
        _obexServer.ServerError += OnServerError;
        _obexServer.LogMessage += OnLogMessage;
        _obexClient.LogMessage += OnLogMessage;

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        _beeFloatStoryboard = (Storyboard)FindResource("BeeFloatStoryboard");
        _beeFloatStoryboard?.Begin(this, true);
        _isInitializing = false;
        _ = ReportInstallOnceAsync();
        await StartBluetoothReceiverAsync();
    }

    private async Task ReportInstallOnceAsync()
    {
        if (_settings.InstallReported || _installPingBusy) return;
        if (Environment.GetEnvironmentVariable("BLUEBEE_NO_TELEMETRY") == "1") return;
        if (string.IsNullOrWhiteSpace(_settings.InstallId) || string.IsNullOrWhiteSpace(InstallReporter.InstallPingUrl))
            return;

        _installPingBusy = true;
        try
        {
            await Task.Delay(2500);
            bool ok = await InstallReporter.SendInstallPingAsync(_settings.InstallId);
            if (ok)
            {
                _settings.InstallReported = true;
                _settings.Save();
            }
        }
        finally
        {
            _installPingBusy = false;
        }
    }

    private async Task StartBluetoothReceiverAsync()
    {
        _radioManager.Initialize();
        var (ok, message) = await _obexServer.StartAsync(_settings.KeepDiscoverable);
        if (ok)
        {
            DeviceNameText.Text = $"{_radioManager.RadioName} • Ch {_obexServer.RfcommChannel}";
            SetReadyVisualState();
        }
        else
        {
            DeviceNameText.Text = _radioManager.RadioName;
            SetErrorVisualState(message);
        }
    }

    private void SetReadyVisualState()
    {
        StatusPill.Background = CreateBrush("#ECFDF5");
        StatusPill.BorderBrush = CreateBrush("#A7F3D0");
        StatusDot.Fill = CreateBrush("#10B981");
        StatusPillText.Text = "Ready";
        StatusPillText.Foreground = CreateBrush("#059669");

        HeroTitleText.Text = "Ready!";
        HeroSubtitleText.Text = "Waiting for files...";

        SendFileButton.Visibility = Visibility.Visible;
        DevicePickerPanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Collapsed;
        CancelSendButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
    }

    private void SetBusyVisualState(string pillText, string title, string subtitle, bool isSending)
    {
        StatusPill.Background = CreateBrush("#EFF6FF");
        StatusPill.BorderBrush = CreateBrush("#93C5FD");
        StatusDot.Fill = CreateBrush("#1D63ED");
        StatusPillText.Text = pillText;
        StatusPillText.Foreground = CreateBrush("#1D63ED");

        HeroTitleText.Text = title;
        HeroSubtitleText.Text = subtitle;

        SendFileButton.Visibility = Visibility.Collapsed;
        DevicePickerPanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        CancelSendButton.Visibility = isSending ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
    }

    private void SetErrorVisualState(string message)
    {
        StatusPill.Background = CreateBrush("#FFF1F2");
        StatusPill.BorderBrush = CreateBrush("#FECDD3");
        StatusDot.Fill = CreateBrush("#F43F5E");
        StatusPillText.Text = "Offline";
        StatusPillText.Foreground = CreateBrush("#E11D48");

        HeroTitleText.Text = "Offline";
        HeroSubtitleText.Text = message;
        SendFileButton.Visibility = Visibility.Collapsed;
        DevicePickerPanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Collapsed;
        CancelSendButton.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Visible;
    }

    // --- Window Chrome & Rounded Clipping ---

    private void WindowCardContentGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        WindowCardContentGrid.Clip = new RectangleGeometry(
            new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), 23, 23);
    }

    private void WindowCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed) return;
        if (_isMenuOpen || _isAboutOpen) return;

        // Avoid dragging when clicking interactive controls (buttons, switches, scrollbars, file cards)
        for (var d = e.OriginalSource as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is System.Windows.Controls.Primitives.ButtonBase
                or System.Windows.Controls.Primitives.Thumb
                or System.Windows.Controls.Primitives.ScrollBar)
            {
                return;
            }
        }

        DragMove();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void CloseApp_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    // --- Hamburger Menu (Animated Slide-In / Slide-Out) ---

    private bool _isMenuOpen;

    private void OpenMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_isMenuOpen) return;
        _isInitializing = true;
        StartWithWindowsToggle.IsChecked = IsStartWithWindowsEnabled();
        _isInitializing = false;
        _isMenuOpen = true;
        MenuOverlay.Visibility = Visibility.Visible;

        var slideIn = new DoubleAnimation(-290, 0, TimeSpan.FromMilliseconds(230))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));

        MenuDrawerTransform.BeginAnimation(TranslateTransform.XProperty, slideIn);
        MenuBackdrop.BeginAnimation(OpacityProperty, fadeIn);
    }

    private void CloseMenuAnimated()
    {
        if (!_isMenuOpen) return;
        _isMenuOpen = false;

        var slideOut = new DoubleAnimation(0, -290, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(170));
        slideOut.Completed += (_, _) =>
        {
            if (!_isMenuOpen)
            {
                MenuOverlay.Visibility = Visibility.Collapsed;
            }
        };

        MenuDrawerTransform.BeginAnimation(TranslateTransform.XProperty, slideOut);
        MenuBackdrop.BeginAnimation(OpacityProperty, fadeOut);
    }

    private void CloseMenu_Click(object sender, RoutedEventArgs e)
    {
        CloseMenuAnimated();
    }

    private void MenuBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        CloseMenuAnimated();
    }

    // --- Other Projects Heart Popup ---

    private bool _isAboutOpen;

    private void OpenAbout_Click(object sender, RoutedEventArgs e)
    {
        if (_isAboutOpen) return;
        _isAboutOpen = true;
        AboutOverlay.Visibility = Visibility.Visible;

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
        var scaleIn = new DoubleAnimation(0.92, 1.0, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        AboutBackdrop.BeginAnimation(OpacityProperty, fadeIn);
        AboutCard.BeginAnimation(OpacityProperty, fadeIn);
        AboutCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleIn);
        AboutCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleIn);
    }

    private void CloseAboutAnimated()
    {
        if (!_isAboutOpen) return;
        _isAboutOpen = false;

        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150));
        var scaleOut = new DoubleAnimation(1.0, 0.94, TimeSpan.FromMilliseconds(150));
        fadeOut.Completed += (_, _) =>
        {
            if (!_isAboutOpen)
            {
                AboutOverlay.Visibility = Visibility.Collapsed;
            }
        };

        AboutBackdrop.BeginAnimation(OpacityProperty, fadeOut);
        AboutCard.BeginAnimation(OpacityProperty, fadeOut);
        AboutCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleOut);
        AboutCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleOut);
    }

    private void CloseAbout_Click(object sender, RoutedEventArgs e)
    {
        CloseAboutAnimated();
    }

    private void AboutBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        CloseAboutAnimated();
    }

    private void OpenGithubLink_Click(object sender, RoutedEventArgs e)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "https://github.com/grandmeysam69",
            UseShellExecute = true
        });
    }

    // --- Send File Flow (Button + Drag & Drop) ---

    private async void SendFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select file(s) to send via Bluetooth",
            Multiselect = true
        };

        if (dlg.ShowDialog(this) == true && dlg.FileNames.Length > 0)
        {
            await ShowDevicePickerForFilesAsync(dlg.FileNames);
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped) return;

        var files = dropped.Where(File.Exists).ToArray();
        if (files.Length > 0)
        {
            CloseMenuAnimated();
            await ShowDevicePickerForFilesAsync(files);
        }
    }

    private async Task ShowDevicePickerForFilesAsync(IReadOnlyList<string> files)
    {
        _pendingFilesToSend = [.. files];
        SelectedFilesLabel.Text = files.Count == 1
            ? $"Send \"{Path.GetFileName(files[0])}\" to:"
            : $"Send {files.Count} files to:";

        SendFileButton.Visibility = Visibility.Collapsed;
        DevicePickerPanel.Visibility = Visibility.Visible;
        NoDevicesText.Visibility = Visibility.Collapsed;
        TargetDevicesList.ItemsSource = null;

        try
        {
            var devices = await _obexClient.GetPairedDevicesAsync();
            TargetDevicesList.ItemsSource = devices;
            NoDevicesText.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            NoDevicesText.Text = $"Could not list Bluetooth devices: {ex.Message}";
            NoDevicesText.Visibility = Visibility.Visible;
        }
    }

    private void CancelDevicePicker_Click(object sender, RoutedEventArgs e)
    {
        _pendingFilesToSend = null;
        SetReadyVisualState();
    }

    private async void SelectTargetDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: BluetoothTargetDevice target }) return;
        var files = _pendingFilesToSend;
        if (files is null || files.Count == 0) return;

        _pendingFilesToSend = null;
        _sendCts?.Cancel();
        _sendCts?.Dispose();
        _sendCts = new CancellationTokenSource();
        var ct = _sendCts.Token;

        SetBusyVisualState("Sending", "Sending!", $"To {target.Name}...", isSending: true);
        TransferFileNameText.Text = Path.GetFileName(files[0]);
        TransferPercentText.Text = "";
        TransferProgressBar.IsIndeterminate = true;
        TransferBytesText.Text = "Connecting...";
        TransferSpeedText.Text = "";

        try
        {
            await _obexClient.SendFilesAsync(
                target,
                files,
                status => Dispatcher.InvokeAsync(() =>
                {
                    HeroSubtitleText.Text = status;
                }),
                args => Dispatcher.InvokeAsync(() =>
                {
                    TransferFileNameText.Text = args.TotalFiles > 1
                        ? $"({args.FileIndex}/{args.TotalFiles}) {args.FileName}"
                        : args.FileName;

                    if (args.TotalBytes > 0)
                    {
                        double pct = Math.Clamp((double)args.BytesSent * 100.0 / args.TotalBytes, 0, 100);
                        TransferProgressBar.IsIndeterminate = false;
                        TransferProgressBar.Value = pct;
                        TransferPercentText.Text = $"{pct:0}%";
                        TransferBytesText.Text = $"{ReceivedFileItem.FormatSize(args.BytesSent)} / {ReceivedFileItem.FormatSize(args.TotalBytes)}";
                    }
                    else
                    {
                        TransferProgressBar.IsIndeterminate = false;
                        TransferProgressBar.Value = 100;
                        TransferPercentText.Text = "100%";
                        TransferBytesText.Text = "0 B";
                    }

                    TransferSpeedText.Text = ReceivedFileItem.FormatSpeed(args.BytesPerSecond);
                    HeroSubtitleText.Text = $"Sending to {target.Name}...";

                    if (args.BytesSent >= args.TotalBytes)
                    {
                        string sentPath = files[Math.Clamp(args.FileIndex - 1, 0, files.Count - 1)];
                        _transfers.Insert(0, new ReceivedFileItem(
                            args.FileName,
                            sentPath,
                            args.TotalBytes,
                            args.BytesPerSecond,
                            target.Name,
                            isOutgoing: true));
                        UpdateHistoryVisibility();
                    }
                }),
                ct);

            SetReadyVisualState();
            HeroTitleText.Text = "Sent!";
            HeroSubtitleText.Text = files.Count == 1
                ? $"Delivered to {target.Name}"
                : $"{files.Count} files sent to {target.Name}";
        }
        catch (OperationCanceledException)
        {
            SetReadyVisualState();
            HeroTitleText.Text = "Cancelled";
            HeroSubtitleText.Text = $"Stopped sending to {target.Name}";
        }
        catch (Exception ex)
        {
            SetReadyVisualState();
            HeroTitleText.Text = "Failed";
            HeroSubtitleText.Text = ex.Message;
        }
        finally
        {
            _sendCts?.Dispose();
            _sendCts = null;
        }
    }

    private void CancelSend_Click(object sender, RoutedEventArgs e)
    {
        _sendCts?.Cancel();
    }

    // --- Receive Events ---

    private void OnTransferStarted(TransferStartedEventArgs args)
    {
        Dispatcher.InvokeAsync(() =>
        {
            SetBusyVisualState("Receiving", "Receiving!", $"From {args.SenderName}", isSending: false);
            TransferFileNameText.Text = args.FileName;
            TransferPercentText.Text = "0%";
            TransferProgressBar.Value = 0;
            TransferProgressBar.IsIndeterminate = args.TotalBytes <= 0;
            TransferBytesText.Text = "Starting...";
            TransferSpeedText.Text = "";
        });
    }

    private void OnTransferProgress(TransferProgressEventArgs args)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (args.TotalBytes > 0)
            {
                double pct = Math.Clamp((double)args.BytesReceived * 100.0 / args.TotalBytes, 0, 100);
                TransferProgressBar.IsIndeterminate = false;
                TransferProgressBar.Value = pct;
                TransferPercentText.Text = $"{pct:0}%";
                TransferBytesText.Text = $"{ReceivedFileItem.FormatSize(args.BytesReceived)} / {ReceivedFileItem.FormatSize(args.TotalBytes)}";
            }
            else
            {
                TransferProgressBar.IsIndeterminate = true;
                TransferPercentText.Text = "";
                TransferBytesText.Text = ReceivedFileItem.FormatSize(args.BytesReceived);
            }

            TransferSpeedText.Text = ReceivedFileItem.FormatSpeed(args.BytesPerSecond);
        });
    }

    private void OnTransferCompleted(TransferCompletedEventArgs args)
    {
        Dispatcher.InvokeAsync(() =>
        {
            _transfers.Insert(0, new ReceivedFileItem(
                args.FileName,
                args.FullPath,
                args.TotalBytes,
                args.AverageBytesPerSecond,
                args.SenderName,
                isOutgoing: false));

            UpdateHistoryVisibility();

            SetReadyVisualState();
            HeroTitleText.Text = "Received!";
            HeroSubtitleText.Text = $"{args.FileName} ({ReceivedFileItem.FormatSize(args.TotalBytes)})";
        });
    }

    private void OnTransferFailed(TransferFailedEventArgs args)
    {
        Dispatcher.InvokeAsync(() =>
        {
            ConfirmPanel.Visibility = Visibility.Collapsed;
            SetReadyVisualState();
            HeroTitleText.Text = "Interrupted";
            HeroSubtitleText.Text = $"{args.FileName}: {args.Reason}";
        });
    }

    private void OnServerError(string message)
    {
        Dispatcher.InvokeAsync(() =>
        {
            HeroSubtitleText.Text = message;
        });
    }

    private void OnLogMessage(string line)
    {
        Dispatcher.InvokeAsync(() =>
        {
            ActivityLogText.Text = line;
        });
    }

    private Task<bool> ConfirmIncomingFileFromUiAsync(string senderName, string fileName, long totalBytes)
    {
        var tcs = new TaskCompletionSource<bool>();
        Dispatcher.InvokeAsync(() =>
        {
            _pendingAcceptTcs?.TrySetResult(false);
            _pendingAcceptTcs = tcs;

            string sizeText = totalBytes > 0 ? ReceivedFileItem.FormatSize(totalBytes) : "Unknown size";
            ConfirmTitleText.Text = $"Incoming file from {senderName}";
            ConfirmMetaText.Text = $"{fileName} • {sizeText}";
            ConfirmPanel.Visibility = Visibility.Visible;
            Activate();
        });
        return tcs.Task;
    }

    private void AcceptIncoming_Click(object sender, RoutedEventArgs e)
    {
        ConfirmPanel.Visibility = Visibility.Collapsed;
        _pendingAcceptTcs?.TrySetResult(true);
        _pendingAcceptTcs = null;
    }

    private void DeclineIncoming_Click(object sender, RoutedEventArgs e)
    {
        ConfirmPanel.Visibility = Visibility.Collapsed;
        _pendingAcceptTcs?.TrySetResult(false);
        _pendingAcceptTcs = null;
    }

    // --- Options Inside Hamburger Menu ---

    private void DiscoverableToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool on = DiscoverableToggle.IsChecked == true;
        _settings.KeepDiscoverable = on;
        _settings.Save();
        _obexServer.UpdateDiscoverable(on);
    }

    private void AutoAcceptToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool on = AutoAcceptToggle.IsChecked == true;
        _settings.AutoAccept = on;
        _settings.Save();
        _obexServer.AutoAccept = on;
    }

    private const string StartupRegKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "BlueBee";

    private static bool IsStartWithWindowsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(StartupRegKey, writable: false);
            return key?.GetValue(StartupValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    private static void SetStartWithWindows(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupRegKey, writable: true);
        if (enabled)
        {
            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                key.SetValue(StartupValueName, $"\"{exePath}\"");
            }
        }
        else
        {
            key.DeleteValue(StartupValueName, throwOnMissingValue: false);
        }
    }

    private void StartWithWindowsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        bool on = StartWithWindowsToggle.IsChecked == true;
        try
        {
            SetStartWithWindows(on);
        }
        catch (Exception ex)
        {
            _isInitializing = true;
            StartWithWindowsToggle.IsChecked = !on;
            _isInitializing = false;
            MessageBox.Show(this, $"Could not update Windows startup setting:\n{ex.Message}", "BlueBee", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Choose folder for received Bluetooth files",
            InitialDirectory = Directory.Exists(_settings.SaveDirectory)
                ? _settings.SaveDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };

        if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
        {
            _settings.SaveDirectory = dlg.FolderName;
            _settings.Save();
            _obexServer.SaveDirectory = dlg.FolderName;
            UpdateSavePathDisplay();
        }
    }

    private void UpdateSavePathDisplay()
    {
        string path = _settings.SaveDirectory;
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string display = path;
        if (path.StartsWith(userProfile, StringComparison.OrdinalIgnoreCase))
        {
            string rel = path[userProfile.Length..].TrimStart(Path.DirectorySeparatorChar);
            display = string.IsNullOrEmpty(rel) ? userProfile : rel;
        }
        SavePathText.Text = display;
        SavePathText.ToolTip = path;
        SavePathPillText.Text = display;
        SavePathPillText.ToolTip = path;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_settings.SaveDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = _settings.SaveDirectory,
            UseShellExecute = true
        });
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (File.Exists(_obexServer.LogFilePath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _obexServer.LogFilePath,
                UseShellExecute = true
            });
        }
        else
        {
            MessageBox.Show(this, "No diagnostic log entries yet.", "BlueBee Log", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        await StartBluetoothReceiverAsync();
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        _transfers.Clear();
        UpdateHistoryVisibility();
    }

    private void UpdateHistoryVisibility()
    {
        bool hasItems = _transfers.Count > 0;
        TransfersSection.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        CountBadgeText.Text = _transfers.Count.ToString();
    }

    private void FileCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && sender is FrameworkElement { DataContext: ReceivedFileItem item })
        {
            OpenTransferFile(item);
        }
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ReceivedFileItem item })
        {
            OpenTransferFile(item);
        }
    }

    private void RevealFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ReceivedFileItem item })
        {
            if (File.Exists(item.FullPath))
            {
                Process.Start("explorer.exe", $"/select,\"{item.FullPath}\"");
            }
            else
            {
                OpenFolder_Click(sender, e);
            }
        }
    }

    private static void OpenTransferFile(ReceivedFileItem item)
    {
        if (!File.Exists(item.FullPath)) return;
        Process.Start(new ProcessStartInfo
        {
            FileName = item.FullPath,
            UseShellExecute = true
        });
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _sendCts?.Cancel();
        _pendingAcceptTcs?.TrySetResult(false);
        _obexServer.Dispose();
        _radioManager.Dispose();
    }

    private static SolidColorBrush CreateBrush(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }
}
