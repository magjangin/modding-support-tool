using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;
using ModdingSupportTool.ViewModels;

namespace ModdingSupportTool.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;
    private bool _isClosed;

    public MainWindow()
    {
        InitializeComponent();
    }

    // 새 로그가 붙으면 맨 아래로 스크롤해서 진행 상황이 계속 보이게 한다.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel != null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = DataContext as MainViewModel;
        if (_viewModel != null && !_isClosed) _viewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Dispose();
            _viewModel = null;
        }
        base.OnClosed(e);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosed || e.PropertyName != nameof(MainViewModel.LogOutput)) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!_isClosed) LogScroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }
}
