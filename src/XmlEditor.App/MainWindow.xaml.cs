using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using XmlEditor.App.Mvvm;

namespace XmlEditor.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Vm.FocusRequested += OnFocusRequested;
        Unloaded += (_, _) => Vm.FocusRequested -= OnFocusRequested;
    }

    private MainViewModel Vm => (MainViewModel)DataContext;

    private void MainTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        Vm.SelectedNode = e.NewValue as TreeNodeViewModel;
    }

    /// <summary>
    /// Double-click on a tree row expands the entire subtree under that
    /// element. We intercept at MouseLeftButtonDown with ClickCount=2
    /// instead of the Control-level MouseDoubleClick because the
    /// TreeViewItem's default toggle-expand also fires there, and marking
    /// that event handled is the cleanest way to suppress the single-node
    /// toggle.
    /// </summary>
    private void TreeRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        if (sender is not FrameworkElement fe) return;
        if (fe.DataContext is not TreeNodeViewModel vm) return;
        if (vm.IsAttribute || vm.Node is null) return;
        Vm.ExpandSubtree(vm);
        e.Handled = true;
    }

    /// <summary>
    /// Drives the value-column width from a Thumb in the column header. The
    /// Thumb sits between the tag and value cells; dragging right shrinks
    /// the value column, dragging left grows it. Width is clamped so the
    /// column can't disappear entirely or eat the whole row.
    /// </summary>
    private void ValueColumnSplitter_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        const double Min = 60;
        const double Max = 1200;
        var w = Vm.ValueColumnWidth - e.HorizontalChange;
        if (w < Min) w = Min;
        else if (w > Max) w = Max;
        Vm.ValueColumnWidth = w;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        var path = files?.FirstOrDefault(f => f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
        if (path is not null)
            await Vm.LoadAsync(path);
    }

    private void OnFocusRequested()
    {
        if (Vm.SelectedNode is null) return;
        var path = new List<TreeNodeViewModel>();
        var cur = Vm.SelectedNode;
        while (cur is not null) { path.Add(cur); cur = cur.Parent; }
        path.Reverse();
        BringTreeItemIntoView(MainTreeView, path, 0);
    }

    /// <summary>
    /// Walks the tree, realizing virtualized containers as needed, and scrolls
    /// the final item into view. Re-enters via the dispatcher and the
    /// <see cref="ItemContainerGenerator.StatusChanged"/> event because
    /// container generation is asynchronous under WPF virtualization.
    /// </summary>
    private static void BringTreeItemIntoView(ItemsControl owner, IList<TreeNodeViewModel> path, int level)
    {
        if (level >= path.Count) return;

        if (owner.ItemContainerGenerator.Status != GeneratorStatus.ContainersGenerated)
        {
            EventHandler? handler = null;
            handler = (_, _) =>
            {
                if (owner.ItemContainerGenerator.Status != GeneratorStatus.ContainersGenerated) return;
                owner.ItemContainerGenerator.StatusChanged -= handler;
                owner.Dispatcher.BeginInvoke(
                    new Action(() => BringTreeItemIntoView(owner, path, level)),
                    DispatcherPriority.Background);
            };
            owner.ItemContainerGenerator.StatusChanged += handler;
            return;
        }

        var vm = path[level];
        var container = owner.ItemContainerGenerator.ContainerFromItem(vm) as TreeViewItem;

        if (container is null)
        {
            // Item is virtualized away — request its panel to realize it.
            int idx = owner.Items.IndexOf(vm);
            if (idx < 0) return;
            if (FindItemsHost(owner) is VirtualizingStackPanel vsp)
            {
                vsp.BringIndexIntoViewPublic(idx);
                container = owner.ItemContainerGenerator.ContainerFromItem(vm) as TreeViewItem;
            }
            if (container is null)
            {
                // Try once more on a later layout pass.
                owner.Dispatcher.BeginInvoke(
                    new Action(() => BringTreeItemIntoView(owner, path, level)),
                    DispatcherPriority.Background);
                return;
            }
        }

        if (level == path.Count - 1)
        {
            container.BringIntoView();
            container.IsSelected = true;
            container.Focus();
            return;
        }

        if (!container.IsExpanded) container.IsExpanded = true;
        container.UpdateLayout();
        container.Dispatcher.BeginInvoke(
            new Action(() => BringTreeItemIntoView(container, path, level + 1)),
            DispatcherPriority.Background);
    }

    /// <summary>
    /// Pushes the inspector textbox value to the bound source on Enter (for
    /// single-line fields) or Ctrl+Enter (for multi-line). The view model's
    /// partial change handler then records the edit on the undo stack.
    /// </summary>
    private void InspectorTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || e.Key != Key.Enter) return;
        bool isMultiline = tb.AcceptsReturn;
        bool ctrlHeld = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        if (isMultiline && !ctrlHeld) return; // allow normal newline insertion
        tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }

    private static Panel? FindItemsHost(DependencyObject d)
    {
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if (child is Panel p && p.IsItemsHost) return p;
            if (FindItemsHost(child) is { } found) return found;
        }
        return null;
    }
}
