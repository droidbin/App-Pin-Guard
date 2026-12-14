using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WindowsAppProtector.Localization;
using WindowsAppProtector.Services;

namespace WindowsAppProtector.ViewModels;

public sealed record ActivityEventViewModel(
    string TimestampText,
    string EventBadge,
    string AppNameText,
    string DetailText,
    bool HasDetail,
    string EventType,
    string Tone,
    DateTime? LocalTime)
{
    public bool IsSuccess => Tone == ActivityFormatter.ToneSuccess;

    public bool IsLock => Tone == ActivityFormatter.ToneLock;

    public bool IsWarning => Tone == ActivityFormatter.ToneWarning;

    public bool IsDanger => Tone == ActivityFormatter.ToneDanger;

    public bool IsNeutral => Tone == ActivityFormatter.ToneNeutral;
}

// One day of the activity timeline: 오늘 / 어제 / "12월 9일 (수)".
public sealed record ActivityDayGroupViewModel(string Header, IReadOnlyList<ActivityEventViewModel> Items)
{
    public string CountText => Loc.T($"{Items.Count}건", Items.Count == 1 ? "1 item" : $"{Items.Count} items");
}

// A choice in the activity type or app filter; Value null means "all".
public sealed record ActivityFilterOption(string Label, string? Value)
{
    public override string ToString() => Label;
}

public sealed record IdleLockOption(string Label, int Minutes)
{
    public override string ToString() => Label;
}

public sealed class SettingsViewModel : ObservableObject, IDisposable
{
    private static readonly int[] DefaultIdleLockPresets = [0, 5, 10, 15, 30];

    private readonly MainViewModel _mainViewModel;
    private readonly GitHubUpdateService _updateService;
    private readonly Func<Task<bool>> _changePinAsync;
    private readonly Action _reregisterHotkeys;
    private readonly Func<GitHubReleaseInfo, Task> _installUpdateAsync;
    private readonly string _currentVersionText;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private ActivityFilterOption _selectedActivityTypeFilter;
    private ActivityFilterOption _selectedActivityAppFilter;
    private string _activitySummaryText = string.Empty;
    private bool _isRebuildingActivityFilters;

    private bool _isSynchronizing;
    private bool _disposed;

    private IdleLockOption _selectedIdleLockOption;
    private bool _enableLaunchGate;
    private bool _startWithWindows;
    private bool _closeToBackground;
    private bool _randomizePinPad;
    private bool _isStableChannel = true;

    private string _pinMessage = string.Empty;
    private bool _isPinError;
    private string _idleLockError = string.Empty;
    private string _launchGateError = string.Empty;
    private string _startWithWindowsError = string.Empty;
    private string _closeToBackgroundError = string.Empty;
    private string _updateChannelError = string.Empty;
    private string _randomizePinPadError = string.Empty;

    private bool _isCheckingForUpdates;
    private bool _isInstallingUpdate;
    private bool _isLicenseExpanded;
    private string _updateStatusMessage = string.Empty;
    private bool _isUpdateStatusError;
    private GitHubReleaseInfo? _availableRelease;

    public SettingsViewModel(
        MainViewModel mainViewModel,
        GitHubUpdateService updateService,
        string currentVersionText,
        Func<Task<bool>> changePinAsync,
        Action reregisterHotkeys,
        Func<GitHubReleaseInfo, Task> installUpdateAsync)
    {
        _mainViewModel = mainViewModel;
        _updateService = updateService;
        _currentVersionText = currentVersionText;
        _changePinAsync = changePinAsync;
        _reregisterHotkeys = reregisterHotkeys;
        _installUpdateAsync = installUpdateAsync;

        IdleLockOptions = new ObservableCollection<IdleLockOption>(
            DefaultIdleLockPresets.Select(CreateIdleLockOption));
        _selectedIdleLockOption = IdleLockOptions[2]; // 10분

        var allTypes = CreateAllActivityTypesOption();
        ActivityTypeFilters = new ObservableCollection<ActivityFilterOption>(
            new[] { allTypes }.Concat(ActivityFormatter.KnownEventTypes
                .Select(type => new ActivityFilterOption(ActivityFormatter.Label(type), type))));
        _selectedActivityTypeFilter = allTypes;
        var allApps = CreateAllActivityAppsOption();
        _selectedActivityAppFilter = allApps;
        ActivityAppFilters = new ObservableCollection<ActivityFilterOption> { allApps };

        _mainViewModel.PropertyChanged += OnMainViewModelPropertyChanged;
        SyncFromMainViewModel();
        RebuildActivityView();
    }

