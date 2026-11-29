using System.Drawing.Drawing2D;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using AIUsageMonitor.Core;
using AIUsageMonitor.Infrastructure;
using AIUsageMonitor.Services;

namespace AIUsageMonitor.UI;

internal sealed class MainForm : Form
{
    private const float UiScale = 1.2f;
    private const int RouterFirstRowOffset = 47;
    private const int RouterRowSpacing = 37;
    private const int RouterCount = 3;
    private readonly SettingsStore _settingsStore;
    private readonly DiagnosticLog _diagnosticLog;
    private readonly UsagePollingService _polling;
    private readonly NtfyNotifier _notifier;
    private readonly AutostartService _autostart;
    private readonly RouterBalanceProvider _routerBalances;
    private readonly ZaiUsageProvider _zaiUsageProvider;
    private readonly AntigravityUsageProvider _antigravityUsageProvider;
    private readonly bool _antigravityInstalledAtStartup;
    private readonly GitHubUpdateService _updates;
    private readonly NotifyIcon _trayIcon;
    private readonly ContextMenuStrip _menu = new();
    private readonly Dictionary<UsageLimit, Rectangle> _checkboxBounds = [];
    private readonly Dictionary<string, Rectangle> _routerBalanceBounds = [];
    private AppSettings _settings;
    private bool _exiting;
    private readonly System.Windows.Forms.Timer _pollTimer = new();
    private readonly System.Windows.Forms.Timer _countdownTimer = new();
    private readonly System.Windows.Forms.Timer _resetPollTimer = new() { Interval = 5_000 };
    private static readonly uint TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private CancellationTokenSource _pollCancellation = new();
    private UsageData? _claudeUsage;
    private UsageData? _codexUsage;
    private UsageData? _zaiUsage;
    private UsageData? _antigravityUsage;
    private RouterBalances? _routerUsage;
    private PollError? _claudeError;
    private PollError? _codexError;
    private PollError? _zaiError;
    private PollError? _antigravityError;
    private int _consecutiveTransientFailures;

    internal MainForm(AppSettings settings, SettingsStore settingsStore, DiagnosticLog diagnosticLog, UsagePollingService polling,
        NtfyNotifier notifier, AutostartService autostart, RouterBalanceProvider routerBalances, ZaiUsageProvider zaiUsageProvider,
        AntigravityUsageProvider antigravityUsageProvider, GitHubUpdateService updates)
    {
        _settings = settings;
        _settingsStore = settingsStore;
        _diagnosticLog = diagnosticLog;
        _polling = polling;
        _notifier = notifier;
        _autostart = autostart;
        _routerBalances = routerBalances;
        _zaiUsageProvider = zaiUsageProvider;
        _antigravityUsageProvider = antigravityUsageProvider;
        _antigravityInstalledAtStartup = antigravityUsageProvider.IsInstalled;
        _updates = updates;

        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = settings.AlwaysOnTop;
        Text = AppMetadata.Title;
        BackColor = Dark.WindowBackground;
        BuildMenu();

        _trayIcon = new NotifyIcon
        {
            Icon = AppIcon.Instance,
            Text = AppMetadata.ProductName,
            Visible = true,
            ContextMenuStrip = _menu
        };
        _trayIcon.MouseDoubleClick += (_, _) => ToggleWidgetVisibility();
        _pollTimer.Tick += async (_, _) => await PollAsync();
        _countdownTimer.Tick += (_, _) => OnCountdownTick();
        _resetPollTimer.Tick += async (_, _) => await PollAsync();
        Shown += async (_, _) =>
        {
            if (!_settings.WidgetVisible)
            {
                Hide();
            }

            await PollAsync();
        };

        ResizeToContent();
        PositionFromSettings();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _trayIcon.Dispose();
            _menu.Dispose();
            _pollCancellation.Cancel();
            _pollCancellation.Dispose();
            _pollGate.Dispose();
            _pollTimer.Dispose();
            _countdownTimer.Dispose();
            _resetPollTimer.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var palette = EffectivePalette;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.Clear(palette.WindowBackground);
        DrawTitleBar(e.Graphics, palette);

        _checkboxBounds.Clear();
        _routerBalanceBounds.Clear();
        var padding = Scale(14);
        var y = Scale(34) + padding;
        foreach (var service in ActiveServices())
        {
            var height = CardHeight(service);
            DrawCard(e.Graphics, new Rectangle(padding, y, Scale(274), height), service, palette);
            y += height + Scale(12);
        }
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg == TaskbarCreatedMessage)
        {
            _trayIcon.Visible = false;
            _trayIcon.Visible = true;
            _diagnosticLog.Write("TaskbarCreated received; tray icon restored.");
        }
        else if (message.Msg == WmExitSizeMove)
        {
            Location = ClampToVirtualScreen(Location);
            SaveSettings(_settings with { WindowX = Location.X, WindowY = Location.Y });
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Right)
        {
            _menu.Show(this, e.Location);
            return;
        }

        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        if (CloseButtonBounds.Contains(e.Location))
        {
            SetWidgetVisible(false);
            return;
        }

