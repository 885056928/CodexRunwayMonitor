using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Media;

namespace Monitor.App;

public sealed class EventViewModel : INotifyPropertyChanged
{
    public EventViewModel(ResetEvent value, TimeProvider? clock = null, AppController? controller = null)
    {
        Item = value;
        this.controller = controller;
        if (controller is not null)
        {
            RemindCommand = new RelayCommand(ExecuteRemind, CanRemind);
        }
        this.clock = clock ?? TimeProvider.System;
        OpenSourceCommand = new RelayCommand(OpenSource, CanOpenSource);
        UpdateCountdown();
    }

    #region 属性

    private static readonly Brush ScheduleAccent = new SolidColorBrush(Color.FromRgb(0xB6, 0x4A, 0x05));
    private readonly TimeProvider clock;
    private readonly AppController? controller;
    public string ReminderStatus => controller?.ReminderStatus(Item) ?? "";
    public bool ShowReminder => controller is not null;
    public ResetEvent Item { get; }
    public string Title => Describe(Item);
    public Brush Accent => AccentFor(Item);
    public string TimeText => Item.IsSchedule ? ScheduleTime(Item) : Item.EffectiveAt.HasValue ? Display.Time(Item.EffectiveAt) : "未知";
    public string TimeLabel => Item.IsSchedule ? Item.IsDeadline ? "预计最晚" : "预计时间" :
        Item.ResetType == "banked" ? "发放时间" : "实际时间";
    public string Announcement => Item.AnnouncedAt.HasValue ? Display.Time(Item.AnnouncedAt) : "未提供";
    public string Scope => $"适用套餐　{DescribeScope(Item.Plans)}　　额度窗口　{DescribeScope(Item.Windows)}";
    public string Summary => Item.Translation ?? (string.IsNullOrWhiteSpace(Item.Text) ? "来源未提供公告正文" : Item.Text);
    public bool HasOriginal => Item.Translation is not null && !string.IsNullOrWhiteSpace(Item.Text) && Item.Translation != Item.Text;
    public string Guidance => Item.IsSchedule ? "" : Item.ResetType switch
    {
        "banked" => "重置卡可留待使用，发卡本身不会刷新当前额度。",
        "global_and_banked" => "本次包含全局重置和可留待使用的重置卡。",
        _ => ""
    };
    public string Source => Item.SourceHandle is { } handle ? "@" + handle.TrimStart('@') :
        Item.SourceOrigin == "operator" ? "站点运营记录" : "来源未注明";
    public string Confidence => Item.Confidence is { } score ? $"来源置信度 {score:P0}" : "";
    public string Countdown { get; private set; } = "";
    public string LinkError { get; private set; } = "";
    public bool HasSource => CanOpenSource();
    public event PropertyChangedEventHandler? PropertyChanged;

    #endregion

    #region 命令

    public RelayCommand? RemindCommand { get; }
    public RelayCommand OpenSourceCommand { get; }

    #endregion

    #region 方法

    internal void UpdateReminder()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReminderStatus)));
        RemindCommand?.NotifyCanExecuteChanged();
    }

    private bool CanRemind()
    {
        return controller is { Exiting: false };
    }

    private void ExecuteRemind()
    {
        controller?.Remind(Item);
    }

    internal static Brush AccentFor(ResetEvent item)
    {
        return SystemParameters.HighContrast ? SystemColors.WindowTextBrush : item.IsSchedule
            ? ScheduleAccent : item.ResetType switch
            {
                "global" => Brushes.SeaGreen,
                "banked" => Brushes.DarkOrchid,
                "global_and_banked" => Brushes.RoyalBlue,
                _ => Brushes.SlateGray
            };
    }

    public static string Describe(ResetEvent item)
    {
        var type = item.ResetType switch
        {
            "global" => "全局重置",
            "banked" => "重置卡",
            "global_and_banked" => "全局重置＋重置卡",
            _ => "其他重置"
        };
        if (!item.IsSchedule)
        {
            return type + (item.ResetType == "banked" ? "已发放" : "已完成");
        }
        var state = item.ScheduleState switch
        {
            "pending" when item.IsRollingOut => "正在发放",
            "pending" => "预告",
            "elapsed" => "排期已过，待确认",
            "fulfilled" => "排期已兑现",
            _ => "排期状态未知"
        };
        return $"{type} · {state}";
    }

    private static string DescribeScope(string[] codes)
    {
        if (codes.Length == 0)
        {
            return "未明确";
        }
        return string.Join("、", codes.Select(code => code.ToLowerInvariant() switch
        {
            "all" => "全部",
            "unknown" => "未明确",
            "weekly" => "每周",
            "five_hour" => "5 小时",
            "business" => "Business",
            "plus" => "Plus",
            "pro" => "Pro",
            "enterprise" => "Enterprise",
            "go" => "Go",
            "free" => "Free",
            _ => code
        }));
    }

    private static string ScheduleTime(ResetEvent item)
    {
        if (item.IsDeadline)
        {
            return Display.Time(item.WindowEnd ?? item.EffectiveAt);
        }
        if (item.WindowStart is { } start && item.WindowEnd is { } end && end > start)
        {
            return $"{Display.Time(start)} 至 {Display.Time(end)}";
        }
        if (item.DateOnly)
        {
            return item.EffectiveAt is { } date ? $"{date:yyyy-MM-dd}（UTC 日期，具体时段待确认）" : "具体时段待确认";
        }
        return Display.Time(item.EffectiveAt ?? item.WindowStart);
    }

    public void UpdateCountdown()
    {
        if (!Item.IsPending)
        {
            return;
        }
        var now = clock.GetUtcNow();
        var target = Item.IsDeadline ? Item.WindowEnd ?? Item.EffectiveAt :
            Item.WindowStart ?? (Item.DateOnly ? null : Item.EffectiveAt);
        // 到达预计时间不代表已兑现，只有来源明确确认后才更新完成状态。
        if (Item.IsRollingOut)
        {
            Countdown = "发放公告　" + Display.Time(Item.RolloutAt) + "　·　等待完成确认";
        }
        else if (target is null)
        {
            Countdown = "等待具体时间";
        }
        else if (now >= target)
        {
            Countdown = Item.WindowEnd > now ? "已进入预计时段，等待确认" : "预计时间已到，等待确认";
        }
        else
        {
            var left = target.Value - now;
            var days = left.Days > 0 ? $"{left.Days} 天 " : "";
            var label = Item.IsDeadline ? "距预计截止" : Item.WindowEnd > target ? "距预计时段开始" : "距预计时间";
            Countdown = $"{label}　{days}{left.Hours:00}:{left.Minutes:00}:{left.Seconds:00}";
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Countdown)));
    }

    private bool CanOpenSource()
    {
        // 公告地址来自远端，只允许用户主动打开已知站点的 HTTPS 帖子，避免调用本机协议。
        return Uri.TryCreate(Item.SourceUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Host is "x.com" or "www.x.com" or "twitter.com" or "www.twitter.com" &&
            uri.Segments is [_, _, "status/", var id] && id.TrimEnd('/').Length > 0 && id.TrimEnd('/').All(char.IsAsciiDigit);
    }

    private void OpenSource()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Item.SourceUrl!) { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            LinkError = "无法打开原帖，请检查默认浏览器。";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LinkError)));
        }
    }

    #endregion
}
