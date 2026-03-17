// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.UserControls;
using Files.App.ViewModels.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace Files.App.Views.Settings
{
	/// <summary>
	/// Code-behind for the toolbar customization page. Handles drag-and-drop between
	/// the available items tree and the added items list, preview rebuilding, and
	/// window lifecycle coordination.
	/// </summary>
	public sealed partial class ToolbarCustomizationPage : Page
	{
		private ToolbarCustomizationViewModel ViewModel => (ToolbarCustomizationViewModel)DataContext;
		private ToolbarItemDescriptor? draggedAvailableItem;
		private WindowEx? hostWindow;
		private bool skipSessionRestoreOnUnload;
		private bool isRefreshQueued;
		private double actionColumnMinWidth;
		private static readonly Thickness ItemDividerThickness = new(0, 0, 0, 1);
		private static readonly Thickness NoBorderThickness = new(0);
		public FrameworkElement TitleBarElement => WindowTitleBar;

		public ToolbarCustomizationPage()
		{
			DataContext = Ioc.Default.GetRequiredService<ToolbarCustomizationViewModel>();

			InitializeComponent();
			Loaded += ToolbarCustomizationPage_Loaded;
			Unloaded += ToolbarCustomizationPage_Unloaded;
		}

		protected override void OnNavigatedTo(NavigationEventArgs e)
		{
			base.OnNavigatedTo(e);
			hostWindow = e.Parameter as WindowEx;
		}

		private void ToolbarCustomizationPage_Loaded(object sender, RoutedEventArgs e)
		{
			ViewModel.BeginToolbarCustomizationSession();
			skipSessionRestoreOnUnload = false;
			ViewModel.CloseRequested += ViewModel_CloseRequested;
			ViewModel.PreviewChanged += RebuildPreviewCommandBar;
			ViewModel.PropertyChanged += ViewModel_PropertyChanged;
			RebuildPreviewCommandBar();
			QueueRefreshColumnWidths();
		}

		private void ToolbarCustomizationPage_Unloaded(object sender, RoutedEventArgs e)
		{
			ViewModel.CloseRequested -= ViewModel_CloseRequested;
			ViewModel.PreviewChanged -= RebuildPreviewCommandBar;
			ViewModel.PropertyChanged -= ViewModel_PropertyChanged;

			if (!skipSessionRestoreOnUnload)
				ViewModel.FinishCustomizationSession(persistChanges: false);
		}

		private void RebuildPreviewCommandBar(object? sender = null, EventArgs? e = null)
		{
			PreviewCommandBar.PrimaryCommands.Clear();
			var flyoutButtonStyle = (Style)Resources["ToolBarAppBarButtonFlyoutStyle"];

			var items = ViewModel.IsSelectedContextAlwaysVisible ? ViewModel.AlwaysVisibleToolbarItems : ViewModel.ToolbarItems;
			foreach (var item in items)
			{
				if (Toolbar.CreatePreviewCommandBarElement(item, flyoutButtonStyle) is { } command)
					PreviewCommandBar.PrimaryCommands.Add(command);
			}

			Toolbar.UpdateCommandBarSeparatorVisibility(PreviewCommandBar.PrimaryCommands);
		}

		private void ToolbarItemsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
		{
			if (args.ItemContainer is ListViewItem container)
			{
				container.BorderThickness = args.ItemIndex == sender.Items.Count - 1 ? NoBorderThickness : ItemDividerThickness;
				SyncRowColumnWidths(container);
			}

			QueueRefreshColumnWidths();
		}

		private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(ToolbarCustomizationViewModel.SelectedToolbarContextId))
				QueueRefreshColumnWidths();
		}

		private void QueueRefreshColumnWidths()
		{
			if (isRefreshQueued || !IsLoaded)
				return;

			isRefreshQueued = true;
			DispatcherQueue.TryEnqueue(() =>
			{
				isRefreshQueued = false;
				RefreshColumnWidths();
			});
		}

		private void RefreshColumnWidths()
		{
			actionColumnMinWidth = ComputeActionColumnMinWidth();
			ToolbarItemsHeaderGrid.ColumnDefinitions[0].MinWidth = actionColumnMinWidth;

			for (int i = 0; i < ToolbarItemsList.Items.Count; i++)
			{
				if (ToolbarItemsList.ContainerFromIndex(i) is ListViewItem container)
					SyncRowColumnWidths(container);
			}
		}

		private double ComputeActionColumnMinWidth()
		{
			double maxWidth = 0;
			var infiniteSize = new Size(double.PositiveInfinity, double.PositiveInfinity);
			var scale = XamlRoot?.RasterizationScale ?? 1.0;

			for (int i = 0; i < ToolbarItemsList.Items.Count; i++)
			{
				if (ToolbarItemsList.ContainerFromIndex(i) is ListViewItem container
					&& container.ContentTemplateRoot is Grid grid)
				{
					foreach (var child in grid.Children)
					{
						if (child is TextBlock tb)
						{
							var probe = new TextBlock
							{
								Text = tb.Text,
								FontFamily = tb.FontFamily,
								FontSize = tb.FontSize,
								FontWeight = tb.FontWeight,
								FontStyle = tb.FontStyle,
								FontStretch = tb.FontStretch,
								CharacterSpacing = tb.CharacterSpacing,
								TextWrapping = TextWrapping.NoWrap,
							};
							probe.Measure(infiniteSize);

							// Scale probe measurement to match actual DPI, add TextBlock margins
							var textWidth = probe.DesiredSize.Width;
							var width = textWidth + tb.Margin.Left + tb.Margin.Right;
							maxWidth = Math.Max(maxWidth, width);
							break;
						}
					}
				}
			}

			// Round up to the nearest device pixel to avoid sub-pixel trimming
			return Math.Ceiling(maxWidth * scale) / scale;
		}

		private void SyncRowColumnWidths(ListViewItem container)
		{
			if (container.ContentTemplateRoot is not Grid grid || grid.ColumnDefinitions.Count < 4)
				return;

			var headerCols = ToolbarItemsHeaderGrid.ColumnDefinitions;
			grid.ColumnDefinitions[0].MinWidth = actionColumnMinWidth;

			var iconWidth = headerCols[1].ActualWidth;
			if (double.IsFinite(iconWidth) && iconWidth > 0)
				grid.ColumnDefinitions[1].Width = new GridLength(iconWidth);

			var labelWidth = headerCols[2].ActualWidth;
			if (double.IsFinite(labelWidth) && labelWidth > 0)
				grid.ColumnDefinitions[2].Width = new GridLength(labelWidth);
		}

		private void AvailableToolbarItemsTree_DragItemsStarting(TreeView sender, TreeViewDragItemsStartingEventArgs e)
		{
			if ((e.Items.OfType<ToolbarAvailableTreeItem>().FirstOrDefault() ?? sender.SelectedItem as ToolbarAvailableTreeItem)?.ToolbarItem is not { } draggedItem)
			{
				draggedAvailableItem = null;
				e.Cancel = true;
				e.Data.RequestedOperation = DataPackageOperation.None;
				return;
			}

			draggedAvailableItem = draggedItem;
			e.Data.RequestedOperation = DataPackageOperation.Copy;
		}

		private void AvailableToolbarItemsTree_DragItemsCompleted(TreeView sender, TreeViewDragItemsCompletedEventArgs args)
			=> draggedAvailableItem = null;

		private void AddedToolbarItemsList_DragOver(object sender, DragEventArgs e)
			=> e.AcceptedOperation = DataPackageOperation.Copy;

		private void AddedToolbarItemsList_Drop(object sender, DragEventArgs e)
		{
			if (draggedAvailableItem is null || sender is not ListView listView)
				return;

			var insertIndex = listView.Items.Count;
			for (int i = 0; i < listView.Items.Count; i++)
			{
				if (listView.ContainerFromIndex(i) is ListViewItem container
					&& e.GetPosition(container).Y < container.ActualHeight / 2)
				{
					insertIndex = i;
					break;
				}
			}

			ViewModel.InsertAvailableToolbarItemAt(draggedAvailableItem, insertIndex);
			draggedAvailableItem = null;
			QueueRefreshColumnWidths();
		}

		private void ViewModel_CloseRequested(object? sender, EventArgs e)
		{
			skipSessionRestoreOnUnload = true;
			hostWindow?.Close();
		}
	}
}
