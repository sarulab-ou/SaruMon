using System.Diagnostics;
using System.Net.NetworkInformation;
using SaruMon.Core;
using SaruMon.Monitoring;
using SaruMon.Updates;

namespace SaruMon;

internal sealed class MainForm : Form
{
    private static readonly string[] BitRateUnits = ["bps", "kbps", "Mbps", "Gbps", "Tbps"];
    private static readonly string[] ByteUnits = ["B", "KiB", "MiB", "GiB", "TiB"];
    private readonly AppSettings settings = AppSettings.Load();
    private readonly TrafficSampler sampler = new();
    private readonly TcpIndicatorSampler tcpIndicatorSampler = new();
    private readonly TcpTrafficMeter tcpTrafficMeter = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly TrafficIcons icons = new(SystemInformation.SmallIconSize.Width);
    private readonly SystemUsageIcons systemIcons = new(SystemInformation.SmallIconSize.Width);
    private readonly CpuUsageMeter cpuMeter = new();
    private readonly NotifyIcon tray;
    private readonly NotifyIcon systemTray;
    private readonly DiskTrayIndicator diskTray;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly ComboBox adapter = AdapterCombo();
    private readonly ComboBox investigationAdapter = AdapterCombo();
    private readonly Label adapterDetail = DashboardStyle.Caption();
    private readonly Label investigationAdapterDetail = DashboardStyle.Caption();
    private readonly Label footer = DetailLabel();
    private readonly TrafficOverview overview = new();
    // Reuse the existing TCP monitor lifecycle without opening its log view.
    private readonly TcpPeerView tcpMonitor = new() { Visible = false };
    private readonly InvestigationView investigation = new();
    private readonly DiskInvestigationView diskInvestigation;
    private readonly TasksView tasks = new();
    private readonly ToolTip tips = new();
    private readonly CheckBox unicastOnly = new() { Text = "ユニキャスト通信だけで棒を表示", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly ToolStripMenuItem unicastOnlyMenu = new("ユニキャスト通信だけで棒を表示") { CheckOnClick = true };
    private readonly CheckBox tcpIndicator = new() { Text = "TCP通信の目安で棒を表示", AutoSize = true };
    private readonly ToolStripMenuItem tcpIndicatorMenu = new("TCP通信の目安で棒を表示") { CheckOnClick = true };
    private readonly ToolStripMenuItem tcpOnlyMenu = new("通知領域をTCP通信だけにする（管理者権限）");
    private readonly bool startHidden;
    private TrafficSample? latestSample;
    private TcpActivity? latestTcpActivity;
    private TcpTrafficDisplay? tcpTraffic;
    private bool tcpOnlyMode;
    private bool changingTcpMode;
    private bool refreshing;
    private bool exiting;
    private bool shuttingDown;
    private bool notified;
    private int tick;
    private AdapterChoice? selectedAdapter;

    public MainForm(bool startHidden)
    {
        this.startHidden = startHidden;
        Text = "SaruMon — 通信モニター";
        Name = "SaruMonMainWindow";
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(860, 700);
        MinimumSize = new Size(800, 650);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(245, 247, 251);
        ForeColor = Color.FromArgb(31, 44, 63);
        Icon = icons.Idle;

        var menu = new MenuStrip { BackColor = Color.White, Padding = new Padding(12, 5, 0, 5) };
        var file = new ToolStripMenuItem("ファイル(&F)");
        file.DropDownItems.Add("通知領域に格納", null, (_, _) => HideToTray());
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add("終了(&X)", null, (_, _) => RequestExit());
        var help = new ToolStripMenuItem("ヘルプ(&H)");
        help.DropDownItems.Add("使い方", null, (_, _) => ShowHelp());
        help.DropDownItems.Add("アイコンを常に表示するには", null, (_, _) => ShowTrayHelp());
        help.DropDownItems.Add("ディスク読み書きアイコン", null, (_, _) => ShowDiskActivityHelp());
        help.DropDownItems.Add("更新を確認(&U)…", null, (_, _) => OpenUpdates());
        help.DropDownItems.Add(new ToolStripSeparator());
        help.DropDownItems.Add("SaruMon について", null, (_, _) => MessageBox.Show(this,
            $"SaruMon {UpdateService.CurrentVersion}\n\nインタフェースごとの通信量、TCP・UDP の監視と CSV 保存ができます。\nパケットの内容は取得しません。\n\n実行場所:\n{Environment.ProcessPath}", "SaruMon について", MessageBoxButtons.OK, MessageBoxIcon.Information));
        menu.Items.AddRange([file, help]);
        MainMenuStrip = menu;

        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 12, 24, 14) };
        var tabs = new TabControl { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var trafficPage = new TabPage("通信量") { BackColor = DashboardStyle.Canvas };
        var investigationPage = new TabPage("通信調査") { BackColor = DashboardStyle.Canvas };
        var diskPage = new TabPage("ディスク") { BackColor = DashboardStyle.Canvas };
        var tasksPage = new TabPage("タスク") { BackColor = DashboardStyle.Canvas };
        diskInvestigation = new DiskInvestigationView(settings, SaveDisplaySettings);
        overview.ReadSocketActivity = investigation.ReadSocketActivity;
        overview.ReverseDnsEnabled = settings.ReverseDnsEnabled;
        overview.ReverseDnsChanged += (_, _) =>
        {
            settings.ReverseDnsEnabled = overview.ReverseDnsEnabled;
            SaveDisplaySettings("逆引きの設定");
        };
        overview.ResetRequested += (_, _) =>
        {
            sampler.Reset();
            ResetTcpIndicator();
            Poll();
            overview.ResetGraph();
        };
        investigation.ReverseDnsEnabled = settings.InvestigationReverseDnsEnabled;
        investigation.ReverseDnsChanged += (_, _) =>
        {
            settings.InvestigationReverseDnsEnabled = investigation.ReverseDnsEnabled;
            SaveDisplaySettings("通信調査の逆引き設定");
        };
        var trafficLayout = NetworkPage(adapter, adapterDetail, overview, includeOptions: true);
        trafficPage.Controls.Add(trafficLayout);
        investigationPage.Controls.Add(NetworkPage(investigationAdapter, investigationAdapterDetail, investigation));
        diskPage.Controls.Add(diskInvestigation);
        tasksPage.Controls.Add(tasks);
        tabs.TabPages.AddRange([trafficPage, investigationPage, diskPage, tasksPage]);
        tabs.SelectedIndexChanged += (_, _) =>
        {
            tasks.SetActive(tabs.SelectedTab == tasksPage && Visible);
        };
        VisibleChanged += (_, _) => tasks.SetActive(Visible && tabs.SelectedTab == tasksPage);
        body.Controls.Add(tabs);

        var options = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 154));
        options.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        options.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        var startup = new CheckBox { Text = "Windows ログイン時に起動", AutoSize = true, Anchor = AnchorStyles.Left };
        try { startup.Checked = AppSettings.StartWithWindows; }
        catch (System.Security.SecurityException) { startup.Enabled = false; }
        startup.CheckedChanged += (_, _) =>
        {
            try { AppSettings.StartWithWindows = startup.Checked; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                MessageBox.Show(this, "自動起動の設定を変更できませんでした。\n" + ex.Message, "SaruMon", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        tips.SetToolTip(startup, "次回のログインから通知領域で起動します。実行ファイルを移動した場合は設定し直してください。");
        var hide = new Button { Text = "通知領域に格納", Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 2) };
        hide.Click += (_, _) => HideToTray();
        var mainOptions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        startup.Margin = new Padding(3, 7, 15, 0);
        mainOptions.Controls.Add(startup);
        options.Controls.Add(mainOptions, 0, 0);
        options.Controls.Add(hide, 1, 0);
        unicastOnly.Checked = settings.UnicastOnlyIndicator;
        unicastOnlyMenu.Checked = settings.UnicastOnlyIndicator;
        tips.SetToolTip(unicastOnly, "ユニキャスト通信があった方向だけ棒を表示します。高さはその方向の全通信量です。\n管理者権限は不要です。");
        tcpIndicator.Checked = settings.TcpActivityIndicator;
        tcpIndicatorMenu.Checked = settings.TcpActivityIndicator;
        tips.SetToolTip(tcpIndicator, "選択した回線とPC全体のTCPで、同じ計測区間に通信が増えた方向を表示します。\nPC内のTCPと回線上のUDPが重なる場合も点灯します。管理者権限は不要です。");
        var indicatorOptions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
        indicatorOptions.Controls.AddRange([unicastOnly, tcpIndicator]);
        options.Controls.Add(indicatorOptions, 0, 1);
        options.SetColumnSpan(indicatorOptions, 2);
        trafficLayout.Controls.Add(options, 0, 2);
        footer.Text = "1秒ごとに更新 · × を押しても監視を続けます";
        footer.Dock = DockStyle.Fill;
        footer.TextAlign = ContentAlignment.MiddleLeft;
        trafficLayout.Controls.Add(footer, 0, 3);
        Controls.Add(body);
        Controls.Add(menu);

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("SaruMon を開く", null, (_, _) => ShowFromTray());
        trayMenu.Items.Add(unicastOnlyMenu);
        trayMenu.Items.Add(tcpIndicatorMenu);
        trayMenu.Items.Add(tcpOnlyMenu);
        tray = new NotifyIcon { Icon = icons.Idle, Text = "SaruMon", ContextMenuStrip = trayMenu, Visible = true };
        systemTray = new NotifyIcon
        {
            Icon = systemIcons.GetIcon(null, null, null),
            Text = "SaruMon · CPU・周波数・メモリを計測中",
            ContextMenuStrip = trayMenu,
            Visible = true
        };
        diskTray = new DiskTrayIndicator(trayMenu, settings, SaveDisplaySettings, ShowFromTray);
        trayMenu.Items.Add("アイコンを常に表示するには", null, (_, _) => { ShowFromTray(); ShowTrayHelp(); });
        trayMenu.Items.Add("更新を確認…", null, (_, _) => { ShowFromTray(); OpenUpdates(); });
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("終了", null, (_, _) => RequestExit());
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
        systemTray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
        unicastOnly.CheckedChanged += (_, _) => SetUnicastOnlyIndicator(unicastOnly.Checked);
        unicastOnlyMenu.CheckedChanged += (_, _) => SetUnicastOnlyIndicator(unicastOnlyMenu.Checked);
        tcpIndicator.CheckedChanged += (_, _) => SetTcpActivityIndicator(tcpIndicator.Checked);
        tcpIndicatorMenu.CheckedChanged += (_, _) => SetTcpActivityIndicator(tcpIndicatorMenu.Checked);
        tcpOnlyMenu.Click += async (_, _) => await SetTcpOnlyModeAsync(!tcpOnlyMode);
        adapter.SelectedIndexChanged += (_, _) => SelectAdapter(adapter);
        investigationAdapter.SelectedIndexChanged += (_, _) => SelectAdapter(investigationAdapter);
        RefreshAdapters();
        timer.Tick += async (_, _) =>
        {
            Poll();
            UpdateSystemIndicator();
            await diskTray.UpdateAsync();
        };
        timer.Start();
        Poll();
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) Hide(); };
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (startHidden) Hide();
    }

    private static ComboBox AdapterCombo() => new() { DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 12,
        Dock = DockStyle.Fill, AccessibleName = "監視するインタフェース" };

    private TableLayoutPanel NetworkPage(ComboBox selector, Label detail, Control content, bool includeOptions = false)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = includeOptions ? 4 : 2 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        if (includeOptions)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        }
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(10, 3, 4, 1) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 94));
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.Controls.Add(new Label { Text = "監視するインタフェース", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 0, 12, 0) }, 0, 0);
        heading.Controls.Add(detail, 1, 0);
        header.Controls.Add(heading, 0, 0);
        header.SetColumnSpan(heading, 2);
        header.Controls.Add(selector, 0, 1);
        var refresh = new Button { Text = "再読み込み", Dock = DockStyle.Fill, Margin = new Padding(6, 0, 0, 3) };
        refresh.Click += (_, _) => RefreshAdapters();
        header.Controls.Add(refresh, 1, 1);
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(content, 0, 1);
        return layout;
    }

    private void RefreshAdapters()
    {
        if (adapter.DroppedDown || investigationAdapter.DroppedDown) return;
        var selectedId = selectedAdapter?.Id ?? settings.InterfaceId;
        try
        {
            var available = TrafficNetwork.GetInterfaces();
            var choices = available.Select(item => new AdapterChoice(item.Id, item.ToString(), item)).ToList();
            if (selectedId is not null && choices.All(x => x.Id != selectedId))
                choices.Add(new AdapterChoice(selectedId, "前回のインタフェース（見つかりません）", null));
            var index = selectedId is null ? (choices.Count > 0 ? 0 : -1) : choices.FindIndex(x => x.Id == selectedId);
            refreshing = true;
            foreach (var selector in new[] { adapter, investigationAdapter })
            {
                selector.BeginUpdate();
                try
                {
                    selector.Items.Clear();
                    selector.Items.AddRange(choices.ToArray());
                    selector.SelectedIndex = index;
                }
                finally { selector.EndUpdate(); }
            }
            selectedAdapter = index < 0 ? null : choices[index];
            UpdateAdapterDetail();
        }
        catch (NetworkInformationException ex)
        {
            footer.Text = "インタフェースの取得に失敗: " + ex.Message;
        }
        finally { refreshing = false; }
        if (settings.InterfaceId == null && selectedAdapter is not null)
        {
            settings.InterfaceId = selectedAdapter.Id;
            SaveDisplaySettings("インタフェースの選択");
        }
    }

    private void SelectAdapter(ComboBox selector)
    {
        if (refreshing || selector.SelectedItem is not AdapterChoice selected || selected.Id == selectedAdapter?.Id) return;
        refreshing = true;
        try { (selector == adapter ? investigationAdapter : adapter).SelectedItem = selected; }
        finally { refreshing = false; }
        selectedAdapter = selected;
        settings.InterfaceId = selected.Id;
        sampler.Reset();
        overview.ResetGraph();
        UpdateAdapterDetail();
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            footer.Text = "選択の保存に失敗しました。次回起動時は再選択してください。";
        }
        Poll();
    }

    private void UpdateAdapterDetail()
    {
        var choice = selectedAdapter;
        var item = choice?.Interface;
        overview.SetInterface(item);
        tcpMonitor.SetInterface(item);
        investigation.SetInterface(item);
        adapterDetail.Text = investigationAdapterDetail.Text = item is not null
            ? item.Description + "  ·  " + (item.Addresses.Count == 0 ? "IP アドレスなし" : string.Join("  /  ", item.Addresses))
            : choice is null ? "利用できるインタフェースがありません。" : "再接続を待っています。";
        tips.SetToolTip(adapterDetail, adapterDetail.Text);
        tips.SetToolTip(investigationAdapterDetail, investigationAdapterDetail.Text);
    }

    private void Poll()
    {
        if (exiting) return;
        if (++tick % 5 == 0) RefreshAdapters();
        var selected = selectedAdapter;
        var sample = selected == null ? null : sampler.Sample(TrafficNetwork.ReadCounters(selected.Id), clock.Elapsed);
        latestSample = sample;
        tcpTraffic = tcpTrafficMeter.Read(tcpMonitor.LiveTraffic);
        if (!tcpOnlyMode && settings.TcpActivityIndicator && sample?.IsAvailable == true)
            latestTcpActivity = tcpIndicatorSampler.Read(sample.HasRate);
        else if (latestTcpActivity.HasValue)
            ResetTcpIndicator();
        overview.SetSample(latestSample, addGraphSample: true);
        RenderIndicator();
    }

    private void UpdateSystemIndicator()
    {
        var cpu = cpuMeter.Read();
        var memory = MemoryUsageMeter.ReadPercentage();
        var icon = systemIcons.GetIcon(cpu.UsagePercentage, cpu.FrequencyPercentage, memory);
        if (!ReferenceEquals(systemTray.Icon, icon)) systemTray.Icon = icon;
        var frequency = cpu.FrequencyMHz is double mhz ? $"{mhz / 1000:0.00} GHz" : "取得不可";
        if (cpu.MaximumMHz is int maximum) frequency += $"（最大 {maximum / 1000d:0.00} GHz）";
        var tooltip = $"SaruMon · CPU {Usage(cpu.UsagePercentage)} / 周波数 {frequency} / メモリ {Usage(memory)}";
        if (systemTray.Text != tooltip) systemTray.Text = tooltip;

        static string Usage(int? value) => value.HasValue ? $"{value.Value}%" : "取得不可";
    }

    private async Task SetTcpOnlyModeAsync(bool enabled)
    {
        if (changingTcpMode || shuttingDown || enabled == tcpOnlyMode) return;
        changingTcpMode = true;
        tcpOnlyMode = enabled;
        tcpOnlyMenu.Checked = enabled;
        tcpOnlyMenu.Enabled = false;
        unicastOnly.Enabled = unicastOnlyMenu.Enabled = tcpIndicator.Enabled = tcpIndicatorMenu.Enabled = !enabled;
        ResetTcpIndicator();
        tcpTraffic = tcpTrafficMeter.Read(null);
        RenderIndicator();
        try
        {
            if (enabled) await tcpMonitor.StartForTrafficDisplayAsync();
            else await tcpMonitor.StopForTrafficDisplayAsync();
        }
        finally
        {
            changingTcpMode = false;
            if (!IsDisposed && !shuttingDown)
            {
                tcpOnlyMenu.Enabled = true;
                var error = tcpMonitor.MonitorError;
                if (error is not null) footer.Text = error;
                RenderIndicator();
            }
        }
    }

    private void SetUnicastOnlyIndicator(bool enabled)
    {
        if (settings.UnicastOnlyIndicator == enabled) return;
        settings.UnicastOnlyIndicator = enabled;
        unicastOnly.Checked = enabled;
        unicastOnlyMenu.Checked = enabled;
        // Reuse the last interval: switching display mode neither polls nor resets totals.
        SaveIndicatorSettings();
    }

    private void SetTcpActivityIndicator(bool enabled)
    {
        if (settings.TcpActivityIndicator == enabled) return;
        settings.TcpActivityIndicator = enabled;
        tcpIndicator.Checked = enabled;
        tcpIndicatorMenu.Checked = enabled;
        ResetTcpIndicator();
        SaveIndicatorSettings();
    }

    private void ResetTcpIndicator()
    {
        latestTcpActivity = null;
        tcpIndicatorSampler.Reset();
    }

    private void SaveIndicatorSettings()
    {
        RenderIndicator();
        SaveDisplaySettings("アイコンの設定");
    }

    private void SaveDisplaySettings(string description)
    {
        try { settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            footer.Text = $"{description}を保存できませんでした。次回起動時は再設定してください。";
        }
    }

    private void RenderIndicator()
    {
        var sample = latestSample;
        var onlyUnicast = !tcpOnlyMode && settings.UnicastOnlyIndicator;
        var useTcp = !tcpOnlyMode && settings.TcpActivityIndicator;
        var receiving = tcpOnlyMode ? tcpTraffic?.DownloadBytesPerSecond > 0 : onlyUnicast ? sample?.IsUnicastReceiving == true : sample?.IsReceiving == true;
        var sending = tcpOnlyMode ? tcpTraffic?.UploadBytesPerSecond > 0 : onlyUnicast ? sample?.IsUnicastSending == true : sample?.IsSending == true;
        if (useTcp)
        {
            receiving &= latestTcpActivity?.IsReceiving == true;
            sending &= latestTcpActivity?.IsSending == true;
        }
        var state = sample?.IsAvailable != true ? TrafficState.Offline :
            receiving && sending ? TrafficState.Both :
            receiving ? TrafficState.Receiving : sending ? TrafficState.Sending : TrafficState.Idle;
        var status = state switch { TrafficState.Receiving => "受信中", TrafficState.Sending => "送信中", TrafficState.Both => "送受信中", TrafficState.Offline => "未接続", _ => "待機中" };
        if (onlyUnicast && sample?.IsAvailable == true)
        {
            if (sample.ReceivedUnicastDelta is null && sample.SentUnicastDelta is null) status = "判定不可";
            else if (sample.ReceivedUnicastDelta is null || sample.SentUnicastDelta is null) status += "（一部判定不可）";
        }
        if (useTcp && sample?.IsAvailable == true)
        {
            if (latestTcpActivity is null) status = "計測待ち";
            else if (!latestTcpActivity.Value.IsAvailable) status = "TCP統計なし";
        }
        if (tcpOnlyMode && sample?.IsAvailable == true)
        {
            if (tcpTraffic is null) status = changingTcpMode ? "管理者確認中" : tcpMonitor.IsMonitorRunning ? "計測待ち" : "観測停止中";
            else if (tcpTraffic.Incomplete) status += "（一部未計測）";
        }
        var mode = tcpOnlyMode ? "TCP観測" : useTcp ? (onlyUnicast ? "TCP目安・ユニキャスト" : "TCP目安") : (onlyUnicast ? "ユニキャスト" : "全通信");
        var download = tcpOnlyMode ? tcpTraffic?.DownloadBytesPerSecond : sample?.HasRate == true ? sample.DownloadBytesPerSecond : null;
        var upload = tcpOnlyMode ? tcpTraffic?.UploadBytesPerSecond : sample?.HasRate == true ? sample.UploadBytesPerSecond : null;
        var trafficIcon = icons.GetIcon(sample?.IsAvailable == true, receiving ? download.GetValueOrDefault() : 0,
            sending ? upload.GetValueOrDefault() : 0);
        // Icons are cached. Avoid repeated shell/window notifications while the state is unchanged.
        if (!ReferenceEquals(tray.Icon, trafficIcon)) tray.Icon = trafficIcon;
        if (!ReferenceEquals(Icon, trafficIcon)) Icon = trafficIcon;
        var name = selectedAdapter?.Interface?.Name ?? "未選択";
        const int tooltipLimit = 63;
        const string namedTitle = "SaruMon · ";
        var scope = tcpOnlyMode ? "TCP" : "全体";
        var rates = $"{scope} ↓ {TrafficOverview.Rate(download)} ↑ {TrafficOverview.Rate(upload)}";
        var details = $"{rates}\n棒: {mode} · {status}";
        var nameBudget = Math.Min(10, tooltipLimit - namedTitle.Length - details.Length - 1);
        var title = nameBudget < 1 ? "SaruMon" : namedTitle + (name.Length <= nameBudget ? name : name[..(nameBudget - 1)] + "…");
        var tooltip = $"{title}\n{details}";
        if (tooltip.Length > tooltipLimit) tooltip = $"SaruMon\n{rates}\n{status}";
        if (tooltip.Length > tooltipLimit) tooltip = tooltip[..tooltipLimit];
        if (tray.Text != tooltip) tray.Text = tooltip;
    }

    public void ShowFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        BringToFront();
    }

    private void HideToTray()
    {
        Hide();
        if (notified) return;
        notified = true;
        tray.ShowBalloonTip(2500, "SaruMon は監視を続けています", "アイコンが隠れている場合は、タスクバーの ∧ を開き、SaruMon を時計の近くへドラッグしてください。", ToolTipIcon.Info);
    }

    private void OpenUpdates()
    {
        using var dialog = new UpdateDialog(RequestExit);
        dialog.ShowDialog(this);
    }

    private void ShowTrayHelp() => MessageBox.Show(this,
        "1. タスクバー右端の ∧（隠れているアイコン）を開きます。\n2. SaruMon の通信量、CPU・メモリ、ディスク読み書きのアイコンを、時計の近くの通知領域へドラッグします。\n\n上の青い棒は CPU 使用率、中央のシアンは CPU の動作周波数、下の黒い棒は物理メモリの使用率です。\nCPU 使用率は直近約4秒の平均です。動作周波数は、ファームウェアが報告する最大周波数で棒がいっぱいになります。\nマウスを重ねると使用率と現在・最大周波数を確認できます。\n\nWindows の「タスクバーの設定 → その他のシステム トレイ アイコン」からも表示を選べます。同名の項目が複数ある場合は、現在表示されているアイコンを直接ドラッグしてください。\n\nスタートアップ登録は、ログイン時にアプリを起動する設定です。アイコンを常に表示する設定とは別です。",
        "SaruMon アイコンを常に表示する", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void ShowDiskActivityHelp() => MessageBox.Show(this,
        "左の紫の棒は読み込みで、上から下へ伸びます。右のオレンジの棒は書き込みで、下から上へ伸びます。\n"
        + "棒は約1秒ごとに更新します。灰色の印は取得不可を表します。マウスを重ねると、ディスク名と両方の速度（MB/s）が分かります。\n\n"
        + "通知領域の右クリックメニューの「表示するディスク」で対象を選べます。初期設定の「Windows のディスク（自動）」は、Windows が入っている物理ディスクを表示します。\n"
        + "「ディスク読み書きを表示」のチェックを外すと、アイコンを隠して計測を止めます。設定は次回起動時にも引き継ぎます。\n\n"
        + "「ディスク」タブでは、対象を選んで「記録開始（管理者）」を押すと、読み書きをタスク別に集計できます。停止後も全件CSVで保存できます。",
        "SaruMon ディスク読み書きアイコン", MessageBoxButtons.OK, MessageBoxIcon.Information);

    private void ShowHelp() => MessageBox.Show(this,
        "1. 監視するインタフェースを選択します。\n2. 通知領域に格納すると、白地の棒グラフで通信量を確認できます。\n\n左の緑は受信で、上から下へ伸びます。右の赤は送信で、下から上へ伸びます。\n1秒ごとに、通信量に応じて1ピクセル刻みで伸びます。約8.2 kbps以下の通信は1ピクセル、約134.2 Mbps以上は最大の高さです。\n通信がない方向の棒は消え、未接続はオレンジの × です。\n「ユニキャスト通信だけで棒を表示」をオンにすると、ユニキャスト通信があった方向だけ棒を表示します。高さはその方向の全通信量です。\n管理者権限は不要で、TCP・UDPとLAN内の個別通信を含みます。設定は次回起動時も引き継ぎます。\n「TCP通信の目安で棒を表示」では、選択した回線とPC全体のTCPで同じ区間に通信が増えた方向を表示します。高さはその方向の全通信量です。\nPC内や別回線のTCPが選択回線のUDPと重なると点灯する場合があります。管理者権限は不要です。\n通知領域メニューの「通知領域をTCP通信だけにする（管理者権限）」をオンにすると、選択インタフェースのTCPの棒と速度を通知領域に表示します。\nPC内で完結する通信は除きます。TCP観測は起動時にオフです。\n「通信量」タブには、回線全体の速度・合計・直近5分のグラフと、現在のTCP接続を表示します。\n通常権限で「アプリ別」にTCP接続とUDPのローカルIP・ポート・PIDを表示します。UDPの宛先IP・ポートは「通信調査」で確認できます。\n「DNSで逆引き」をオンにすると、TCP宛先IPに取得できたホスト名を添えます。\n速度はビット毎秒（bps、kbps、Mbpsなど）で表示します。合計の単位はバイトです。\n合計は現在のインタフェースを選択してからの通信量です。\n\n「通信調査」タブの「記録開始（管理者）」でTCP・UDP通信を記録します。\n「アプリ別」または「宛先別」でまとめ、同じIPへの通信の内訳を確認できます。\n「DNSで逆引き」をオンにすると、TCP・UDPの宛先IPにホスト名を添えます。\n上りはTCPとUDPの合計、下りはTCPの観測量です。\n停止後も「調査レポート…」でMarkdown、「全件CSV…」で集計を保存できます。\n\n「タスク」タブで実行中のプロセス、CPU使用率、メモリ、親プロセスなどを確認できます。列見出しで並べ替えられます。\n「通信量」「通信調査」「ディスク」「タスク」の一覧で行を右クリックすると、表示内容を列名付きでコピーしたり、タスクの終了を要求したりできます。強制終了は対象のPIDを確認してから実行します。\n\nアイコンが隠れている場合は、タスクバー右端の ∧ を開き、SaruMon を時計の近くへドラッグしてください。\nアイコンのクリック、または SaruMon の再起動で画面が開きます。\n終了するには、メニューの「終了」を選びます。\n\n更新は「ヘルプ → 更新を確認」から実行できます。",
        "SaruMon の使い方", MessageBoxButtons.OK, MessageBoxIcon.Information);

    public async void RequestExit()
    {
        if (shuttingDown) return;
        shuttingDown = true;
        timer.Stop();
        Enabled = false;
        try
        {
            await diskInvestigation.ShutdownAsync();
            await tcpMonitor.ShutdownAsync();
            await investigation.ShutdownAsync();
        }
        catch (Exception ex)
        {
            shuttingDown = false;
            Enabled = true;
            timer.Start();
            MessageBox.Show(this, "通信監視の終了を確認できませんでした。\n" + ex.Message,
                "SaruMon", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        exiting = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Stop(); timer.Dispose();
            diskTray.Dispose();
            tray.Visible = false;
            systemTray.Visible = false;
            var trayMenu = tray.ContextMenuStrip;
            systemTray.Dispose();
            tray.Dispose();
            trayMenu?.Dispose();
            cpuMeter.Dispose();
            systemIcons.Dispose();
            tcpMonitor.Dispose();
            tips.Dispose();
            icons.Dispose();
        }
        base.Dispose(disposing);
    }

    internal static string FormatBitRate(double bytesPerSecond)
    {
        var bits = bytesPerSecond * 8;
        var unit = 0;
        while (bits >= 1000 && unit < BitRateUnits.Length - 1)
        {
            bits /= 1000;
            unit++;
        }
        return bits.ToString(unit == 0 ? "0" : "0.#", System.Globalization.CultureInfo.CurrentCulture) + " " + BitRateUnits[unit];
    }

    internal static string FormatBytes(double bytes, bool compact = false)
    {
        var unit = 0;
        while (bytes >= 1024 && unit < ByteUnits.Length - 1) { bytes /= 1024; unit++; }
        var format = unit == 0 || compact && bytes >= 10 ? "0" : compact ? "0.#" : "0.0";
        return bytes.ToString(format, System.Globalization.CultureInfo.CurrentCulture) + (compact ? "" : " ") + ByteUnits[unit];
    }

    private static Label DetailLabel() => new() { AutoSize = true, ForeColor = Color.FromArgb(104, 116, 134), Font = new Font("Yu Gothic UI", 9), Margin = Padding.Empty };

    private sealed record AdapterChoice(string Id, string Display, TrafficInterface? Interface)
    {
        public override string ToString() => Display;
    }
}
