// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.IO;

namespace Files.App.UserControls
{
	/// <summary>
	/// Runtime toolbar control. Builds its <see cref="CommandBar"/> content imperatively
	/// from settings-backed toolbar items because <see cref="CommandBar"/> does not support
	/// <c>ItemsSource</c> binding. Settings resolution and defaults merging is delegated
	/// to <see cref="ToolbarDefaultsTemplate.ResolveToolbarItemsByContext"/>.
	/// </summary>
	public sealed partial class Toolbar : UserControl
	{
		private readonly IUserSettingsService UserSettingsService = Ioc.Default.GetRequiredService<IUserSettingsService>();
		private readonly ICommandManager Commands = Ioc.Default.GetRequiredService<ICommandManager>();
		private readonly IModifiableCommandManager ModifiableCommands = Ioc.Default.GetRequiredService<IModifiableCommandManager>();
		private readonly IAddItemService addItemService = Ioc.Default.GetRequiredService<IAddItemService>();
		private bool isToolbarRefreshQueued;
		private bool isRefreshingToolbar;
		private HashSet<string> lastActiveToolbarContexts = new(StringComparer.Ordinal);
		private bool hasActiveToolbarContextSnapshot;

		[GeneratedDependencyProperty]
		public partial NavigationToolbarViewModel? ViewModel { get; set; }

		[GeneratedDependencyProperty]
		public partial bool ShowViewControlButton { get; set; }

		[GeneratedDependencyProperty]
		public partial bool ShowPreviewPaneButton { get; set; }

		public Toolbar()
		{
			InitializeComponent();
			Loaded += Toolbar_Loaded;
			Unloaded += Toolbar_Unloaded;
		}

		private void Toolbar_Loaded(object sender, RoutedEventArgs e)
		{
			foreach (var command in Commands)
				command.PropertyChanged += Command_PropertyChanged;

			PopulateToolbarItems();
			UserSettingsService.AppearanceSettingsService.PropertyChanged += AppearanceSettings_PropertyChanged;
		}

		private void Toolbar_Unloaded(object sender, RoutedEventArgs e)
		{
			foreach (var command in Commands)
				command.PropertyChanged -= Command_PropertyChanged;

			UserSettingsService.AppearanceSettingsService.PropertyChanged -= AppearanceSettings_PropertyChanged;
		}