    public ObservableCollection<IdleLockOption> IdleLockOptions { get; }

    // 0 = Korean, 1 = English (the order of the ComboBox items).
    public int LanguageIndex
    {
        get => Loc.IsKorean ? 0 : 1;
        set
        {
            if (value < 0 || _isSynchronizing || value == LanguageIndex) return;
            _ = _mainViewModel.SetLanguageAsync(value == 0 ? Loc.Korean : Loc.English);
        }
    }

    public void RefreshLocalizedText()
    {
        var minutes = _selectedIdleLockOption.Minutes;
        var selectedType = _selectedActivityTypeFilter.Value;
        _isSynchronizing = true;
        _isRebuildingActivityFilters = true;
        try
        {
            IdleLockOptions.Clear();
            foreach (var preset in DefaultIdleLockPresets) IdleLockOptions.Add(CreateIdleLockOption(preset));
            _selectedIdleLockOption = FindOrAddIdleLockOption(minutes);

            ActivityTypeFilters.Clear();
            var allTypes = CreateAllActivityTypesOption();
            ActivityTypeFilters.Add(allTypes);
            foreach (var type in ActivityFormatter.KnownEventTypes)
            {
                ActivityTypeFilters.Add(new ActivityFilterOption(ActivityFormatter.Label(type), type));
            }

            _selectedActivityTypeFilter = ActivityTypeFilters.FirstOrDefault(option => option.Value == selectedType) ?? allTypes;
            PinMessage = string.Empty;
            UpdateStatusMessage = string.Empty;
        }
        finally
        {
            _isRebuildingActivityFilters = false;
            _isSynchronizing = false;
        }

        RebuildActivityView();
        OnPropertyChanged(string.Empty);
    }

    public ObservableCollection<HotkeySettingViewModel> Hotkeys => _mainViewModel.Hotkeys;

    public string CurrentVersionDisplay => Loc.T(
        $"현재 버전 v{_currentVersionText} · 제작: {ProductBrand.Studio}",
        $"Version v{_currentVersionText} · by {ProductBrand.Studio}");

    public string DeveloperDisplay => Loc.T(
        $"제작: {ProductBrand.Studio} (Developed by {ProductBrand.Studio})",
        $"Developed by {ProductBrand.Studio}");

    public bool IsLicenseExpanded
    {
        get => _isLicenseExpanded;
        private set
        {
            if (SetProperty(ref _isLicenseExpanded, value))
            {
                OnPropertyChanged(nameof(LicenseToggleButtonText));
            }
        }
    }

    public string LicenseToggleButtonText => IsLicenseExpanded
        ? Loc.T("접기", "Hide")
        : Loc.T("전문 보기", "Show full text");

