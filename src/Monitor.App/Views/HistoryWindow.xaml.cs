using System.ComponentModel;

namespace Monitor.App;

public partial class HistoryWindow : Window
{
    public HistoryWindow(AppController controller)
    {
        InitializeComponent();
        viewModel = new HistoryViewModel(controller);
        DataContext = viewModel;
        viewModel.PropertyChanged += OnPageChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private readonly HistoryViewModel viewModel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ScreenPlacement.Clamp(this);
    }

    private void OnPageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HistoryViewModel.Items))
        {
            HistoryScroll.ScrollToTop();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        viewModel.PropertyChanged -= OnPageChanged;
        viewModel.Dispose();
    }
}
