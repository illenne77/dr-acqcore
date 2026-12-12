using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AcqCore.App.ViewModels;

namespace AcqCore.App;

public partial class MainWindow : Window
{
    private ScrollViewer? _logScroll;
    private bool _scrollQueued;

    public MainWindow(ShellViewModel viewModel)
    {
        InitializeComponent();
        AcqCore.Theme.DarkTitleBar.Apply(this);
        DataContext = viewModel;

        // 이벤트 기록은 새 줄이 생기면 맨 아래로 따라 내려간다.
        // 목록 컨트롤이 변경을 반영한 뒤에 스크롤해야 하므로 변경 알림 안에서 바로 하지 않고 뒤로 미룬다.
        viewModel.LogLines.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && !_scrollQueued)
            {
                _scrollQueued = true;
                Dispatcher.BeginInvoke(ScrollLogToEnd, DispatcherPriority.Background);
            }
        };
    }

    private void ScrollLogToEnd()
    {
        _scrollQueued = false;
        _logScroll ??= FindScrollViewer(LogList);
        _logScroll?.ScrollToEnd();
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }
            if (FindScrollViewer(child) is { } nested)
            {
                return nested;
            }
        }
        return null;
    }
}