    public string MitLicenseText =>
        "MIT License\n\n" +
        "Copyright (c) 2026 LEE HYEONGBIN (Blofinder Studio)\n\n" +
        "Permission is hereby granted, free of charge, to any person obtaining a copy " +
        "of this software and associated documentation files (the \"Software\"), to deal " +
        "in the Software without restriction, including without limitation the rights " +
        "to use, copy, modify, merge, publish, distribute, sublicense, and/or sell " +
        "copies of the Software, and to permit persons to whom the Software is " +
        "furnished to do so, subject to the following conditions:\n\n" +
        "The above copyright notice and this permission notice shall be included in all " +
        "copies or substantial portions of the Software.\n\n" +
        "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR " +
        "IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, " +
        "FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE " +
        "AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER " +
        "LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, " +
        "OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE " +
        "SOFTWARE.\n\n" +
        Loc.T(
            "추가 안내: 개인정보 처리방침(PRIVACY.md) 및 서드파티 고지(THIRD-PARTY-NOTICES.md)는 설치 폴더에서 확인할 수 있습니다.",
            "The privacy policy (PRIVACY.md) and third-party notices (THIRD-PARTY-NOTICES.md) are in the installation folder.");

    public void ToggleLicenseExpanded()
    {
        IsLicenseExpanded = !IsLicenseExpanded;
    }

    // "보호 상태" card: what the service reports in status.json.
    public string ProtectionServiceText => _mainViewModel.ProtectionServiceText;

    public string ProtectionRevisionText => _mainViewModel.ProtectionRevisionText;

    public string ProtectionAgentText => _mainViewModel.ProtectionAgentText;

    public string ProtectionTamperText => _mainViewModel.ProtectionTamperText;

    public ObservableCollection<ActivityEventViewModel> RecentActivities => _mainViewModel.RecentActivities;

    public bool HasRecentActivities => _mainViewModel.HasRecentActivities;

    public bool HasNoRecentActivities => _mainViewModel.HasNoRecentActivities;

    // ---- 최근 활동 기록: summary, filters and the day timeline ----

    private static ActivityFilterOption CreateAllActivityTypesOption() => new(Loc.T("모든 유형", "All types"), null);
    private static ActivityFilterOption CreateAllActivityAppsOption() => new(Loc.T("모든 앱", "All apps"), null);

    public ObservableCollection<ActivityFilterOption> ActivityTypeFilters { get; }

    public ObservableCollection<ActivityFilterOption> ActivityAppFilters { get; }

    public ObservableCollection<ActivityDayGroupViewModel> ActivityGroups { get; } = new();

    public ActivityFilterOption SelectedActivityTypeFilter
    {
        get => _selectedActivityTypeFilter;
        set
        {
            // A ComboBox whose list is being rebuilt sends null; keep the choice.
            if (value is null || _isRebuildingActivityFilters) return;
            if (SetProperty(ref _selectedActivityTypeFilter, value)) RebuildActivityView();
        }
    }

    public ActivityFilterOption SelectedActivityAppFilter
    {
        get => _selectedActivityAppFilter;
        set
        {
            if (value is null || _isRebuildingActivityFilters) return;
            if (SetProperty(ref _selectedActivityAppFilter, value)) RebuildActivityView();
        }
    }

    public string ActivitySummaryText
    {
        get => _activitySummaryText;
        private set => SetProperty(ref _activitySummaryText, value);
    }

    public bool HasFilteredActivities => ActivityGroups.Count > 0;

    // There are records, but none match the filters.
    public bool HasNoFilterMatch => HasRecentActivities && ActivityGroups.Count == 0;

    public bool IsActivityFiltered => _selectedActivityTypeFilter.Value is not null || _selectedActivityAppFilter.Value is not null;

    public void ClearActivityFilters()
    {
        _selectedActivityTypeFilter = ActivityTypeFilters[0];
        _selectedActivityAppFilter = ActivityAppFilters[0];
        OnPropertyChanged(nameof(SelectedActivityTypeFilter));
        OnPropertyChanged(nameof(SelectedActivityAppFilter));
        RebuildActivityView();
    }

