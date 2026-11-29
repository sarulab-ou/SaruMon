using System.Globalization;
using SaruMon.Monitoring;

namespace SaruMon;

internal sealed class DiskTrayIndicator : IDisposable
{
    private const int TooltipLimit = 63;
    private readonly AppSettings settings;
    private readonly Action<string> saveSettings;
    private readonly IDiskActivityMeter meter;
    private readonly DiskActivityIcons icons;
    private readonly NotifyIcon tray;
    private readonly ToolStripMenuItem showOption = new("ディスク読み書きを表示") { CheckOnClick = true };
    private readonly ToolStripMenuItem diskMenu = new("表示するディスク");
    private readonly string? systemDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\', '/');
    private DiskDevice[] disks = [];
    private DiskDevice? displayedDisk;
    private Task<Update>? worker;
    private bool scanRequested = true;
    private bool resetRequested;
    private bool disposed;
    private int revision;

    internal DiskTrayIndicator(ContextMenuStrip menu, AppSettings settings, Action<string> saveSettings, Action showWindow,
        IDiskActivityMeter? meter = null, bool showTray = true)
    {
        this.settings = settings;
        this.saveSettings = saveSettings;
        this.meter = meter ?? new DiskActivityMeter();
        icons = new DiskActivityIcons(SystemInformation.SmallIconSize.Width);
        showOption.Checked = settings.ShowDiskActivity;
        tray = new NotifyIcon { ContextMenuStrip = menu };
        Render(null, new(null, null, Initializing: true));
        tray.Visible = showTray && settings.ShowDiskActivity;
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) showWindow(); };
        showOption.Click += async (_, _) =>
        {
            settings.ShowDiskActivity = showOption.Checked;
            if (settings.ShowDiskActivity) scanRequested = true;
            ResetDisplay();
            tray.Visible = showTray && settings.ShowDiskActivity;
            saveSettings("ディスク読み書きの表示");
            await UpdateAsync(sample: false);
        };
        diskMenu.DropDownOpening += async (_, _) =>
        {
            scanRequested = true;
            await UpdateAsync(sample: false);
        };
        RebuildChoices();
        menu.Items.Add(showOption);
        menu.Items.Add(diskMenu);
    }

    internal async Task UpdateAsync(bool sample = true)
    {
        if (disposed || worker is not null) return;
        do
        {
            var scan = scanRequested;
            var reset = resetRequested;
            var enabled = settings.ShowDiskActivity;
            var saved = settings.DiskActivityInstance;
            var previous = disks;
            var target = DiskDevice.Select(previous, saved, systemDrive);
            if (!scan && !reset && !(sample && enabled && target is not null)) return;
            scanRequested = resetRequested = false;
            var requested = revision;
            var pending = Task.Run(() =>
            {
                var available = scan ? meter.Enumerate() : previous;
                var selected = scan ? DiskDevice.Select(available, saved, systemDrive) : target;
                if (reset || !enabled || selected != target) meter.Reset();
                return new Update(available, selected, sample && enabled && selected is not null ? meter.Read(selected.Instance) : null);
            });
            worker = pending;
            try
            {
                var result = await pending;
                if (disposed) return;
                if (scan && !disks.SequenceEqual(result.Disks))
                {
                    disks = result.Disks;
                    RebuildChoices();
                }
                if (requested == revision && enabled)
                {
                    if (result.Sample is { } reading) Render(result.Target, reading);
                    else if (result.Target is null) Render(null, default);
                    else if (result.Target != displayedDisk) Render(result.Target, new(null, null, Initializing: true));
                }
            }
            finally { worker = null; }
            // Selection and visibility changes can request cleanup while a query is in flight.
            sample = false;
        } while (scanRequested || resetRequested);
    }

    private void ResetDisplay()
    {
        revision++;
        resetRequested = true;
        var target = DiskDevice.Select(disks, settings.DiskActivityInstance, systemDrive);
        Render(target, new(null, null, Initializing: target is not null || scanRequested));
        foreach (var item in diskMenu.DropDownItems.OfType<ToolStripMenuItem>())
            if (item.Enabled) item.Checked = SameInstance((string?)item.Tag, settings.DiskActivityInstance);
    }

    private void RebuildChoices()
    {
        foreach (ToolStripItem item in diskMenu.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
        AddChoice("Windows のディスク（自動）", null);
        if (disks.Length == 0) diskMenu.DropDownItems.Add(new ToolStripMenuItem("利用できるディスクがありません") { Enabled = false });
        foreach (var disk in disks) AddChoice(disk.Label, disk.Instance);
    }

    private void AddChoice(string label, string? instance)
    {
        var choice = new ToolStripMenuItem(label.Replace("&", "&&", StringComparison.Ordinal))
        {
            Tag = instance,
            Checked = SameInstance(instance, settings.DiskActivityInstance)
        };
        choice.Click += async (_, _) =>
        {
            if (SameInstance(instance, settings.DiskActivityInstance)) return;
            settings.DiskActivityInstance = instance;
            ResetDisplay();
            saveSettings("表示するディスク");
            await UpdateAsync(sample: false);
        };
        diskMenu.DropDownItems.Add(choice);
    }

    private static bool SameInstance(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private void Render(DiskDevice? target, DiskActivitySample sample)
    {
        displayedDisk = target;
        var icon = sample.Initializing ? icons.GetIcon(0, 0) : icons.GetIcon(sample.Read, sample.Write);
        if (!ReferenceEquals(tray.Icon, icon)) tray.Icon = icon;
        var label = target?.Label ?? (settings.DiskActivityInstance is { } saved ? new DiskDevice(saved).Label : "ディスク");
        var details = sample.Initializing ? "計測中" : $"読込 {Rate(sample.Read)} / 書込 {Rate(sample.Write)}";
        const string prefix = "SaruMon · ";
        const string separator = " · ";
        var labelLimit = TooltipLimit - prefix.Length - separator.Length - details.Length;
        if (label.Length > labelLimit) label = label[..(labelLimit - 1)] + "…";
        var tooltip = prefix + label + separator + details;
        if (tray.Text != tooltip) tray.Text = tooltip;
    }

    private static string Rate(double? rate)
    {
        if (rate is not double value || !double.IsFinite(value) || value < 0) return "取得不可";
        var megabytes = value / 1_000_000;
        if (megabytes is > 0 and < 0.01) return "<0.01 MB/s";
        return megabytes.ToString(megabytes >= 10_000 ? "G3" : "0.##", CultureInfo.CurrentCulture) + " MB/s";
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        tray.Visible = false;
        tray.Dispose();
        icons.Dispose();
        showOption.Dispose();
        diskMenu.Dispose();
        if (worker is null) meter.Dispose();
        else _ = worker.ContinueWith(_ => meter.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private sealed record Update(DiskDevice[] Disks, DiskDevice? Target, DiskActivitySample? Sample);
}
