using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Omega_Ground_Control_Station.ViewModels;

namespace Omega_Ground_Control_Station.Views;

/// <summary>
/// View glue only: the link transcript auto-follows new lines while the operator is at
/// the bottom, and stops following as soon as they scroll back to read history. Parsing,
/// buffering and raw capture stay in the view model/service layer.
/// </summary>
public partial class OperateView : UserControl
{
    private INotifyCollectionChanged? _linkEntries;

    public OperateView()
    {
        InitializeComponent();
        Loaded += (_, _) => HookLinkConsole();
        Unloaded += (_, _) => UnhookLinkConsole();
        DataContextChanged += (_, _) => HookLinkConsole();
    }

    private void HookLinkConsole()
    {
        UnhookLinkConsole();

        if (DataContext is MainViewModel main)
        {
            _linkEntries = main.Cmd.LinkEntries;
            _linkEntries.CollectionChanged += OnLinkEntriesChanged;
        }
    }

    private void UnhookLinkConsole()
    {
        if (_linkEntries is not null)
            _linkEntries.CollectionChanged -= OnLinkEntriesChanged;

        _linkEntries = null;
    }

    private void OnLinkEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || !IsAtBottom())
            return;

        Dispatcher.BeginInvoke(() =>
        {
            if (LinkConsoleList.Items.Count > 0)
                LinkConsoleList.ScrollIntoView(LinkConsoleList.Items[^1]);
        });
    }

    private bool IsAtBottom()
    {
        ScrollViewer? scroll = FindScrollViewer(LinkConsoleList);
        return scroll is null
            || scroll.VerticalOffset + scroll.ViewportHeight >= scroll.ExtentHeight - 12;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer)
            return viewer;

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            ScrollViewer? found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
                return found;
        }

        return null;
    }
}