    private void RebuildActivityView()
    {
        var all = _mainViewModel.RecentActivities.ToList();

        // App choices follow the records; keep the chosen app while it is still there.
        _isRebuildingActivityFilters = true;
        try
        {
            var apps = all.Select(item => item.AppNameText).Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
            ActivityAppFilters.Clear();
            var allApps = CreateAllActivityAppsOption();
            ActivityAppFilters.Add(allApps);
            foreach (var name in apps) ActivityAppFilters.Add(new ActivityFilterOption(name, name));
            var keep = ActivityAppFilters.FirstOrDefault(option => option.Value is not null &&
                string.Equals(option.Value, _selectedActivityAppFilter.Value, StringComparison.CurrentCultureIgnoreCase));
            _selectedActivityAppFilter = keep ?? allApps;
            var keepType = ActivityTypeFilters.FirstOrDefault(option => option.Value == _selectedActivityTypeFilter.Value);
            _selectedActivityTypeFilter = keepType ?? ActivityTypeFilters[0];
        }
        finally
        {
            _isRebuildingActivityFilters = false;
        }

        OnPropertyChanged(nameof(SelectedActivityAppFilter));
        OnPropertyChanged(nameof(SelectedActivityTypeFilter));

        string? type = _selectedActivityTypeFilter.Value;
        string? app = _selectedActivityAppFilter.Value;
        var filtered = all.Where(item =>
                (type is null || item.EventType == type) &&
                (app is null || string.Equals(item.AppNameText, app, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();

        var today = DateTime.Now;
        ActivityGroups.Clear();
        foreach (var day in filtered.Where(item => item.LocalTime is not null)
                     .GroupBy(item => item.LocalTime!.Value.Date)
                     .OrderByDescending(group => group.Key))
        {
            ActivityGroups.Add(new ActivityDayGroupViewModel(
                ActivityFormatter.DayLabel(day.Key, today),
                day.OrderByDescending(item => item.LocalTime).ToList()));
        }

        var undated = filtered.Where(item => item.LocalTime is null).ToList();
        if (undated.Count > 0) ActivityGroups.Add(new ActivityDayGroupViewModel(Loc.T("날짜 미상", "Unknown date"), undated));

        string summary = ActivityFormatter.Summary(filtered.Select(item => (string?)item.EventType));
        ActivitySummaryText = filtered.Count == all.Count || all.Count == 0
            ? summary
            : Loc.T($"{summary} · 전체 {all.Count}건 중", $"{summary} · of {all.Count} total");

        OnPropertyChanged(nameof(HasFilteredActivities));
        OnPropertyChanged(nameof(HasNoFilterMatch));
        OnPropertyChanged(nameof(IsActivityFiltered));
    }

    public string PinMessage
    {
        get => _pinMessage;
        private set
        {
            if (SetProperty(ref _pinMessage, value))
            {
                OnPropertyChanged(nameof(HasPinMessage));
            }
        }
    }

    public bool HasPinMessage => !string.IsNullOrEmpty(_pinMessage);

    public bool IsPinError
    {
        get => _isPinError;
        private set => SetProperty(ref _isPinError, value);
    }

    public IdleLockOption SelectedIdleLockOption
    {
        get => _selectedIdleLockOption;
        set
        {
            if (value is null || Equals(_selectedIdleLockOption, value))
            {
                return;
            }

            SetProperty(ref _selectedIdleLockOption, value);
            if (!_isSynchronizing)
            {
                _ = ApplyIdleLockMinutesAsync(value.Minutes);
            }
        }
    }

    public string IdleLockError
    {
        get => _idleLockError;
        private set => SetProperty(ref _idleLockError, value);
    }

    public bool EnableLaunchGate
    {
        get => _enableLaunchGate;
        set
        {
            if (SetProperty(ref _enableLaunchGate, value) && !_isSynchronizing)
            {
                _ = ApplyLaunchGateAsync(value);
            }
        }
    }

    public string LaunchGateError
    {
        get => _launchGateError;
        private set => SetProperty(ref _launchGateError, value);
    }

    public bool RandomizePinPad
    {
        get => _randomizePinPad;
        set
        {
            if (SetProperty(ref _randomizePinPad, value) && !_isSynchronizing)
            {
                _ = ApplyRandomizePinPadAsync(value);
            }
        }
    }

    public string RandomizePinPadError
    {
        get => _randomizePinPadError;
        private set => SetProperty(ref _randomizePinPadError, value);
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (SetProperty(ref _startWithWindows, value) && !_isSynchronizing)
            {
                _ = ApplyStartWithWindowsAsync(value);
            }
        }
    }

    public string StartWithWindowsError
    {
        get => _startWithWindowsError;
        private set => SetProperty(ref _startWithWindowsError, value);
    }

    public bool CloseToBackground
    {
        get => _closeToBackground;
        set
        {
            if (SetProperty(ref _closeToBackground, value) && !_isSynchronizing)
            {
                _ = ApplyCloseToBackgroundAsync(value);
            }
        }
    }

    public string CloseToBackgroundError
    {
        get => _closeToBackgroundError;
        private set => SetProperty(ref _closeToBackgroundError, value);
    }

    public bool IsStableChannel
    {
        get => _isStableChannel;
        set
        {
            if (SetProperty(ref _isStableChannel, value))
            {
                OnPropertyChanged(nameof(IsBetaChannel));
                if (!_isSynchronizing && value)
                {
                    _ = ApplyUpdateChannelAsync(GitHubUpdateService.StableChannel);
                }
            }
        }
    }

    public bool IsBetaChannel
    {
        get => !_isStableChannel;
        set
        {
            if (_isStableChannel == value)
            {
                if (SetProperty(ref _isStableChannel, !value, nameof(IsStableChannel)))
                {
                    OnPropertyChanged(nameof(IsBetaChannel));
                    if (!_isSynchronizing && value)
                    {
                        _ = ApplyUpdateChannelAsync(GitHubUpdateService.BetaChannel);
                    }
                }
            }
        }
    }

    public string UpdateChannelError
    {
        get => _updateChannelError;
        private set => SetProperty(ref _updateChannelError, value);
    }

    public string HotkeySummaryMessage => _mainViewModel.HotkeyValidationMessage;

    public bool HasHotkeyConflict => !_mainViewModel.CanSaveHotkeys;

    public bool IsCheckingForUpdates
    {
        get => _isCheckingForUpdates;
        private set
        {
            if (SetProperty(ref _isCheckingForUpdates, value))
            {
                OnPropertyChanged(nameof(CanCheckForUpdates));
                OnPropertyChanged(nameof(CheckUpdateButtonText));
            }
        }
    }

    public bool CanCheckForUpdates => !_isCheckingForUpdates && !_isInstallingUpdate;

    public string CheckUpdateButtonText => _isCheckingForUpdates
        ? Loc.T("확인 중...", "Checking...")
        : Loc.T("업데이트 확인", "Check for updates");

    public bool IsInstallingUpdate
    {
        get => _isInstallingUpdate;
        private set
        {
            if (SetProperty(ref _isInstallingUpdate, value))
            {
                OnPropertyChanged(nameof(CanCheckForUpdates));
                OnPropertyChanged(nameof(CanInstallUpdate));
                OnPropertyChanged(nameof(InstallUpdateButtonText));
            }
        }
    }

    public bool CanInstallUpdate => !_isInstallingUpdate && _availableRelease is not null;

    public string InstallUpdateButtonText => _isInstallingUpdate
        ? Loc.T("다운로드 중...", "Downloading...")
        : Loc.T("지금 설치", "Install now");

    public string UpdateStatusMessage
    {
        get => _updateStatusMessage;
        private set
        {
            if (SetProperty(ref _updateStatusMessage, value))
            {
                OnPropertyChanged(nameof(HasUpdateStatus));
            }
        }
    }

    public bool HasUpdateStatus => !string.IsNullOrEmpty(_updateStatusMessage);

    public bool IsUpdateStatusError
    {
        get => _isUpdateStatusError;
        private set => SetProperty(ref _isUpdateStatusError, value);
    }

    public GitHubReleaseInfo? AvailableRelease
    {
        get => _availableRelease;
        private set
        {
            if (SetProperty(ref _availableRelease, value))
            {
                OnPropertyChanged(nameof(HasAvailableUpdate));
                OnPropertyChanged(nameof(CanInstallUpdate));
            }
        }
    }

    public bool HasAvailableUpdate => _availableRelease is not null;

    public void SyncFromMainViewModel()
    {
        _isSynchronizing = true;
        try
        {
            var idleOption = FindOrAddIdleLockOption(_mainViewModel.IdleLockMinutes);
            SetProperty(ref _selectedIdleLockOption, idleOption, nameof(SelectedIdleLockOption));
            SetProperty(ref _enableLaunchGate, _mainViewModel.EnableLaunchGate, nameof(EnableLaunchGate));
            SetProperty(ref _startWithWindows, _mainViewModel.StartWithWindows, nameof(StartWithWindows));
            SetProperty(ref _closeToBackground, _mainViewModel.CloseToBackground, nameof(CloseToBackground));
            SetProperty(ref _randomizePinPad, _mainViewModel.RandomizePinPad, nameof(RandomizePinPad));

            var isStable = !string.Equals(
                _mainViewModel.UpdateChannel,
                GitHubUpdateService.BetaChannel,
                StringComparison.OrdinalIgnoreCase);
            if (SetProperty(ref _isStableChannel, isStable, nameof(IsStableChannel)))
            {
                OnPropertyChanged(nameof(IsBetaChannel));
            }

            OnPropertyChanged(nameof(HotkeySummaryMessage));
            OnPropertyChanged(nameof(HasHotkeyConflict));
        }
        finally
        {
            _isSynchronizing = false;
        }
    }

    public async Task ChangePinAsync()
    {
        PinMessage = string.Empty;
        IsPinError = false;

        try
        {
            var changed = await _changePinAsync();
            if (changed)
            {
                IsPinError = false;
                PinMessage = Loc.T("PIN이 변경되었습니다.", "The PIN was changed.");
            }
        }
        catch (Exception ex)
        {
            App.WriteCrashLog(ex);
            IsPinError = true;
            PinMessage = Loc.T($"PIN을 변경할 수 없습니다: {ex.Message}", $"Could not change the PIN: {ex.Message}");
        }
    }

    public async Task ApplyHotkeyAsync(string actionKey, string hotkeyText)
    {
        var saved = await _mainViewModel.SetHotkeyAsync(actionKey, hotkeyText);
        OnPropertyChanged(nameof(HotkeySummaryMessage));
        OnPropertyChanged(nameof(HasHotkeyConflict));

        if (saved)
        {
            _reregisterHotkeys();
            OnPropertyChanged(nameof(HotkeySummaryMessage));
            OnPropertyChanged(nameof(HasHotkeyConflict));
        }
    }

    public async Task CheckForUpdatesAsync()
    {
        if (_isCheckingForUpdates || _isInstallingUpdate)
        {
            return;
        }

        IsCheckingForUpdates = true;
        AvailableRelease = null;
        IsUpdateStatusError = false;
        UpdateStatusMessage = Loc.T("업데이트를 확인하는 중입니다...", "Checking for updates...");

        try
        {
            var result = await _updateService.CheckForUpdateAsync(_mainViewModel.UpdateChannel);
            if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                IsUpdateStatusError = true;
                UpdateStatusMessage = result.ErrorMessage;
                return;
            }

            if (!result.IsUpdateAvailable || result.Release is null)
            {
                IsUpdateStatusError = false;
                UpdateStatusMessage = Loc.T(
                    $"현재 최신 버전입니다. (v{_currentVersionText})",
                    $"You have the latest version. (v{_currentVersionText})");
                return;
            }

            var release = result.Release;
            var releaseName = string.IsNullOrWhiteSpace(release.ReleaseName)
                ? release.TagName
                : release.ReleaseName;

            AvailableRelease = release;
            IsUpdateStatusError = false;
            UpdateStatusMessage = Loc.T(
                $"새 버전 {release.LatestVersion} ({releaseName})이 있습니다.",
                $"Version {release.LatestVersion} ({releaseName}) is available.");
        }
        catch (Exception ex)
        {
            App.WriteCrashLog(ex);
            IsUpdateStatusError = true;
            UpdateStatusMessage = Loc.T(
                $"업데이트를 확인할 수 없습니다: {ex.Message}",
                $"Could not check for updates: {ex.Message}");
        }
        finally
        {
            IsCheckingForUpdates = false;
        }
    }

    public async Task InstallAvailableUpdateAsync()
    {
        var release = _availableRelease;
        if (release is null || _isInstallingUpdate)
        {
            return;
        }

        IsInstallingUpdate = true;
        IsUpdateStatusError = false;
        UpdateStatusMessage = Loc.T("업데이트를 다운로드하는 중입니다...", "Downloading the update...");

        try
        {
            await _installUpdateAsync(release);
        }
        catch (Exception ex)
        {
            App.WriteCrashLog(ex);
            IsUpdateStatusError = true;
            UpdateStatusMessage = Loc.T(
                $"업데이트를 설치할 수 없습니다: {ex.Message}",
                $"Could not install the update: {ex.Message}");
        }
        finally
        {
            IsInstallingUpdate = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _mainViewModel.PropertyChanged -= OnMainViewModelPropertyChanged;
        _saveLock.Dispose();
    }

    private Task ApplyIdleLockMinutesAsync(int idleLockMinutes)
    {
        IdleLockError = string.Empty;
        return SavePreferenceAsync(
            closeToBackground: _mainViewModel.CloseToBackground,
            startWithWindows: _mainViewModel.StartWithWindows,
            idleLockMinutes: idleLockMinutes,
            enableLaunchGate: _mainViewModel.EnableLaunchGate,
            updateChannel: _mainViewModel.UpdateChannel,
            setError: message => IdleLockError = message);
    }

    private Task ApplyLaunchGateAsync(bool enableLaunchGate)
    {
        LaunchGateError = string.Empty;
        return SavePreferenceAsync(
            closeToBackground: _mainViewModel.CloseToBackground,
            startWithWindows: _mainViewModel.StartWithWindows,
            idleLockMinutes: _mainViewModel.IdleLockMinutes,
            enableLaunchGate: enableLaunchGate,
            updateChannel: _mainViewModel.UpdateChannel,
            setError: message => LaunchGateError = message);
    }

    private async Task ApplyRandomizePinPadAsync(bool randomizePinPad)
    {
        RandomizePinPadError = string.Empty;
        await _saveLock.WaitAsync();
        try
        {
            if (!await _mainViewModel.SetRandomizePinPadAsync(randomizePinPad))
            {
                RandomizePinPadError = _mainViewModel.StatusText;
                SyncFromMainViewModel();
            }
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private Task ApplyStartWithWindowsAsync(bool startWithWindows)
    {
        StartWithWindowsError = string.Empty;
        return SavePreferenceAsync(
            closeToBackground: _mainViewModel.CloseToBackground,
            startWithWindows: startWithWindows,
            idleLockMinutes: _mainViewModel.IdleLockMinutes,
            enableLaunchGate: _mainViewModel.EnableLaunchGate,
            updateChannel: _mainViewModel.UpdateChannel,
            setError: message => StartWithWindowsError = message);
    }

    private Task ApplyCloseToBackgroundAsync(bool closeToBackground)
    {
        CloseToBackgroundError = string.Empty;
        return SavePreferenceAsync(
            closeToBackground: closeToBackground,
            startWithWindows: _mainViewModel.StartWithWindows,
            idleLockMinutes: _mainViewModel.IdleLockMinutes,
            enableLaunchGate: _mainViewModel.EnableLaunchGate,
            updateChannel: _mainViewModel.UpdateChannel,
            setError: message => CloseToBackgroundError = message);
    }

    private Task ApplyUpdateChannelAsync(string updateChannel)
    {
        UpdateChannelError = string.Empty;
        return SavePreferenceAsync(
            closeToBackground: _mainViewModel.CloseToBackground,
            startWithWindows: _mainViewModel.StartWithWindows,
            idleLockMinutes: _mainViewModel.IdleLockMinutes,
            enableLaunchGate: _mainViewModel.EnableLaunchGate,
            updateChannel: updateChannel,
            setError: message => UpdateChannelError = message);
    }

    private async Task SavePreferenceAsync(
        bool closeToBackground,
        bool startWithWindows,
        int idleLockMinutes,
        bool enableLaunchGate,
        string updateChannel,
        Action<string> setError)
    {
        await _saveLock.WaitAsync();
        try
        {
            var saved = await _mainViewModel.SavePreferencesAsync(
                closeToBackground: closeToBackground,
                closeAppsOnLock: _mainViewModel.CloseAppsOnLock,
                startWithWindows: startWithWindows,
                idleLockMinutes: idleLockMinutes,
                enableLaunchGate: enableLaunchGate,
                updateChannel: updateChannel);

            if (!saved)
            {
                var errorMessage = string.IsNullOrWhiteSpace(_mainViewModel.StatusText)
                    ? Loc.T("설정을 저장할 수 없습니다.", "Could not save the setting.")
                    : _mainViewModel.StatusText;
                setError(errorMessage);
                SyncFromMainViewModel();
            }
        }
        catch (Exception ex)
        {
            App.WriteCrashLog(ex);
            setError(Loc.T($"설정을 적용할 수 없습니다: {ex.Message}", $"Could not apply the setting: {ex.Message}"));
            SyncFromMainViewModel();
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IdleLockMinutes)
            or nameof(MainViewModel.EnableLaunchGate)
            or nameof(MainViewModel.StartWithWindows)
            or nameof(MainViewModel.CloseToBackground)
            or nameof(MainViewModel.RandomizePinPad)
            or nameof(MainViewModel.UpdateChannel))
        {
            SyncFromMainViewModel();
        }
        else if (e.PropertyName is nameof(MainViewModel.ProtectionServiceText)
            or nameof(MainViewModel.ProtectionRevisionText)
            or nameof(MainViewModel.ProtectionAgentText)
            or nameof(MainViewModel.ProtectionTamperText)
            or nameof(MainViewModel.HasRecentActivities)
            or nameof(MainViewModel.HasNoRecentActivities))
        {
            OnPropertyChanged(e.PropertyName);
            // MainViewModel raises these once it has refilled RecentActivities.
            if (e.PropertyName == nameof(MainViewModel.HasRecentActivities)) RebuildActivityView();
        }
        else if (e.PropertyName is nameof(MainViewModel.HotkeyValidationMessage)
            or nameof(MainViewModel.CanSaveHotkeys))
        {
            OnPropertyChanged(nameof(HotkeySummaryMessage));
            OnPropertyChanged(nameof(HasHotkeyConflict));
        }
    }

    private IdleLockOption FindOrAddIdleLockOption(int minutes)
    {
        var existing = IdleLockOptions.FirstOrDefault(option => option.Minutes == minutes);
        if (existing is not null)
        {
            return existing;
        }

        var custom = CreateIdleLockOption(minutes);
        var insertIndex = 0;
        while (insertIndex < IdleLockOptions.Count && IdleLockOptions[insertIndex].Minutes < minutes)
        {
            insertIndex++;
        }

        IdleLockOptions.Insert(insertIndex, custom);
        return custom;
    }

    private static IdleLockOption CreateIdleLockOption(int minutes)
    {
        return minutes <= 0
            ? new IdleLockOption(Loc.T("사용 안 함", "Off"), 0)
            : new IdleLockOption(Loc.T($"{minutes}분", $"{minutes} min"), minutes);
    }
}
