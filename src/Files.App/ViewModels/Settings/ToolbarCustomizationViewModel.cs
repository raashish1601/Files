// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.ViewModels.Settings
{
	/// <summary>
	/// ViewModel for the toolbar customization dialog. Manages item reordering,
	/// addition/removal, preview updates, and the save/cancel/reset workflow.
	/// </summary>
	public sealed partial class ToolbarCustomizationViewModel : ObservableObject
	{
		private readonly IUserSettingsService UserSettingsService;
		private readonly ICommandManager CommandManager;

		private readonly Dictionary<string, ObservableCollection<ToolbarItemDescriptor>> toolbarItemsByContext = new(StringComparer.Ordinal);
		private IEnumerable<ToolbarItemDescriptor> ToolbarItemsAcrossContexts => toolbarItemsByContext.Values.SelectMany(static items => items);
		private IEnumerable<string> ToolbarContextKeys => ToolbarContexts.Select(static context => context.Key);
		private IEnumerable<ToolbarItemDescriptor> CurrentAvailableToolbarItems
			=> ToolbarItemDescriptor.GetAvailableItemsForContext(ResolveCurrentToolbarContextId(), CommandManager);

		public ObservableCollection<KeyValuePair<string, string>> ToolbarContexts { get; } = [];

		public ObservableCollection<ToolbarItemDescriptor> ToolbarItems
			=> GetToolbarItems(ResolveCurrentToolbarContextId());

		public ObservableCollection<ToolbarItemDescriptor> AlwaysVisibleToolbarItems
			=> GetToolbarItems(ToolbarDefaultsTemplate.AlwaysVisibleContextId);

		public ObservableCollection<ToolbarAvailableTreeItem> AvailableToolbarTreeItems { get; } = [];

		public string SelectedToolbarContextName
			=> ToolbarItemDescriptor.GetContextDisplayName(ResolveCurrentToolbarContextId());

		public bool IsSelectedContextAlwaysVisible
			=> ResolveCurrentToolbarContextId() == ToolbarDefaultsTemplate.AlwaysVisibleContextId;

		[ObservableProperty]
		public partial string? SelectedToolbarContextId { get; set; }

		[ObservableProperty]
		public partial bool HasToolbarChanges { get; set; }

		private bool isApplyingToolbarItems;
		private bool isCustomizationSessionActive;

		public event EventHandler? CloseRequested;
		public event EventHandler? PreviewChanged;

		public ToolbarCustomizationViewModel(IUserSettingsService userSettingsService, ICommandManager commandManager)
		{
			UserSettingsService = userSettingsService;
			CommandManager = commandManager;

			InitializeToolbarContexts();
			SelectedToolbarContextId = ToolbarDefaultsTemplate.AlwaysVisibleContextId;
			LoadToolbarItems();
		}

		/// <summary>
		/// Begins a customization session during which changes are tracked but not
		/// persisted until <see cref="FinishCustomizationSession"/> is called.
		/// </summary>
		public void BeginToolbarCustomizationSession()
		{
			if (isCustomizationSessionActive)
				return;
			SelectedToolbarContextId = ToolbarDefaultsTemplate.AlwaysVisibleContextId;
			isCustomizationSessionActive = true;
			HasToolbarChanges = false;
		}

		/// <summary>
		/// Ends the customization session, either saving or reverting changes.
		/// </summary>
		public void FinishCustomizationSession(bool persistChanges)
		{
			if (!isCustomizationSessionActive)
				return;

			if (persistChanges)
				SaveToolbarItems();
			else
				LoadToolbarItems();

			isCustomizationSessionActive = false;
			HasToolbarChanges = false;
		}

		partial void OnSelectedToolbarContextIdChanged(string? value)
			=> NotifySelectedContextChanged(notifyPreview: true);

		private void InitializeToolbarContexts()
		{
			ToolbarContexts.Clear();

			foreach (var contextId in ToolbarItemDescriptor.BuildKnownContextIds(CommandManager))
			{
				ToolbarContexts.Add(new(contextId, ToolbarItemDescriptor.GetContextDisplayName(contextId)));
				_ = GetToolbarItems(contextId);
			}
		}

		/// <summary>
		/// Loads toolbar items from settings. Does not merge new defaults — that is the
		/// runtime toolbar's responsibility via <see cref="ToolbarDefaultsTemplate.ResolveToolbarItemsByContext"/>.
		/// </summary>
		private void LoadToolbarItems()
		{
			var itemsByContext = UserSettingsService.AppearanceSettingsService.CustomToolbarItems is { Count: > 0 } savedContextItems
				? ToolbarItemDescriptor.NormalizeSettingsByContext(ToolbarContextKeys, savedContextItems)
				: ToolbarDefaultsTemplate.CreateDefaultItemsByContext();

			ApplyToolbarItems(itemsByContext, saveChanges: false);
		}

		private void ApplyToolbarItems(IReadOnlyDictionary<string, List<ToolbarItemSettingsEntry>> itemsByContext, bool saveChanges)
		{
			isApplyingToolbarItems = true;
			UpdateToolbarItemSubscriptions(ToolbarItemsAcrossContexts, subscribe: false);

			try
			{
				foreach (var contextId in ToolbarContextKeys)
					GetToolbarItems(contextId).Clear();

				foreach (var pair in itemsByContext)
				{
					var contextId = ToolbarDefaultsTemplate.NormalizeContextId(pair.Key);
					var items = GetToolbarItems(contextId);

					foreach (var descriptor in pair.Value
						.Select(settingsEntry => ToolbarItemDescriptor.Resolve(settingsEntry, CommandManager, contextId))
						.OfType<ToolbarItemDescriptor>())
						items.Add(descriptor);
				}
			}
			finally
			{
				UpdateToolbarItemSubscriptions(ToolbarItemsAcrossContexts, subscribe: true);
				isApplyingToolbarItems = false;
			}

			NotifySelectedContextChanged();

			if (saveChanges)
				SaveToolbarItems();
		}

		private void NotifySelectedContextChanged(bool notifyPreview = false)
		{
			AvailableToolbarTreeItems.Clear();

			foreach (var treeItem in ToolbarItemDescriptor.BuildAvailableTreeItems(CurrentAvailableToolbarItems))
				AvailableToolbarTreeItems.Add(treeItem);

			OnPropertyChanged(nameof(ToolbarItems));
			OnPropertyChanged(nameof(SelectedToolbarContextName));
			OnPropertyChanged(nameof(IsSelectedContextAlwaysVisible));

			if (notifyPreview)
				PreviewChanged?.Invoke(this, EventArgs.Empty);
		}

		private void ToolbarItems_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
		{
			if (isApplyingToolbarItems)
				return;

			UpdateToolbarItemSubscriptions(e.OldItems, subscribe: false);
			UpdateToolbarItemSubscriptions(e.NewItems, subscribe: true);

			TrackChangeAndRefreshPreview();
		}

		private void ToolbarItem_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is not nameof(ToolbarItemDescriptor.ShowIcon)
				and not nameof(ToolbarItemDescriptor.ShowLabel))
				return;

			TrackChangeAndRefreshPreview();
		}

		private void TrackChangeAndRefreshPreview()
		{
			if (isCustomizationSessionActive)
				HasToolbarChanges = true;
			else
				SaveToolbarItems();

			PreviewChanged?.Invoke(this, EventArgs.Empty);
		}

		private void UpdateToolbarItemSubscriptions(System.Collections.IEnumerable? items, bool subscribe)
		{
			if (items is null)
				return;

			foreach (var item in items.OfType<ToolbarItemDescriptor>())
			{
				if (subscribe)
					item.PropertyChanged += ToolbarItem_PropertyChanged;
				else
					item.PropertyChanged -= ToolbarItem_PropertyChanged;
			}
		}

		private void SaveToolbarItems()
			=> UserSettingsService.AppearanceSettingsService.CustomToolbarItems =
				ToolbarContextKeys.ToDictionary(
					contextId => contextId,
					contextId => GetToolbarItems(contextId).Select(static item => item.ToSettingsEntry()).ToList(),
					StringComparer.Ordinal);

		public void InsertAvailableToolbarItemAt(ToolbarItemDescriptor sourceItem, int index)
		{
			var contextId = ResolveCurrentToolbarContextId();
			if (ToolbarItemDescriptor.Resolve(sourceItem.ToSettingsEntry(), CommandManager, contextId) is not { } clonedItem)
				return;

			clonedItem.ShowLabel = true;
			var items = GetToolbarItems(contextId);
			items.Insert(Math.Clamp(index, 0, items.Count), clonedItem);
		}

		[RelayCommand]
		private void RemoveToolbarItem(ToolbarItemDescriptor? item)
		{
			if (item is not null)
				GetToolbarItems(item.ContextId).Remove(item);
		}

		[RelayCommand]
		private void ResetToolbar()
		{
			ApplyToolbarItems(ToolbarDefaultsTemplate.CreateDefaultItemsByContext(), saveChanges: false);
			TrackChangeAndRefreshPreview();
		}

		[RelayCommand]
		private void SaveToolbar()
		{
			FinishCustomizationSession(persistChanges: true);
			CloseRequested?.Invoke(this, EventArgs.Empty);
		}

		[RelayCommand]
		private void CancelToolbar()
		{
			FinishCustomizationSession(persistChanges: false);
			CloseRequested?.Invoke(this, EventArgs.Empty);
		}

		private ObservableCollection<ToolbarItemDescriptor> GetToolbarItems(string contextId)
		{
			if (!toolbarItemsByContext.TryGetValue(contextId, out var items))
			{
				items = [];
				items.CollectionChanged += ToolbarItems_CollectionChanged;
				toolbarItemsByContext[contextId] = items;
			}

			return items;
		}

		private string ResolveCurrentToolbarContextId()
			=> ToolbarDefaultsTemplate.NormalizeContextId(
				SelectedToolbarContextId,
				nullFallbackContextId: ToolbarDefaultsTemplate.AlwaysVisibleContextId,
				unknownFallbackContextId: ToolbarDefaultsTemplate.AlwaysVisibleContextId);
	}
}