using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ModdingSupportTool.ViewModels;

namespace ModdingSupportTool.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;
    private bool _isClosed;
    private bool _scrollPending;

    public MainWindow()
    {
        InitializeComponent();

        // 게임 폴더나 DLL을 창에 끌어다 놓으면 입력 경로로 쓴다. (run_dump.bat 드롭과 같은 흐름을 GUI에서도)
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        bool accept = _viewModel is { IsBusy: false } && e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = accept ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_viewModel == null) return;
        var files = e.DataTransfer.TryGetFiles();
        string? path = null;
        if (files != null)
        {
            foreach (var item in files)
            {
                path = item.TryGetLocalPath();
                if (!string.IsNullOrEmpty(path)) break;
            }
        }
        _viewModel.AcceptDroppedPath(path);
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
        _scrollPending = false;
        if (_viewModel != null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Dispose();
            _viewModel = null;
        }
        base.OnClosed(e);
    }

    // 맨 아래에서 이 정도(px) 안쪽이면 "끝을 보고 있다"로 본다.
    private const double FollowThreshold = 24;

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosed || _scrollPending || e.PropertyName != nameof(MainViewModel.LogOutput)) return;

        // 새 텍스트가 붙기 전 위치로 판단한다. 사용자가 위로 올려 앞부분을 읽는 중이면 끌어내리지 않는다.
        bool following = IsScrolledToEnd();
        if (!following) return;

        _scrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollPending = false;
            if (!_isClosed) LogScroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private bool IsScrolledToEnd()
    {
        double bottom = LogScroll.Offset.Y + LogScroll.Viewport.Height;
        return LogScroll.Extent.Height - bottom <= FollowThreshold;
    }
}
