using System.ComponentModel;

namespace Monitor.App;

public partial class StatisticsWindow : Window
{
    public StatisticsWindow(AppController controller)
    {
        InitializeComponent();
        model = new StatisticsViewModel(controller);
        DataContext = model;
        model.PropertyChanged += OnChanged;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private readonly StatisticsViewModel model;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ScreenPlacement.Clamp(this);
        model.Load();
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(StatisticsViewModel.Details))
        {
            DetailsScroll.ScrollToTop();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        model.PropertyChanged -= OnChanged;
        model.Dispose();
    }
}
