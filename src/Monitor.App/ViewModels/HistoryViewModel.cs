using System.ComponentModel;

namespace Monitor.App;

public sealed class HistoryViewModel : INotifyPropertyChanged, IDisposable
{
    public HistoryViewModel(AppController controller)
    {
        this.controller = controller;
        PreviousCommand = new AsyncRelayCommand(LoadPreviousAsync, ReportError, CanGoBack);
        NextCommand = new AsyncRelayCommand(LoadNextAsync, ReportError, CanGoForward);
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, ReportError, CanLoad);
        if (controller.Monitor.Status.Recent is { } recent)
        {
            ShowPage(recent);
            Status = "上次检查的记录 · " + Status;
        }
    }

    #region 属性

    private readonly AppController controller;
    private readonly CancellationTokenSource closed = new();
    private RecordPage? page;
    public EventViewModel[] Items { get; private set; } = [];
    public bool IsBusy { get; private set; }
    public string PageText => $"第 {page?.Page ?? 1} 页";
    public string Status { get; private set; } = "点击“刷新首页”查看公开记录";
    public bool HasError { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    #endregion

    #region 命令

    public AsyncRelayCommand PreviousCommand { get; }
    public AsyncRelayCommand NextCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }

    #endregion

    #region 方法

    private bool CanLoad()
    {
        return !IsBusy && !closed.IsCancellationRequested && !controller.Exiting;
    }

    private bool CanGoBack()
    {
        return CanLoad() && page?.Page > 1;
    }

    private bool CanGoForward()
    {
        return CanLoad() && page?.HasNext == true;
    }

    private Task LoadPreviousAsync()
    {
        return LoadAsync(page!.Page - 1);
    }

    private Task LoadNextAsync()
    {
        return LoadAsync(page!.Page + 1);
    }

    private Task RefreshAsync()
    {
        return LoadAsync(1);
    }

    private void ShowPage(RecordPage value)
    {
        page = value;
        Items = value.Items.DistinctBy(item => item.SignalKey).Select(item => new EventViewModel(item)).ToArray();
        Status = Items.Length == 0 ? "本页暂无公开记录" : $"本页 {Items.Length} 条";
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Items)));
    }

    private async Task LoadAsync(int number)
    {
        IsBusy = true;
        HasError = false;
        Status = "正在读取历史记录…";
        NotifyChanged();
        try
        {
            var result = await controller.Monitor.GetHistoryAsync(number, closed.Token);
            if (!closed.IsCancellationRequested)
            {
                ShowPage(result);
            }
        }
        catch (OperationCanceledException)
        {
            Status = "已取消查询";
        }
        finally
        {
            IsBusy = false;
            NotifyChanged();
        }
    }

    private void ReportError(Exception error)
    {
        controller.Log.WriteError("查询历史记录失败", error);
        Status = error is ApiException ? error.Message : "读取失败，请检查网络或日志后重试。";
        HasError = true;
        NotifyChanged();
    }

    private void NotifyChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PageText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasError)));
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        closed.Cancel();
        closed.Dispose();
    }

    #endregion
}