        foreach (var (limit, bounds) in _checkboxBounds)
        {
            if (bounds.Contains(e.Location))
            {
                ToggleNotification(limit);
                return;
            }
        }

        foreach (var (url, bounds) in _routerBalanceBounds)
        {
            if (bounds.Contains(e.Location))
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return;
            }
        }

        ReleaseCapture();
        SendMessage(Handle, WmNcLeftButtonDown, HtCaption, IntPtr.Zero);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = _routerBalanceBounds.Values.Any(bounds => bounds.Contains(e.Location))
            ? Cursors.Hand
            : Cursors.Default;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        Cursor = Cursors.Default;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            SetWidgetVisible(false);
            return;
        }

        base.OnFormClosing(e);
    }

    private void BuildMenu()
    {
        _menu.Opening += (_, _) => RebuildMenu();
        RebuildMenu();
    }

    private void RebuildMenu()
    {
        _menu.Items.Clear();
        _menu.Items.Add(CheckItem("Claude Code", _settings.ShowClaudeCode, ToggleClaude));
        _menu.Items.Add(CheckItem("ChatGPT", _settings.ShowCodex, ToggleCodex));
        _menu.Items.Add(CheckItem(T("zai"), _settings.ShowZai, ToggleZai));
        _menu.Items.Add(CheckItem("Google Antigravity", ShowAntigravity, ToggleAntigravity));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(Item(T("refresh"), () => _ = PollAsync(force: true)));
        _menu.Items.Add(CreateFrequencyMenu());
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(CreateAppearanceMenu());
        _menu.Items.Add(CreateLanguageMenu());
        _menu.Items.Add(CheckItem(T("show"), _settings.WidgetVisible, ToggleWidgetVisibility));
        _menu.Items.Add(CheckItem(T("topmost"), _settings.AlwaysOnTop, ToggleTopMost));
        _menu.Items.Add(Item(T("position"), ResetPosition));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(CheckItem(T("autostart"), _autostart.IsEnabled, ToggleAutostart));
        _menu.Items.Add(Item(T("channel"), ConfigureNotificationChannel));
        _menu.Items.Add(Item(T("apiKeysMenu"), ConfigureApiKeys));
        _menu.Items.Add(Item($"v{AppMetadata.DisplayVersion} - {T("updates")}", () => _ = CheckForUpdatesAsync()));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(Item(T("exit"), ExitApplication));
    }

    private ToolStripMenuItem CreateFrequencyMenu()
    {
        var parent = new ToolStripMenuItem(T("frequency"));
        foreach (var (label, milliseconds) in new[]
                 {
                     (T("minute1"), 60_000), (T("minute5"), 300_000),
                     (T("minute15"), 900_000), (T("hour1"), 3_600_000)
                 })
        {
            parent.DropDownItems.Add(CheckItem(label, _settings.PollIntervalMilliseconds == milliseconds,
                () => SaveSettings(_settings with { PollIntervalMilliseconds = milliseconds })));
        }

        return parent;
    }

    private ToolStripMenuItem CreateAppearanceMenu()
    {
        var parent = new ToolStripMenuItem(T("appearance"));
        parent.DropDownItems.Add(CheckItem(T("system"), _settings.Theme is null,
            () => SaveSettings(_settings with { Theme = null })));
        parent.DropDownItems.Add(CheckItem(T("light"), _settings.Theme == "light",
            () => SaveSettings(_settings with { Theme = "light" })));
        parent.DropDownItems.Add(CheckItem(T("dark"), _settings.Theme == "dark",
            () => SaveSettings(_settings with { Theme = "dark" })));
        return parent;
    }

    private ToolStripMenuItem CreateLanguageMenu()
    {
        var parent = new ToolStripMenuItem(T("language"));
        parent.DropDownItems.Add(CheckItem(T("system"), _settings.Language is null, () => SaveSettings(_settings with { Language = null })));
        parent.DropDownItems.Add(CheckItem("English", _settings.Language == "en", () => SaveSettings(_settings with { Language = "en" })));
        parent.DropDownItems.Add(CheckItem("Čeština", _settings.Language == "cs", () => SaveSettings(_settings with { Language = "cs" })));
        return parent;
    }

    private static ToolStripMenuItem Item(string text, Action? action, bool enabled = true)
    {
        var item = new ToolStripMenuItem(text) { Enabled = enabled };
        if (action is not null)
        {
            item.Click += (_, _) => action();
        }

        return item;
    }

    private static ToolStripMenuItem CheckItem(string text, bool isChecked, Action action)
    {
        var item = new ToolStripMenuItem(text)
        {
            Checked = isChecked,
            CheckOnClick = false
        };
        return item.WithClick(action);
    }

    private void ToggleClaude()
    {
        if (!_settings.ShowCodex && _settings.ShowClaudeCode)
        {
            return;
        }

        SaveSettings(_settings with { ShowClaudeCode = !_settings.ShowClaudeCode });
        ResizeToContent();
        _ = PollAsync(force: true);
    }

    private void ToggleCodex()
    {
        if (!_settings.ShowClaudeCode && _settings.ShowCodex)
        {
            return;
        }

        SaveSettings(_settings with { ShowCodex = !_settings.ShowCodex });
        ResizeToContent();
        _ = PollAsync(force: true);
    }

    private void ToggleTopMost()
    {
        TopMost = !_settings.AlwaysOnTop;
        SaveSettings(_settings with { AlwaysOnTop = TopMost });
    }

    private void ToggleZai()
    {
        SaveSettings(_settings with { ShowZai = !_settings.ShowZai });
        _zaiUsage = null;
        _zaiError = null;
        ResizeToContent();
        ConfigureCountdownTimer();
        _resetPollTimer.Enabled = AnyKnownResetIsDue();
        if (_settings.ShowZai)
        {
            _ = PollAsync(force: true);
        }
    }

    private bool ShowAntigravity => _settings.ShowAntigravity ?? _antigravityInstalledAtStartup;

    private void ToggleAntigravity()
    {
        SaveSettings(_settings with { ShowAntigravity = !ShowAntigravity });
        _antigravityUsage = null;
        _antigravityError = null;
        ResizeToContent();
        ConfigureCountdownTimer();
        _resetPollTimer.Enabled = AnyKnownResetIsDue();
        if (ShowAntigravity)
        {
            _ = PollAsync(force: true);
        }
    }

    private void ToggleAutostart() => _autostart.SetEnabled(!_autostart.IsEnabled);

    private void ToggleWidgetVisibility() => SetWidgetVisible(!_settings.WidgetVisible);

    private void SetWidgetVisible(bool visible)
    {
        SaveSettings(_settings with { WidgetVisible = visible });
        if (visible)
        {
            Show();
            Activate();
        }
        else
        {
            Hide();
        }
    }

    private void ResetPosition()
    {
        Location = DefaultLocation();
        SaveSettings(_settings with { WindowX = Location.X, WindowY = Location.Y });
    }

    private void ConfigureNotificationChannel()
    {
        var result = PromptForNotificationChannel(_settings.NtfyTopic);
        if (result is not null)
        {
            SaveSettings(_settings with { NtfyTopic = string.IsNullOrEmpty(result) ? null : result });
        }
    }

    private string? PromptForNotificationChannel(string? currentTopic) =>
        TopicDialog.Prompt(this, currentTopic, T("topicPrompt"),
            topic => _notifier.SendTestNotificationAsync(topic, _pollCancellation.Token),
            T("sendTest"), T("testSent"), T("testFailed"));

    private void ConfigureApiKeys()
    {
        var isLight = IsLightTheme;
        var keys = ApiKeysDialog.Prompt(this, _settings, isLight ? Light : Dark, dark: !isLight);
        if (keys is not { } values) return;

        var updated = _settings.WithApiKeys(values.OpenRouter, values.NanoGpt, values.Venice, values.Zai);
        if (updated == _settings) return;

        if (updated.ZaiApiKeyProtected != _settings.ZaiApiKeyProtected)
        {
            _zaiUsage = null;
            _zaiError = null;
        }

        SaveSettings(updated);
        _ = PollAsync(force: true);
    }

    private async Task CheckForUpdatesAsync()
    {
        var result = await _updates.CheckAsync(_pollCancellation.Token);
        var message = result.Error is not null ? $"Aktualizaci nelze ověřit: {result.Error}" : result.IsNewer
            ? $"Je dostupná verze {result.LatestVersion!.Major}.{result.LatestVersion.Minor:D2}." : "Aplikace je aktuální.";
        MessageBox.Show(this, message, AppMetadata.ProductName, MessageBoxButtons.OK, result.Error is null ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private void ToggleNotification(UsageLimit limit)
    {
        if (string.IsNullOrWhiteSpace(_settings.NtfyTopic))
        {
            var topic = PromptForNotificationChannel(null);
            if (string.IsNullOrWhiteSpace(topic))
            {
                return;
            }

            SaveSettings(_settings.WithArmedLimit(limit, true) with { NtfyTopic = topic });
            return;
        }

        SaveSettings(_settings.WithArmedLimit(limit, !_settings.ArmedLimits[(int)limit]));
    }

    private void ExitApplication()
    {
        _exiting = true;
        _trayIcon.Visible = false;
        Close();
    }

    private void SaveSettings(AppSettings settings)
    {
        _settings = settings.Normalize();
        _settingsStore.Save(_settings);
        Invalidate();
    }

    private async Task PollAsync(bool force = false)
    {
        if (_exiting || (!force && _pollGate.CurrentCount == 0))
        {
            return;
        }

        await _pollGate.WaitAsync();
        try
        {
            _diagnosticLog.Write("Starting usage poll.");
            var settings = _settings;
            var usageTask = _polling.PollAsync(settings.ShowClaudeCode, settings.ShowCodex, _pollCancellation.Token);
            var routerTask = _routerBalances.GetAsync(settings.OpenRouterApiKey, settings.NanoGptApiKey, settings.VeniceApiKey, _pollCancellation.Token);
            var zaiTask = settings.ShowZai
                ? _zaiUsageProvider.GetAsync(settings.ZaiApiKey, _pollCancellation.Token)
                : Task.FromResult(new ServicePollResult(null, null));
            var antigravityTask = ShowAntigravity ? _antigravityUsageProvider.PollAsync(_pollCancellation.Token) : null;
            await Task.WhenAll(usageTask, routerTask, zaiTask, antigravityTask ?? Task.CompletedTask);
            var result = await usageTask;
            _routerUsage = await routerTask;
            var zaiResult = await zaiTask;
            if (result.Data.ClaudeCode is not null)
            {
                await DetectResetsAsync(_claudeUsage, result.Data.ClaudeCode, UsageLimit.ClaudeSession, UsageLimit.ClaudeWeekly);
                _claudeUsage = result.Data.ClaudeCode;
                _claudeError = null;
            }
            else if (_settings.ShowClaudeCode)
            {
                _claudeError = result.ClaudeError;
            }
            if (result.Data.Codex is not null)
            {
                await DetectResetsAsync(_codexUsage, result.Data.Codex, UsageLimit.CodexSession, UsageLimit.CodexWeekly);
                _codexUsage = result.Data.Codex;
                _codexError = null;
            }
            else if (_settings.ShowCodex)
            {
                _codexError = result.CodexError;
            }
            var useZaiResult = settings.ShowZai && _settings.ShowZai &&
                settings.ZaiApiKeyProtected == _settings.ZaiApiKeyProtected;
            if (useZaiResult && zaiResult.Data is not null)
            {
                await DetectResetsAsync(_zaiUsage, zaiResult.Data, UsageLimit.ZaiSession, UsageLimit.ZaiWeekly);
                _zaiUsage = zaiResult.Data;
                _zaiError = null;
            }
            else if (useZaiResult)
            {
                _zaiError = zaiResult.Error;
            }

            var antigravitySucceeded = false;
            if (antigravityTask is not null && ShowAntigravity)
            {
                var oldHeight = CardHeight(ServiceKind.Antigravity);
                var antigravityResult = await antigravityTask;
                if (antigravityResult.Data is { } antigravityUsage)
                {
                    await DetectResetsAsync(_antigravityUsage, antigravityUsage, UsageLimit.AntigravitySession, UsageLimit.AntigravityWeekly);
                    _antigravityUsage = antigravityUsage;
                    antigravitySucceeded = true;
                }
                else if (antigravityResult.Error is PollError.AuthRequired or PollError.ToolMissing)
                {
                    _antigravityUsage = null;
                }

                _antigravityError = antigravityResult.Error;
                if (CardHeight(ServiceKind.Antigravity) != oldHeight) ResizeToContent();
            }

            var hasSuccess = result.HasSuccess || _routerUsage.HasSuccess || (useZaiResult && zaiResult.Data is not null)
                || antigravitySucceeded;
            _consecutiveTransientFailures = hasSuccess ? 0 : _consecutiveTransientFailures + 1;
            ScheduleNextPoll(hasSuccess);
            ConfigureCountdownTimer();
            _resetPollTimer.Enabled = AnyKnownResetIsDue();
            Invalidate();
            _diagnosticLog.Write(hasSuccess ? "Usage poll succeeded." : "Usage poll did not return any service data.");
        }
        catch (OperationCanceledException) when (_exiting)
        {
            // Closing the application cancels in-flight work deliberately.
        }
        catch (Exception exception)
        {
            _consecutiveTransientFailures++;
            ScheduleNextPoll(success: false);
            _diagnosticLog.Write($"Unhandled usage poll error: {exception.Message}");
        }
        finally
        {
            _pollGate.Release();
        }
    }

    private void ScheduleNextPoll(bool success)
    {
        var interval = success
            ? _settings.PollIntervalMilliseconds
            : Math.Min(_settings.PollIntervalMilliseconds, 30_000 * (1 << Math.Min(_consecutiveTransientFailures - 1, 5)));
        _pollTimer.Interval = Math.Max(1_000, interval);
        _pollTimer.Start();
    }

    private void ConfigureCountdownTimer()
    {
        var now = DateTimeOffset.UtcNow;
        var seconds = VisibleResetTimes().Select(reset =>
        {
            var remaining = (long)Math.Floor((reset - now).TotalSeconds);
            return remaining <= 0 ? 1 : (int)((remaining - 1) % 60 + 1);
        }).DefaultIfEmpty(60).Min();
        _countdownTimer.Interval = Math.Clamp(seconds * 1_000, 1_000, 60_000);
        _countdownTimer.Start();
    }

    private void OnCountdownTick()
    {
        Invalidate();
        ConfigureCountdownTimer();
        _resetPollTimer.Enabled = AnyKnownResetIsDue();
    }

    private bool AnyKnownResetIsDue()
    {
        var now = DateTimeOffset.UtcNow;
        return VisibleResetTimes().Any(reset => reset <= now);
    }

    private IEnumerable<DateTimeOffset> VisibleResetTimes()
    {
        UsageData?[] usage = [
            _settings.ShowClaudeCode ? _claudeUsage : null,
            _settings.ShowCodex ? _codexUsage : null,
            _settings.ShowZai ? _zaiUsage : null,
            ShowAntigravity && _antigravityError is null ? _antigravityUsage : null
        ];
        foreach (var data in usage)
        {
            if (data?.Session.ResetsAt is { } session) yield return session;
            if (data?.Weekly.ResetsAt is { } weekly) yield return weekly;
        }
    }

    private async Task DetectResetsAsync(UsageData? previous, UsageData current, UsageLimit sessionLimit, UsageLimit weeklyLimit)
    {
        if (previous is null || string.IsNullOrWhiteSpace(_settings.NtfyTopic))
        {
            return;
        }

        await DetectResetAsync(previous.Session, current.Session, sessionLimit);
        await DetectResetAsync(previous.Weekly, current.Weekly, weeklyLimit);
    }

    private async Task DetectResetAsync(UsageSection previous, UsageSection current, UsageLimit limit)
    {
        if (!_settings.ArmedLimits[(int)limit] || previous.ResetsAt is not { } oldReset || current.ResetsAt is not { } newReset ||
            newReset < oldReset.AddSeconds(60))
        {
            return;
        }

        var topic = _settings.NtfyTopic;
        var result = await _notifier.SendResetNotificationAsync(topic, limit, _pollCancellation.Token);
        if (result.Succeeded)
        {
            SaveSettings(_settings.WithArmedLimit(limit, false));
        }
    }

    private void ResizeToContent()
    {
        var cards = ActiveServices();
        var padding = Scale(14);
        _checkboxBounds.Clear();
        _routerBalanceBounds.Clear();
        ClientSize = new Size(2 * padding + Scale(274),
            Scale(34) + 2 * padding + cards.Sum(CardHeight) + (cards.Count - 1) * Scale(12));
        Location = ClampToVirtualScreen(Location);
    }

    private List<ServiceKind> ActiveServices()
    {
        var services = new List<ServiceKind>(5);
        if (_settings.ShowClaudeCode)
        {
            services.Add(ServiceKind.Claude);
        }
        if (_settings.ShowCodex)
        {
            services.Add(ServiceKind.Codex);
        }
        if (_settings.ShowZai)
        {
            services.Add(ServiceKind.Zai);
        }
        if (ShowAntigravity)
        {
            services.Add(ServiceKind.Antigravity);
        }
        services.Add(ServiceKind.Router);
        return services;
    }

    private void DrawTitleBar(Graphics graphics, Palette palette)
    {
        using var background = new SolidBrush(palette.TitleBackground);
        graphics.FillRectangle(background, new Rectangle(Point.Empty, new Size(ClientSize.Width, Scale(34))));
        using var border = new Pen(palette.Border);
        graphics.DrawLine(border, 0, Scale(34) - 1, ClientSize.Width, Scale(34) - 1);
        var titleBarHeight = Scale(34);
        var iconSize = Scale(20);
        DrawGauge(graphics, new Rectangle(Scale(12), (titleBarHeight - iconSize) / 2, iconSize, iconSize));
        using var font = CreateFont(14, FontStyle.Bold);
        using var text = new SolidBrush(palette.PrimaryText);
        graphics.DrawString(AppMetadata.Title, font, text,
            new Rectangle(Scale(40), 0, ClientSize.Width - Scale(80), titleBarHeight), TitleFormat);

        using var closeBackground = new SolidBrush(palette.CloseBackground);
        graphics.FillPath(closeBackground, RoundedRectangle(CloseButtonBounds, Scale(5)));
        using var closeFont = CreateFont(15, FontStyle.Regular);
        using var closeText = new SolidBrush(palette.CloseGlyph);
        graphics.DrawString("×", closeFont, closeText, CloseButtonBounds, CenteredFormat);
    }

    private void DrawGauge(Graphics graphics, Rectangle bounds)
    {
        var center = new PointF(bounds.Left + bounds.Width / 2f, bounds.Top + bounds.Height / 2f);
        var radius = bounds.Width * .34f;
        using var green = new Pen(Color.FromArgb(0x22, 0xC5, 0x5E), Math.Max(2, bounds.Width * .135f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var amber = new Pen(Color.FromArgb(0xF5, 0x9E, 0x0B), green.Width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var red = new Pen(Color.FromArgb(0xEF, 0x44, 0x44), green.Width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var arc = RectangleF.FromLTRB(center.X - radius, center.Y - radius, center.X + radius, center.Y + radius);
        graphics.DrawArc(green, arc, 135, 90);
        graphics.DrawArc(amber, arc, 225, 90);
        graphics.DrawArc(red, arc, 315, 90);
        var needleAngle = 252 * Math.PI / 180;
        var needle = new PointF(center.X + (float)Math.Cos(needleAngle) * radius * .82f, center.Y + (float)Math.Sin(needleAngle) * radius * .82f);
        graphics.DrawLine(red, center, needle);
        using var pivot = new SolidBrush(red.Color);
        var pivotRadius = green.Width * .62f;
        graphics.FillEllipse(pivot, center.X - pivotRadius, center.Y - pivotRadius, pivotRadius * 2, pivotRadius * 2);
    }

    private void DrawCard(Graphics graphics, Rectangle bounds, ServiceKind service, Palette palette)
    {
        using var card = new SolidBrush(palette.CardBackground);
        graphics.FillPath(card, RoundedRectangle(bounds, Scale(8)));
        using var border = new Pen(palette.CardBorder);
        graphics.DrawPath(border, RoundedRectangle(bounds, Scale(8)));
        if (service == ServiceKind.Router)
        {
            DrawRouterCard(graphics, bounds, palette);
            return;
        }
        using var titleFont = CreateFont(15, FontStyle.Bold);
        using var titleBrush = new SolidBrush(palette.PrimaryText);
        var (serviceName, usage, error, sessionLimit, weeklyLimit) = service switch
        {
            ServiceKind.Claude => ("Claude Code", _claudeUsage, _claudeError, UsageLimit.ClaudeSession, UsageLimit.ClaudeWeekly),
            ServiceKind.Codex => ("ChatGPT", _codexUsage, _codexError, UsageLimit.CodexSession, UsageLimit.CodexWeekly),
            ServiceKind.Zai => (T("zai"), _zaiUsage, _zaiError, UsageLimit.ZaiSession, UsageLimit.ZaiWeekly),
            ServiceKind.Antigravity => ("Google Antigravity", _antigravityUsage, _antigravityError,
                UsageLimit.AntigravitySession, UsageLimit.AntigravityWeekly),
            _ => throw new ArgumentOutOfRangeException(nameof(service))
        };
        var credits = service == ServiceKind.Codex ? _codexUsage?.ResetCreditsAvailable : null;
        var titleBounds = new Rectangle(bounds.Left + Scale(12), bounds.Top + Scale(8), bounds.Width - Scale(24), Scale(22));
        if (credits is > 0)
        {
            using var badgeFont = CreateFont(10, FontStyle.Regular);
            var badgeText = $"{T("resets")}: {credits}";
            var badgeWidth = (int)Math.Ceiling(graphics.MeasureString(badgeText, badgeFont).Width) + Scale(12);
            var badge = new Rectangle(bounds.Right - Scale(12) - badgeWidth, bounds.Top + Scale(9), badgeWidth, Scale(16));
            using var badgeBrush = new SolidBrush(palette.Track);
            graphics.FillPath(badgeBrush, RoundedRectangle(badge, Scale(8)));
            using var muted = new SolidBrush(palette.MutedText);
            graphics.DrawString(badgeText, badgeFont, muted, badge, CenteredFormat);
            titleBounds.Width -= badgeWidth + Scale(6);
        }
        graphics.DrawString(serviceName, titleFont, titleBrush, titleBounds, EllipsisFormat);
        if (service == ServiceKind.Antigravity)
        {
            DrawAntigravityRows(graphics, bounds, palette);
            return;
        }

        DrawUsageRow(graphics, bounds, Scale(43), "5h", sessionLimit, usage?.Session, error, palette);
        DrawUsageRow(graphics, bounds, Scale(82), "7d", weeklyLimit, usage?.Weekly, error, palette);
    }

    private void DrawAntigravityRows(Graphics graphics, Rectangle bounds, Palette palette)
    {
        if (_antigravityError is not null || _antigravityUsage is not { } usage)
        {
            var message = _antigravityError switch
            {
                PollError.ToolMissing => T("antigravityInstall"),
                PollError.AuthRequired => T("antigravitySignIn"),
                null => T("antigravityLoading"),
                _ => T("antigravityFailed")
            };
            using var font = CreateFont(12, FontStyle.Regular);
            using var brush = new SolidBrush(palette.MutedText);
            graphics.DrawString(message, font, brush, new Rectangle(bounds.Left + Scale(12), bounds.Top + Scale(39),
                bounds.Width - Scale(24), bounds.Height - Scale(47)));
            return;
        }

        if (usage.Session.Available)
        {
            DrawUsageRow(graphics, bounds, Scale(43), "5h", UsageLimit.AntigravitySession, usage.Session, null, palette);
        }
        if (usage.Weekly.Available)
        {
            var offset = usage.Session.Available ? 82 : 43;
            DrawUsageRow(graphics, bounds, Scale(offset), "7d", UsageLimit.AntigravityWeekly, usage.Weekly, null, palette);
        }
    }

    private void DrawRouterCard(Graphics graphics, Rectangle bounds, Palette palette)
    {
        using var titleFont = CreateFont(15, FontStyle.Bold);
        using var text = new SolidBrush(palette.PrimaryText);
        graphics.DrawString(T("routers"), titleFont, text, bounds.Left + Scale(12), bounds.Top + Scale(8));
        DrawRouterBalance(graphics, bounds, 0, "OpenRouter", RouterIcons.OpenRouter, "https://openrouter.ai/settings/credits", _routerUsage?.OpenRouter, palette);
        DrawRouterBalance(graphics, bounds, 1, "nano-gpt.com", RouterIcons.NanoGpt, "https://nano-gpt.com/balance", _routerUsage?.NanoGpt, palette);
        DrawRouterBalance(graphics, bounds, 2, "Venice.ai", RouterIcons.Venice, "https://venice.ai/settings/api", _routerUsage?.Venice, palette);
    }

    private void DrawRouterBalance(Graphics graphics, Rectangle bounds, int rowIndex, string name, Image icon, string url,
        RouterBalance? balance, Palette palette)
    {
        using var font = CreateFont(12, FontStyle.Regular);
        using var muted = new SolidBrush(palette.MutedText);
        using var primary = new SolidBrush(palette.PrimaryText);
        var offset = Scale(RouterFirstRowOffset + rowIndex * RouterRowSpacing);
        var row = new Rectangle(bounds.Left + Scale(12), bounds.Top + offset, bounds.Width - Scale(24), Scale(20));
        _routerBalanceBounds[url] = row;
        var iconSize = Scale(16);
        var iconBounds = new Rectangle(row.Left, row.Top + (row.Height - iconSize) / 2, iconSize, iconSize);
        graphics.DrawImage(icon, iconBounds);
        graphics.DrawString(name, font, muted, new Rectangle(row.Left + Scale(22), row.Top, row.Width - Scale(22), row.Height), NameFormat);
        var value = balance?.Usd is decimal amount ? $"${amount:0.00}" : balance?.Failed == true ? "!" : "—";
        graphics.DrawString(value, font, primary, row, RightFormat);
    }

    private void DrawUsageRow(Graphics graphics, Rectangle card, int offset, string label, UsageLimit limit, UsageSection? usage, PollError? error, Palette palette)
    {
        var row = new Rectangle(card.Left + Scale(12), card.Top + offset, card.Width - Scale(24), Scale(31));
        using var labelFont = CreateFont(12, FontStyle.Regular);
        using var muted = new SolidBrush(palette.MutedText);
        using var primary = new SolidBrush(palette.PrimaryText);
        graphics.DrawString(label, labelFont, muted, new Rectangle(row.Left, row.Top, Scale(28), Scale(18)), StringFormat.GenericDefault);
        graphics.DrawString(DisplayText(usage, error), labelFont, primary, new Rectangle(row.Left + Scale(28), row.Top, row.Width - Scale(28), Scale(18)), RightFormat);
        var check = new Rectangle(row.Right - Scale(14), row.Top + Scale(21) - Scale(2), Scale(14), Scale(14));
        _checkboxBounds[limit] = check;
        var track = new Rectangle(row.Left, row.Top + Scale(21), row.Width - Scale(22), Scale(10));
        using var trackBrush = new SolidBrush(palette.Track);
        graphics.FillPath(trackBrush, RoundedRectangle(track, Scale(5)));
        if (usage is { Available: true })
        {
            var fillWidth = (int)Math.Round(track.Width * Math.Clamp(usage.Percentage, 0, 100) / 100d);
            if (fillWidth > 0)
            {
                using var fill = new SolidBrush(UsageColor(usage.Percentage));
                graphics.FillPath(fill, RoundedRectangle(new Rectangle(track.Left, track.Top, fillWidth, track.Height), Scale(5)));
            }
        }
        DrawCheckbox(graphics, check, _settings.ArmedLimits[(int)limit], palette);
    }

    private void DrawCheckbox(Graphics graphics, Rectangle bounds, bool armed, Palette palette)
    {
        if (armed)
        {
            using var fill = new SolidBrush(Color.FromArgb(0x22, 0xC5, 0x5E));
            graphics.FillPath(fill, RoundedRectangle(bounds, Scale(3)));
            using var pen = new Pen(Color.White, Math.Max(1, Scale(2))) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            graphics.DrawLines(pen,
            [
                new PointF(bounds.Left + bounds.Width * .26f, bounds.Top + bounds.Height * .52f),
                new PointF(bounds.Left + bounds.Width * .44f, bounds.Top + bounds.Height * .70f),
                new PointF(bounds.Left + bounds.Width * .74f, bounds.Top + bounds.Height * .30f)
            ]);
            return;
        }

        using var outer = new SolidBrush(palette.MutedText);
        graphics.FillPath(outer, RoundedRectangle(bounds, Scale(3)));
        var inset = Math.Max(1, bounds.Width / 7);
        using var inner = new SolidBrush(palette.CardBackground);
        graphics.FillPath(inner, RoundedRectangle(Rectangle.Inflate(bounds, -inset, -inset), Scale(2)));
    }

    private string DisplayText(UsageSection? usage, PollError? error)
    {
        if (usage is null)
        {
            return error is PollError.AuthRequired or PollError.TokenExpired or PollError.NoCredentials ? "!"
                : error is PollError.NotConfigured ? "–" : "...";
        }
        if (!usage.Available)
        {
            return "–";
        }

        var percentage = $"{Math.Round(usage.Percentage):0}%";
        if (usage.ResetsAt is not { } reset)
        {
            return percentage;
        }
        var remaining = reset - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            return $"{percentage} · {T("now")}";
        }
        return remaining.TotalDays >= 1
            ? $"{percentage} · {(int)remaining.TotalDays}:{remaining.Hours:00}:{remaining.Minutes:00}"
            : $"{percentage} · {(int)remaining.TotalHours}:{remaining.Minutes:00}";
    }

    private static Color UsageColor(double percentage)
    {
        var green = Color.FromArgb(0x22, 0xC5, 0x5E);
        var amber = Color.FromArgb(0xF5, 0x9E, 0x0B);
        var red = Color.FromArgb(0xEF, 0x44, 0x44);
        var value = Math.Clamp(percentage, 0, 100);
        return value <= 50 ? Lerp(green, amber, value / 50) : Lerp(amber, red, (value - 50) / 50);
    }

    private static Color Lerp(Color start, Color end, double amount) => Color.FromArgb(
        (int)Math.Round(start.R + (end.R - start.R) * amount),
        (int)Math.Round(start.G + (end.G - start.G) * amount),
        (int)Math.Round(start.B + (end.B - start.B) * amount));

    private int CardHeight(ServiceKind service) => Scale(service switch
    {
        ServiceKind.Router => 126 + (RouterCount - 2) * RouterRowSpacing,
        ServiceKind.Antigravity when _antigravityError is not null || _antigravityUsage is not
            { Session.Available: true, Weekly.Available: true } => 86,
        _ => 126
    });
    private string T(string key) => Localizer.Text(_settings, key);

    private Rectangle CloseButtonBounds => new(ClientSize.Width - Scale(12) - Scale(22), Scale(6), Scale(22), Scale(22));

    private void PositionFromSettings()
    {
        Location = _settings.WindowX is int x && _settings.WindowY is int y
            ? ClampToVirtualScreen(new Point(x, y))
            : DefaultLocation();
    }

    private Point DefaultLocation()
    {
        var screen = SystemInformation.VirtualScreen;
        return ClampToVirtualScreen(new Point(
            screen.Right - Width - Scale(16),
            screen.Bottom - Height - Scale(64)));
    }

    private Point ClampToVirtualScreen(Point location)
    {
        var screen = SystemInformation.VirtualScreen;
        return new Point(
            Math.Clamp(location.X, screen.Left, Math.Max(screen.Left, screen.Right - Width)),
            Math.Clamp(location.Y, screen.Top, Math.Max(screen.Top, screen.Bottom - Height)));
    }

    private Palette EffectivePalette => IsLightTheme ? Light : Dark;
    private bool IsLightTheme
    {
        get
        {
            if (_settings.Theme == "light") return true;
            if (_settings.Theme == "dark") return false;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize", writable: false);
                return key?.GetValue("SystemUsesLightTheme") is int value && value == 1;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
    private int Scale(int value) => Scale(value, DeviceDpi / 96f * UiScale);
    private static int Scale(int value, float scale) => (int)Math.Round(value * scale);
    private Font CreateFont(float size, FontStyle style) => new("Bahnschrift SemiCondensed", Scale((int)size), style, GraphicsUnit.Pixel);
    private static GraphicsPath RoundedRectangle(Rectangle rectangle, int radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Max(1, radius * 2);
        path.AddArc(rectangle.Left, rectangle.Top, diameter, diameter, 180, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Top, diameter, diameter, 270, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rectangle.Left, rectangle.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static readonly StringFormat CenteredFormat = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
    private static readonly StringFormat TitleFormat = new() { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
    private static readonly StringFormat NameFormat = new() { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
    private static readonly StringFormat RightFormat = new() { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter };
    private static readonly StringFormat EllipsisFormat = new() { LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

    private enum ServiceKind { Claude, Codex, Zai, Antigravity, Router }

    internal sealed record Palette(Color WindowBackground, Color TitleBackground, Color Border, Color CardBackground,
        Color CardBorder, Color PrimaryText, Color MutedText, Color Track, Color CloseBackground, Color CloseGlyph);

    private static readonly Palette Dark = new(
        Color.FromArgb(0x0B, 0x0D, 0x10), Color.FromArgb(0x13, 0x16, 0x1B), Color.FromArgb(0x23, 0x27, 0x2F),
        Color.FromArgb(0x15, 0x18, 0x1E), Color.FromArgb(0x26, 0x2B, 0x34), Color.FromArgb(0xF4, 0xF6, 0xFA),
        Color.FromArgb(0x8B, 0x94, 0xA1), Color.FromArgb(0x24, 0x2A, 0x33), Color.FromArgb(0x1E, 0x23, 0x2B), Color.FromArgb(0xC8, 0xCE, 0xD7));
    private static readonly Palette Light = new(
        Color.FromArgb(0xF2, 0xF4, 0xF8), Color.White, Color.FromArgb(0xE1, 0xE5, 0xEC), Color.White,
        Color.FromArgb(0xE4, 0xE8, 0xEF), Color.FromArgb(0x11, 0x15, 0x1B), Color.FromArgb(0x5B, 0x65, 0x73),
        Color.FromArgb(0xE7, 0xEB, 0xF1), Color.FromArgb(0xEB, 0xEE, 0xF3), Color.FromArgb(0x45, 0x4D, 0x58));

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr handle, int message, int wParam, IntPtr lParam);

    private const int WmNcLeftButtonDown = 0x00A1;
    private const int WmExitSizeMove = 0x0232;
    private const int HtCaption = 2;
}

internal static class ToolStripMenuItemExtensions
{
    internal static ToolStripMenuItem WithClick(this ToolStripMenuItem item, Action action)
    {
        item.Click += (_, _) => action();
        return item;
    }
}