		private void Command_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(IRichCommand.IsExecutable)
				&& sender is IRichCommand command
				&& ShouldRefreshForIsExecutableChange(command))
				RequestToolbarRefresh();
		}

		private bool ShouldRefreshForIsExecutableChange(IRichCommand command)
		{
			if (!hasActiveToolbarContextSnapshot)
				return true;

			if (command.Code is CommandCodes.None || !command.IsAccessibleGlobally)
				return false;

			var contextId = ToolbarItemDescriptor.ResolveToolbarSectionId(command.Code.ToString(), Commands);
			if (string.Equals(contextId, ToolbarDefaultsTemplate.AlwaysVisibleContextId, StringComparison.Ordinal))
				return false;

			var wasActive = lastActiveToolbarContexts.Contains(contextId);
			var isActive = IsToolbarContextActive(contextId);
			return wasActive != isActive;
		}

		private bool IsToolbarContextActive(string contextId)
		{
			if (string.Equals(contextId, ToolbarDefaultsTemplate.AlwaysVisibleContextId, StringComparison.Ordinal))
				return true;

			foreach (var command in Commands)
			{
				if (command.Code is CommandCodes.None || !command.IsAccessibleGlobally || !command.IsExecutable)
					continue;

				var resolvedContextId = ToolbarItemDescriptor.ResolveToolbarSectionId(command.Code.ToString(), Commands);
				if (string.Equals(resolvedContextId, ToolbarDefaultsTemplate.RecycleBinContextId, StringComparison.Ordinal)
					&& ViewModel?.InstanceViewModel?.IsPageTypeRecycleBin != true)
				{
					continue;
				}

				if (string.Equals(resolvedContextId, contextId, StringComparison.Ordinal))
					return true;
			}

			return false;
		}

		private void RequestToolbarRefresh()
		{
			if (isToolbarRefreshQueued)
				return;

			isToolbarRefreshQueued = true;
			_ = DispatcherQueue.TryEnqueue(() =>
			{
				isToolbarRefreshQueued = false;
				if (isRefreshingToolbar)
					return;

				isRefreshingToolbar = true;
				try
				{
					PopulateToolbarItems();
				}
				finally
				{
					isRefreshingToolbar = false;
				}
			});
		}

		partial void OnViewModelChanged(NavigationToolbarViewModel? newValue)
		{
			if (newValue?.InstanceViewModel is not null)
			{
				newValue.InstanceViewModel.PropertyChanged += InstanceViewModel_PropertyChanged;
				PopulateToolbarItems();
			}
		}

		private void InstanceViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(CurrentInstanceViewModel.IsPageTypeNotHome)
				or nameof(CurrentInstanceViewModel.IsPageTypeRecycleBin))
				RequestToolbarRefresh();
		}

		private void AppearanceSettings_PropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(IAppearanceSettingsService.CustomToolbarItems))
				RequestToolbarRefresh();
		}

		private void ContextCommandBar_Loaded(object sender, RoutedEventArgs e)
			=> PopulateToolbarItems();

		private void PopulateToolbarItems()
		{
			if (ContextCommandBar is null)
				return;

			ContextCommandBar.PrimaryCommands.Clear();
			var activeContexts = GetActiveToolbarContexts();
			var itemsByContext = ToolbarDefaultsTemplate.ResolveToolbarItemsByContext(UserSettingsService.AppearanceSettingsService);
			hasActiveToolbarContextSnapshot = true;
			lastActiveToolbarContexts = new HashSet<string>(activeContexts, StringComparer.Ordinal);

			foreach (var contextId in ToolbarDefaultsTemplate.ContextOrder)
			{
				if (!itemsByContext.TryGetValue(contextId, out var contextItems) || contextItems.Count == 0)
					continue;
				if (!ShouldShowContext(contextId, activeContexts))
					continue;

				if (!string.Equals(contextId, ToolbarDefaultsTemplate.AlwaysVisibleContextId, StringComparison.Ordinal))
					ContextCommandBar.PrimaryCommands.Add(new AppBarSeparator());

				for (int index = 0; index < contextItems.Count; index++)
				{
					if (CreateToolbarElement(contextItems[index]) is { } element)
					{
						if (element is AppBarButton button)
							AttachHideToolbarItemContextFlyout(button, contextId, contextItems[index], index);

						ContextCommandBar.PrimaryCommands.Add(element);
					}
				}
			}

			UpdateSeparatorVisibility();
		}

		private HashSet<string> GetActiveToolbarContexts()
		{
			var activeContexts = new HashSet<string>(StringComparer.Ordinal) { ToolbarDefaultsTemplate.AlwaysVisibleContextId };

			foreach (var command in Commands)
			{
				if (command.Code is CommandCodes.None || !command.IsAccessibleGlobally || !command.IsExecutable)
					continue;

				var contextId = ToolbarItemDescriptor.ResolveToolbarSectionId(command.Code.ToString(), Commands);
				if (string.Equals(contextId, ToolbarDefaultsTemplate.RecycleBinContextId, StringComparison.Ordinal)
					&& ViewModel?.InstanceViewModel?.IsPageTypeRecycleBin != true)
					continue;

				activeContexts.Add(contextId);
			}

			return activeContexts;
		}

		private static bool ShouldShowContext(string contextId, ISet<string> activeContexts)
		{
			if (string.Equals(contextId, ToolbarDefaultsTemplate.OtherContextsContextId, StringComparison.Ordinal))
				return !activeContexts.Any(static c => c is not ToolbarDefaultsTemplate.AlwaysVisibleContextId and not ToolbarDefaultsTemplate.OtherContextsContextId);

			return activeContexts.Contains(contextId);
		}

		private void AttachHideToolbarItemContextFlyout(AppBarButton button, string contextId, ToolbarItemSettingsEntry settingsEntry, int contextItemIndex)
		{
			if (ToolbarItemDescriptor.IsSeparatorCommandCode(settingsEntry.CommandCode ?? ""))
				return;

			var customizeItem = new MenuFlyoutItem { Text = Strings.CustomizeToolbar.GetLocalizedResource() };
			customizeItem.Click += (_, _) => Commands.CustomizeToolbar.Execute(null);
			var unpinItem = new MenuFlyoutItem { Text = Strings.Unpin.GetLocalizedResource() };
			unpinItem.Click += (_, _) => HideToolbarItem(contextId, contextItemIndex, settingsEntry);

			var contextFlyout = new MenuFlyout();
			contextFlyout.Items.Add(customizeItem);
			contextFlyout.Items.Add(unpinItem);
			button.ContextFlyout = contextFlyout;
		}

		private void HideToolbarItem(string contextId, int contextItemIndex, ToolbarItemSettingsEntry settingsEntry)
		{
			var itemsByContext = ToolbarDefaultsTemplate.ResolveToolbarItemsByContext(UserSettingsService.AppearanceSettingsService);
			if (!itemsByContext.TryGetValue(contextId, out var contextItems)
				|| (uint)contextItemIndex >= (uint)contextItems.Count)
				return;

			var target = contextItems[contextItemIndex];
			var matchesCommand = !string.IsNullOrEmpty(settingsEntry.CommandCode)
				&& string.Equals(target.CommandCode, settingsEntry.CommandCode, StringComparison.Ordinal);
			var matchesGroup = !string.IsNullOrEmpty(settingsEntry.CommandGroup)
				&& string.Equals(target.CommandGroup, settingsEntry.CommandGroup, StringComparison.Ordinal);
			if (!matchesCommand && !matchesGroup)
				return;

			contextItems.RemoveAt(contextItemIndex);
			UserSettingsService.AppearanceSettingsService.CustomToolbarItems = itemsByContext;
			PopulateToolbarItems();
		}

		private ICommandBarElement? CreateToolbarElement(ToolbarItemSettingsEntry settingsEntry)
		{
			var (showIcon, showLabel) = (settingsEntry.ShowIcon, settingsEntry.ShowLabel);
			var commandCode = settingsEntry.CommandCode;

			if (!string.IsNullOrEmpty(commandCode) && ToolbarItemDescriptor.IsSeparatorCommandCode(commandCode))
				return new AppBarSeparator();

			if (!string.IsNullOrEmpty(settingsEntry.CommandGroup))
			{
				if (Commands.Groups.All.FirstOrDefault(g => g.Name == settingsEntry.CommandGroup) is not { } group)
					return null;
				showIcon &= !string.IsNullOrEmpty(group.Glyph.ThemedIconStyle) || !string.IsNullOrEmpty(group.Glyph.BaseGlyph);
				return showIcon || showLabel ? CreateGroupButton(group, showIcon, showLabel) : null;
			}

			if (!string.IsNullOrEmpty(commandCode) && Enum.TryParse<CommandCodes>(commandCode, out var code) && code != CommandCodes.None)
			{
				var mod = ModifiableCommands[code];
				var command = mod.Code != CommandCodes.None ? mod : Commands[code];
				showIcon &= !string.IsNullOrEmpty(command.Glyph.ThemedIconStyle) || !string.IsNullOrEmpty(command.Glyph.BaseGlyph);
				return showIcon || showLabel ? CreateCommandButton(command, showIcon, showLabel) : null;
			}

			return null;
		}

		/// <summary>
		/// Creates a base AppBarButton with label, tooltip, icon, access key, automation ID and hotkey.
		/// </summary>
		private AppBarButton CreateBaseButton(bool showIcon, bool showLabel, string label, string tooltip, string? accessKey, string? automationId, RichGlyph glyph, string? hotKeyText = null)
		{
			var button = new AppBarButton
			{
				Width = double.NaN,
				MinWidth = showIcon ? 40 : 0,
				Label = label,
				LabelPosition = showLabel ? CommandBarLabelPosition.Default : CommandBarLabelPosition.Collapsed,
			};

			if (!showIcon)
				button.Loaded += CollapseButtonIconViewbox;

			ToolTipService.SetToolTip(button, tooltip);

			if (!string.IsNullOrEmpty(accessKey))
			{
				button.AccessKey = accessKey;
				button.AccessKeyInvoked += AppBarButton_AccessKeyInvoked;
			}

			if (!string.IsNullOrEmpty(automationId))
				AutomationProperties.SetAutomationId(button, automationId);

			if (hotKeyText is not null)
				button.KeyboardAcceleratorTextOverride = hotKeyText;

			return button;
		}

		private AppBarButton CreateBaseButton(IRichCommand command, bool showIcon, bool showLabel)
			=> CreateBaseButton(showIcon, showLabel, command.ExtendedLabel,
				command.HotKeyText is null ? command.ExtendedLabel : $"{command.ExtendedLabel} ({command.HotKeyText})",
				command.AccessKey, command.AutomationId, command.Glyph, command.HotKeyText);

		private AppBarButton CreateBaseButton(CommandGroup group, bool showIcon, bool showLabel)
			=> CreateBaseButton(showIcon, showLabel,
				group.DisplayName,
				group.DisplayName,
				group.AccessKey, group.AutomationId, group.Glyph,
				null);

		internal static ICommandBarElement? CreatePreviewCommandBarElement(ToolbarItemDescriptor item, Style flyoutButtonStyle)
		{
			if (item.IsSeparator)
				return new AppBarSeparator();

			var showIcon = item.ShowIcon && item.HasIcon;
			if (!showIcon && !item.ShowLabel)
				return null;

			var useStyledTemplate = item.IsGroup || (showIcon && !string.IsNullOrEmpty(item.Glyph.ThemedIconStyle));
			var button = new AppBarButton
			{
				Width = double.NaN,
				MinWidth = showIcon ? 40 : 0,
				Label = item.IsGroup ? item.DisplayName : item.ExtendedDisplayName,
				LabelPosition = item.ShowLabel ? CommandBarLabelPosition.Default : CommandBarLabelPosition.Collapsed,
				IsHitTestVisible = false,
				Style = useStyledTemplate ? flyoutButtonStyle : null,
				Flyout = item.IsGroup ? new MenuFlyout() : null,
			};

			if (showIcon)
				ApplyButtonIcon(button, item.Glyph, setContent: useStyledTemplate);
			else
				button.Loaded += CollapseButtonIconViewbox;

			return button;
		}

		internal static void ApplyButtonIcon(AppBarButton button, RichGlyph glyph, bool setContent)
		{
			if (setContent)
				button.Content = glyph.ToIcon();

			button.Icon = glyph.ToFontIcon() ?? glyph.ToOverflowIcon();
		}

		internal static void CollapseButtonIconViewbox(object sender, RoutedEventArgs e)
		{
			var button = (AppBarButton)sender;
			button.Loaded -= CollapseButtonIconViewbox;
			if (button.FindDescendant("ContentViewbox") is Viewbox viewbox)
				viewbox.Visibility = Visibility.Collapsed;
		}

		internal static void UpdateCommandBarSeparatorVisibility(IList<ICommandBarElement> commands)
		{
			bool prevWasSeparator = true;
			AppBarSeparator? lastSeparator = null;

			for (int i = 0; i < commands.Count; i++)
			{
				if (commands[i] is AppBarSeparator sep)
				{
					sep.Visibility = prevWasSeparator ? Visibility.Collapsed : Visibility.Visible;
					if (!prevWasSeparator)
						lastSeparator = sep;
					prevWasSeparator = true;
				}
				else if (commands[i] is UIElement { Visibility: Visibility.Visible })
				{
					prevWasSeparator = false;
				}
			}

			if (lastSeparator is not null && prevWasSeparator)
				lastSeparator.Visibility = Visibility.Collapsed;
		}

		private AppBarButton CreateGroupButton(CommandGroup group, bool showIcon, bool showLabel)
		{
			var button = CreateBaseButton(group, showIcon, showLabel);
			var flyout = new MenuFlyout
			{
				Placement = group is NewItemCommandGroup
					? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft
					: Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom
			};
			flyout.Opening += (s, _) => PopulateGroupFlyout((MenuFlyout)s, group);
			button.Flyout = flyout;
			button.Style = (Style)Resources["ToolBarAppBarButtonFlyoutStyle"];
			if (showIcon)
				ApplyButtonIcon(button, group.Glyph, setContent: true);
			button.IsEnabled = group.Commands.Any(code => code is not CommandCodes.None && Commands[code].IsExecutable);
			return button;
		}

		private AppBarButton CreateCommandButton(IRichCommand command, bool showIcon, bool showLabel)
		{
			var button = CreateBaseButton(command, showIcon, showLabel);
			var useStyled = showIcon && !string.IsNullOrEmpty(command.Glyph.ThemedIconStyle);
			if (useStyled)
				button.Style = (Style)Resources["ToolBarAppBarButtonFlyoutStyle"];
			if (showIcon)
				ApplyButtonIcon(button, command.Glyph, setContent: useStyled);
			button.Command = command;
			return button;
		}

		private void UpdateSeparatorVisibility()
		{
			if (ContextCommandBar is null)
				return;

			UpdateCommandBarSeparatorVisibility(ContextCommandBar.PrimaryCommands);
		}

		private void PopulateGroupFlyout(MenuFlyout flyout, CommandGroup group)
		{
			flyout.Items.Clear();
			foreach (var code in group.Commands)
				if (Commands[code] is { Code: not CommandCodes.None } cmd)
					flyout.Items.Add(CreateGroupMenuItem(cmd));

			if (group is NewItemCommandGroup && ViewModel is not null && ViewModel.InstanceViewModel.CanCreateFileInPage)
			{
				var entries = addItemService.GetEntries();
				if (entries is not null && entries.Count > 0)
				{
					flyout.Items.Add(new MenuFlyoutSeparator());
					var keyFormat = $"D{entries.Count.ToString().Length}";
					for (int i = 0; i < entries.Count; i++)
					{
						var menuItem = CreateShellNewEntryMenuItem(entries[i]);
						menuItem.AccessKey = (i + 1).ToString(keyFormat);
						menuItem.Command = ViewModel.CreateNewFileCommand;
						menuItem.CommandParameter = entries[i];
						flyout.Items.Add(menuItem);
					}
				}
			}
		}

		private static MenuFlyoutItem CreateShellNewEntryMenuItem(ShellNewEntry newEntry)
		{
			if (!string.IsNullOrEmpty(newEntry.IconBase64))
			{
				using var ms = new MemoryStream(Convert.FromBase64String(newEntry.IconBase64));
				var image = new BitmapImage();
				_ = image.SetSourceAsync(ms.AsRandomAccessStream());
				return new MenuFlyoutItemWithImage { Text = newEntry.Name, BitmapIcon = image };
			}

			return new MenuFlyoutItem { Text = newEntry.Name, Icon = new FontIcon { Glyph = "\xE7C3" } };
		}

		private static MenuFlyoutItem CreateGroupMenuItem(IRichCommand command)
		{
			var item = new MenuFlyoutItem
			{
				Text = command.Label,
				Command = command,
				Visibility = command.IsExecutable ? Visibility.Visible : Visibility.Collapsed,
				Icon = command.Glyph.ToFontIcon(),
			};

			if (!string.IsNullOrWhiteSpace(command.AccessKey))
				item.AccessKey = command.AccessKey;
			if (command.HotKeyText is string hotKey)
				item.KeyboardAcceleratorTextOverride = hotKey;
			if (!string.IsNullOrEmpty(command.AutomationId))
				AutomationProperties.SetAutomationId(item, command.AutomationId);

			return item;
		}

		private void SortGroup_AccessKeyInvoked(UIElement sender, AccessKeyInvokedEventArgs args)
		{
			if (sender is not MenuFlyoutSubItem menu)
				return;

			var items = menu.Items.TakeWhile(item => item is not MenuFlyoutSeparator).Where(item => item.IsEnabled).ToList();
			var format = $"D{items.Count.ToString().Length}";
			for (int i = 0; i < items.Count; i++)
				items[i].AccessKey = (i + 1).ToString(format);
		}

		private void AppBarButton_AccessKeyInvoked(UIElement sender, AccessKeyInvokedEventArgs args)
		{
			// Suppress access key invocation if any dialog is open
			if (VisualTreeHelper.GetOpenPopupsForXamlRoot(MainWindow.Instance.Content.XamlRoot).Any())
				args.Handled = true;
		}

		private void LayoutButton_Click(object sender, RoutedEventArgs e)
			=> LayoutFlyout?.Hide();

		private void CustomizeToolbar_Click(object sender, RoutedEventArgs e)
			=> Commands.CustomizeToolbar.Execute(null);
	}
}
