using System.Globalization;
using System.Text;
using SaruMon.Monitoring;
using static SaruMon.DashboardStyle;

namespace SaruMon;

internal sealed class DiskInvestigationView : UserControl
{
    private readonly AppSettings settings;
    private readonly Action<string> saveSetting;
    private readonly TrafficMonitorClient client = new(MonitoringMode.Disk);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly ComboBox disks = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "記録する物理ディスク" };
    private readonly Button reload = ActionButton("再読み込み");
    private readonly Button start = ActionButton("記録開始（管理者）", accent: true);
    private readonly Button stop = ActionButton("停止");
    private readonly Button reset = ActionButton("リセット");
    private readonly Button csv = ActionButton("全件CSV…");
    private readonly Button[] sorts = [ActionButton("最新"), ActionButton("読み込み"), ActionButton("書き込み")];
    private readonly Label status = Caption();
    private readonly TextBox details = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical, BackColor = Surface, ForeColor = Ink, AccessibleName = "選択したタスクの内訳" };
    private readonly TrafficGraph graph = new("ディスク速度", Rate, DiskActivityIcons.ReadColor, DiskActivityIcons.WriteColor)
        { Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 4) };
    private readonly ResultGrid grid = new("ディスクのタスク別集計", ("アプリ", 112), ("PID", 53), ("読込合計", 91), ("書込合計", 91), ("最終観測", 81));
    private DiskDevice? recordedDisk;
    private DiskInvestigationSnapshot? current, previous;
    private string? notice;
    private int sort;
    private bool scanning, busy, updating, ending, stopPending, interrupted, resourcesDisposed;

    internal DiskInvestigationView(AppSettings settings, Action<string> saveSetting)
    {
        this.settings = settings;
        this.saveSetting = saveSetting;
        Dock = DockStyle.Fill;
        BackColor = Canvas;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(10, 5, 10, 7) };
        foreach (var height in new[] { 24, 34, 34, 25, 94, 32 }) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(Caption("記録する物理ディスク"), 0, 0);
        var selector = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        selector.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        selector.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 126));
        selector.Controls.Add(disks, 0, 0);
        reload.Dock = DockStyle.Fill;
        selector.Controls.Add(reload, 1, 0);
        layout.Controls.Add(selector, 0, 1);
        layout.Controls.Add(Strip(start, stop, reset, csv), 0, 2);
        layout.Controls.Add(status, 0, 3);
        layout.Controls.Add(graph, 0, 4);
        var read = Caption("読み込み"); read.ForeColor = DiskActivityIcons.ReadColor;
        var write = Caption("書き込み"); write.ForeColor = DiskActivityIcons.WriteColor;
        layout.Controls.Add(Strip([Caption("並べ替え　"), .. sorts, read, write]), 0, 5);
        var tables = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        tables.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 61));
        tables.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 39));
        tables.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        tables.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        tables.Controls.Add(Caption("タスクの集計"), 0, 0);
        tables.Controls.Add(Caption("選択したタスクの内訳"), 1, 0);
        tables.Controls.Add(grid.Control, 0, 1);
        tables.Controls.Add(details, 1, 1);
        layout.Controls.Add(tables, 0, 6);
        Controls.Add(layout);

        for (var i = 0; i < sorts.Length; i++)
        {
            var index = i;
            sorts[i].Click += (_, _) => { sort = index; RenderRows(); };
        }
        disks.SelectedIndexChanged += (_, _) =>
        {
            if (updating || disks.SelectedItem is not DiskChoice choice) return;
            settings.DiskInvestigationInstance = choice.Instance;
            saveSetting("ディスク調査の対象");
            RenderStatus();
        };
        reload.Click += async (_, _) => await RefreshDisksAsync();
        start.Click += async (_, _) => await StartAsync();
        stop.Click += async (_, _) => await StopAsync();
        reset.Click += async (_, _) => await ResetAsync();
        csv.Click += async (_, _) => await SaveAsync();
        grid.Control.CurrentCellChanged += (_, _) => { if (!updating) RenderDetail(); };
        ProcessContextMenu.Attach(grid, value => value is DiskTaskRow row ? [new ProcessTarget(row.Process, row.Name)] : []);
        timer.Tick += (_, _) => ReadSnapshot();
        VisibleChanged += async (_, _) =>
        {
            if (!Visible || ending || IsDisposed || Disposing) return;
            RenderRows();
            await RefreshDisksAsync();
        };
        RenderRows();
        RenderStatus();
    }

    private static Task<DiskDevice[]> ReadDisksAsync() => Task.Run(() =>
    {
        using var meter = new DiskActivityMeter();
        return meter.Enumerate().Where(disk => disk.Number != int.MaxValue).ToArray();
    });

    private async Task RefreshDisksAsync()
    {
        if (scanning || busy || ending || client.IsRunning || stopPending) return;
        scanning = true;
        RenderStatus();
        try
        {
            var available = await ReadDisksAsync();
            if (!ending && !IsDisposed) SetDevices(available);
        }
        finally
        {
            scanning = false;
            if (!ending && !IsDisposed) RenderStatus();
        }
    }

    private void SetDevices(DiskDevice[] available)
    {
        var saved = settings.DiskInvestigationInstance;
        var systemDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\', '/');
        updating = true;
        disks.BeginUpdate();
        try
        {
            disks.Items.Clear();
            disks.Items.Add(new DiskChoice(null, DiskDevice.Select(available, null, systemDrive), "Windows のディスク（自動）"));
            foreach (var disk in available) disks.Items.Add(new DiskChoice(disk.Instance, disk, disk.Label));
            var index = disks.Items.Cast<DiskChoice>().ToList().FindIndex(choice => string.Equals(choice.Instance, saved, StringComparison.OrdinalIgnoreCase));
            if (index < 0) index = disks.Items.Add(new DiskChoice(saved, null, $"前回のディスク（{saved}・見つかりません）"));
            disks.SelectedIndex = index;
        }
        finally { disks.EndUpdate(); updating = false; }
    }

    private async Task StartAsync()
    {
        if (busy || scanning || ending || client.IsRunning || stopPending) return;
        busy = true;
        notice = "対象ディスクを確認しています…";
        RenderStatus();
        try
        {
            var available = await ReadDisksAsync();
            if (ending || IsDisposed) return;
            SetDevices(available);
            if (disks.SelectedItem is not DiskChoice { Device: { } target })
            {
                notice = "利用できる物理ディスクを選んでください。";
                return;
            }
            notice = "管理者承認を待っています…";
            RenderStatus();
            await client.StartDiskAsync(target.Number, CancellationToken.None);
            if (ending || IsDisposed) return;
            recordedDisk = target;
            interrupted = false;
            notice = null;
            ClearRows();
            timer.Start();
        }
        catch (InvalidOperationException ex) { notice = client.Error ?? ex.Message; }
        finally
        {
            busy = false;
            if (!ending && !IsDisposed) RenderStatus();
        }
    }

    private async Task StopAsync()
    {
        if (busy || ending) return;
        busy = true;
        timer.Stop();
        notice = "最後の集計を取得しています…";
        RenderStatus();
        try { await client.StopAsync(); stopPending = false; notice = null; }
        catch (InvalidOperationException ex) { stopPending = true; interrupted = true; notice = ex.Message; }
        finally
        {
            busy = false;
            if (!ending && !IsDisposed) ReadSnapshot();
        }
    }

    private async Task ResetAsync()
    {
        if (busy || stopPending || ending) return;
        busy = true;
        timer.Stop();
        notice = "集計をリセットしています…";
        RenderStatus();
        try
        {
            var running = client.IsRunning;
            await client.ResetLogAsync(CancellationToken.None);
            if (ending || IsDisposed) return;
            if (!running) recordedDisk = null;
            interrupted = false;
            notice = null;
            ClearRows();
            if (client.IsRunning) timer.Start();
            ReadSnapshot();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
        {
            interrupted = true;
            notice = "リセットを確認できませんでした。 " + TrafficMonitorClient.FriendlyError(ex);
            try { await client.StopAsync(); }
            catch (InvalidOperationException stopError) { stopPending = true; notice += " " + stopError.Message; }
        }
        finally
        {
            busy = false;
            if (!ending && !IsDisposed) RenderStatus();
        }
    }

    private void ClearRows()
    {
        current = previous = null;
        graph.Reset();
        RenderRows();
    }

    private void ReadSnapshot()
    {
        if (ending || IsDisposed) return;
        var next = client.DiskSnapshot;
        var changed = next is not null && !ReferenceEquals(next, current);
        if (changed)
        {
            previous = current;
            current = next;
            var elapsed = IntervalSeconds;
            if (elapsed > 0)
            {
                var totals = next!.Totals;
                var prior = previous?.Totals;
                var slots = Math.Round(Math.Min(300, elapsed));
                for (var slot = 1; slot < slots; slot++) graph.Add(0, 0);
                graph.Add(DeltaRate(totals.ReadBytes, prior?.ReadBytes ?? 0, elapsed), DeltaRate(totals.WrittenBytes, prior?.WrittenBytes ?? 0, elapsed));
            }
        }
        if (!client.IsRunning && !busy)
        {
            timer.Stop();
            if (client.Error is not null) interrupted = true;
        }
        if (Visible && changed) RenderRows();
        else if (Visible && !client.IsRunning) RenderDetail();
        RenderStatus();
    }

    private double IntervalSeconds => ((current?.Totals.ElapsedTicks ?? 0) - (previous?.Totals.ElapsedTicks ?? 0)) / (double)TimeSpan.TicksPerSecond;

    private void RenderRows()
    {
        for (var i = 0; i < sorts.Length; i++) sorts[i].BackColor = i == sort ? Selected : Surface;
        var rows = current?.Rows ?? [];
        var ordered = sort switch
        {
            1 => rows.OrderByDescending(row => row.ReadBytes),
            2 => rows.OrderByDescending(row => row.WrittenBytes),
            _ => rows.OrderByDescending(row => row.LastSeen)
        };
        updating = true;
        try
        {
            grid.Set(ordered.ThenByDescending(row => row.LastSeen).ThenBy(row => row.Process.Pid).ThenBy(row => row.Process.StartedUtcTicks)
                .Select(row => new ResultRow(row.Process, row, [row.Name, Pid(row), MainForm.FormatBytes(row.ReadBytes, compact: true),
                    MainForm.FormatBytes(row.WrittenBytes, compact: true), row.LastSeen.ToLocalTime().ToString("HH:mm:ss")])).ToArray());
        }
        finally { updating = false; }
        RenderDetail();
    }

    private void RenderDetail()
    {
        if (grid.Selected?.Value is not DiskTaskRow row) { details.Clear(); return; }
        var prior = previous?.Rows.FirstOrDefault(item => item.Process == row.Process);
        var elapsed = client.IsRunning ? IntervalSeconds : 0;
        var read = elapsed > 0 ? Rate(DeltaRate(row.ReadBytes, prior?.ReadBytes ?? 0, elapsed)) : "—";
        var write = elapsed > 0 ? Rate(DeltaRate(row.WrittenBytes, prior?.WrittenBytes ?? 0, elapsed)) : "—";
        var text = $"{row.Name} · PID {Pid(row)}\r\n\r\n実行ファイル\r\n{row.Path ?? "取得不可"}\r\n\r\n"
            + $"読み込み {read}\r\n書き込み {write}\r\n\r\n初回観測 {LocalTime(row.FirstSeen)}\r\n最終観測 {LocalTime(row.LastSeen)}";
        if (details.Text != text) details.Text = text;
    }

    private void RenderStatus()
    {
        var running = client.IsRunning;
        var canSelect = !running && !busy && !scanning && !stopPending && !ending;
        disks.Enabled = reload.Enabled = canSelect;
        start.Enabled = canSelect && disks.SelectedItem is DiskChoice { Device: not null };
        stop.Enabled = !busy && (running || stopPending);
        reset.Enabled = !busy && !stopPending && recordedDisk is not null;
        csv.Enabled = !busy && recordedDisk is not null && current is not null;
        var label = recordedDisk?.Label ?? (disks.SelectedItem as DiskChoice)?.Device?.Label;
        var state = running ? "記録中" : recordedDisk is not null ? "停止中" : "未記録";
        var selectionHint = scanning ? "ディスクを読み込んでいます…" : canSelect && !start.Enabled ? "物理ディスクを選択してください" : null;
        status.Text = string.Join(" · ", new[] { state, label, current is null ? null : $"{current.Rows.Count:N0} 件",
            current?.Incomplete == true || interrupted ? "部分記録" : null, notice ?? client.Error ?? selectionHint }.Where(text => !string.IsNullOrEmpty(text)));
        status.ForeColor = current?.Incomplete == true || interrupted ? Warning : Muted;
    }

    private async Task SaveAsync()
    {
        if (current is null || recordedDisk is null) return;
        using var dialog = new SaveFileDialog { Filter = "CSV ファイル (*.csv)|*.csv", DefaultExt = "csv", AddExtension = true,
            FileName = $"SaruMon-ディスク-{DateTime.Now:yyyyMMdd-HHmmss}.csv" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (current is not { } snapshot || recordedDisk is not { } disk) return;
        var partial = interrupted;
        var path = dialog.FileName;
        try { await Task.Run(() => SaveCsv(path, disk, snapshot, partial)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MessageBox.Show(this, ex.Message, "保存できませんでした", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    internal static void SaveCsv(string path, DiskDevice disk, DiskInvestigationSnapshot snapshot, bool interrupted = false) =>
        ConnectionLogExporter.WriteAtomically(path, writer =>
        {
            Write("ディスク", "記録状態", "未記録イベント（判明分）", "アプリ", "PID", "プロセス起動UTC", "実行ファイル",
                "読み込みバイト", "書き込みバイト", "初回観測", "最終観測");
            var metadata = new[] { disk.Label, snapshot.Incomplete || interrupted ? "部分記録" : "観測範囲内で集計", Number(snapshot.DroppedEvents) };
            if (snapshot.Rows.Count == 0) Write([.. metadata, "", "", "", "", "", "", "", ""]);
            foreach (var row in snapshot.Rows.OrderByDescending(row => row.LastSeen))
                Write([.. metadata, row.Name, row.Process.Pid > 0 ? Number(row.Process.Pid) : "",
                    row.Process.StartedUtcTicks > 0 ? new DateTimeOffset(row.Process.StartedUtcTicks, TimeSpan.Zero).ToString("O") : "",
                    row.Path ?? "", Number(row.ReadBytes), Number(row.WrittenBytes), row.FirstSeen.ToString("O"), row.LastSeen.ToString("O")]);

            void Write(params string[] cells) => writer.WriteLine(string.Join(",", cells.Select(ConnectionLogExporter.Escape)));
        }, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    internal async Task ShutdownAsync()
    {
        ending = true;
        timer.Stop();
        try { await client.StopAsync(); }
        finally
        {
            if (!resourcesDisposed)
            {
                ending = false;
                ReadSnapshot();
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !resourcesDisposed)
        {
            resourcesDisposed = true;
            ending = true;
            timer.Dispose();
            _ = DisposeClientAsync();
        }
        base.Dispose(disposing);
    }

    private async Task DisposeClientAsync()
    {
        try { await client.DisposeAsync(); }
        catch (InvalidOperationException) { /* ShutdownAsync reports stop failures before the window closes. */ }
    }

    private static string Pid(DiskTaskRow row) => row.Process.Pid > 0 ? Number(row.Process.Pid) : "—";
    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string LocalTime(DateTimeOffset time) => time.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss");
    private static double DeltaRate(long count, long prior, double seconds) => Math.Max(0, count - prior) / seconds;
    private static string Rate(double bytes) => bytes is > 0 and < 10_000 ? "<0.01 MB/s" : $"{bytes / 1_000_000:0.##} MB/s";

    private sealed record DiskChoice(string? Instance, DiskDevice? Device, string Label)
    {
        public override string ToString() => Label;
    }
}
