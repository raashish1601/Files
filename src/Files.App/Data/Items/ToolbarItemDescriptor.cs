// Copyright (c) Files Community
// Licensed under the MIT License.

using Files.App.Converters;
using static Files.App.Data.Items.ToolbarDefaultsTemplate;

namespace Files.App.Data.Items
{
	/// <summary>
	/// Represents a toolbar item that can be added or removed from the toolbar.
	/// </summary>
	public sealed partial class ToolbarItemDescriptor : ObservableObject
	{
		private const string GroupPrefix = "Group:";

		// CommandCode for separator items
		public const string SeparatorCommandCode = "Separator";

		public string CommandCode { get; }
		public string ContextId { get; }
		public string DisplayName { get; }
		public string ExtendedDisplayName { get; }
		public string ExtendedDisplayNameWithGroupSuffix => IsGroup ? $"{ExtendedDisplayName} ..." : ExtendedDisplayName;
		public string CategoryPath { get; }
		public RichGlyph Glyph { get; }
		public bool IsGroup { get; }
		public bool IsSeparator { get; }

		[ObservableProperty]
		public partial bool ShowLabel { get; set; }

		[ObservableProperty]
		public partial bool ShowIcon { get; set; } = true;

		public bool HasIcon => !IsSeparator && (!string.IsNullOrEmpty(Glyph.ThemedIconStyle) || !string.IsNullOrEmpty(Glyph.BaseGlyph));

		public override string ToString()
			=> DisplayName;

		private ToolbarItemDescriptor(string commandCode, string contextId, string displayName, string extendedDisplayName, string categoryPath, RichGlyph glyph, bool isGroup, bool isSeparator = false, bool showIcon = true, bool showLabel = false)
		{
			CommandCode = commandCode;
			ContextId = contextId;
			DisplayName = displayName;
			ExtendedDisplayName = extendedDisplayName;
			CategoryPath = categoryPath;
			Glyph = glyph;
			IsGroup = isGroup;
			IsSeparator = isSeparator;
			ShowIcon = showIcon && HasIcon;
			ShowLabel = showLabel;
		}

		public static ToolbarItemDescriptor FromCommand(IRichCommand command, bool showIcon = true, bool showLabel = false, string? contextId = null)
			=> new(command.Code.ToString(), contextId ?? GetToolbarSectionId(command), command.Label, command.ExtendedLabel, GetCategoryPath(command), command.Glyph, isGroup: false, showIcon: showIcon, showLabel: showLabel);

		public static ToolbarItemDescriptor FromGroup(CommandGroup group, bool showIcon = true, bool showLabel = false, string? contextId = null)
			=> new(CreateGroupIdentifier(group.Name), contextId ?? GetToolbarSectionId(group), group.DisplayName, group.DisplayName, GetCategoryPath(group), group.Glyph, isGroup: true, showIcon: showIcon, showLabel: showLabel);

		public static ToolbarItemDescriptor CreateSeparator(string contextId)
			=> new(SeparatorCommandCode, contextId, Strings.Separator.GetLocalizedResource(), Strings.Separator.GetLocalizedResource(), "", RichGlyph.None, isGroup: false, isSeparator: true, showIcon: false, showLabel: false);

		// Resolves a settings entry into a descriptor, or null if unrecognized
		public static ToolbarItemDescriptor? Resolve(ToolbarItemSettingsEntry settingsEntry, ICommandManager commandManager, string contextId)
		{
			if (!string.IsNullOrEmpty(settingsEntry.CommandGroup))
				return commandManager.Groups.All.FirstOrDefault(g => g.Name == settingsEntry.CommandGroup) is { } group
					? FromGroup(group, settingsEntry.ShowIcon, settingsEntry.ShowLabel, contextId) : null;

			var commandCode = settingsEntry.CommandCode;
			if (string.IsNullOrEmpty(commandCode))
				return null;
			if (IsSeparatorCommandCode(commandCode))
				return CreateSeparator(contextId);

			return Enum.TryParse<CommandCodes>(commandCode, out var code) && code != CommandCodes.None
				? FromCommand(commandManager[code], settingsEntry.ShowIcon, settingsEntry.ShowLabel, contextId) : null;
		}

		/// <summary>
		/// Returns all items (separator, groups, commands) that can be added to the given toolbar context.
		/// </summary>
		public static IEnumerable<ToolbarItemDescriptor> GetAvailableItemsForContext(string contextId, ICommandManager commandManager)
		{
			yield return CreateSeparator(contextId);

			foreach (var group in commandManager.Groups.All)
				if (!string.IsNullOrEmpty(group.Name) && group.Commands.Any(code => code is not CommandCodes.None && commandManager[code].IsAccessibleGlobally))
					yield return FromGroup(group, contextId: contextId);

			foreach (var command in commandManager)
				if (command.Code is not CommandCodes.None && command.IsAccessibleGlobally)
					yield return FromCommand(command, contextId: contextId);
		}

		/// <summary>
		/// Organizes flat toolbar item descriptors into a hierarchical tree grouped by category path.
		/// </summary>
		public static List<ToolbarAvailableTreeItem> BuildAvailableTreeItems(IEnumerable<ToolbarItemDescriptor> items)
		{
			var treeItems = new List<ToolbarAvailableTreeItem>();
			var nodesByPath = new Dictionary<string, ToolbarAvailableTreeItem>(StringComparer.OrdinalIgnoreCase);

			foreach (var item in items
				.OrderBy(static item => item.CategoryPath, StringComparer.OrdinalIgnoreCase)
				.ThenBy(static item => item.ExtendedDisplayName, StringComparer.OrdinalIgnoreCase))
			{
				ToolbarAvailableTreeItem? parentNode = null;
				var currentPath = string.Empty;

				foreach (var segment in item.CategoryPath.Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				{
					currentPath = string.IsNullOrEmpty(currentPath) ? segment : $"{currentPath}/{segment}";

					if (!nodesByPath.TryGetValue(currentPath, out var categoryNode))
					{
						categoryNode = new(segment);
						if (parentNode is null)
							treeItems.Add(categoryNode);
						else
							parentNode.Children.Add(categoryNode);
						nodesByPath[currentPath] = categoryNode;
					}

					parentNode = categoryNode;
				}

				if (parentNode is null)
					treeItems.Add(new(item.ExtendedDisplayNameWithGroupSuffix, item));
				else
					parentNode.Children.Add(new(item.ExtendedDisplayNameWithGroupSuffix, item));
			}

			return treeItems;
		}

		/// <summary>
		/// Returns the subset of <see cref="ToolbarDefaultsTemplate.ContextOrder"/> that have at least
		/// one command or group mapped to them by the current command manager.
		/// </summary>
		public static IEnumerable<string> BuildKnownContextIds(ICommandManager commandManager)
		{
			var knownContexts = new HashSet<string>(ToolbarDefaultsTemplate.DefaultItemsByContext.Keys, StringComparer.Ordinal)
			{
				ToolbarDefaultsTemplate.OtherContextsContextId,
			};

			knownContexts.UnionWith(commandManager.Groups.All
				.Where(group => !string.IsNullOrEmpty(group.Name))
				.Select(group => ResolveToolbarSectionId(CreateGroupIdentifier(group.Name), commandManager))
				.Concat(commandManager
					.Where(command => command.Code is not CommandCodes.None && command.IsAccessibleGlobally)
					.Select(command => ResolveToolbarSectionId(command.Code.ToString(), commandManager))));

			return ToolbarDefaultsTemplate.ContextOrder.Where(knownContexts.Contains);
		}

		/// <summary>
		/// Remaps saved settings entries to their normalized context IDs, cloning each entry.
		/// </summary>
		public static Dictionary<string, List<ToolbarItemSettingsEntry>> NormalizeSettingsByContext(
			IEnumerable<string> contextIds,
			IReadOnlyDictionary<string, List<ToolbarItemSettingsEntry>> itemsByContext)
		{
			var normalized = contextIds.ToDictionary(static id => id, static _ => new List<ToolbarItemSettingsEntry>(), StringComparer.Ordinal);
			foreach (var pair in itemsByContext)
				if (normalized.TryGetValue(ToolbarDefaultsTemplate.NormalizeContextId(pair.Key), out var items))
					items.AddRange(pair.Value.Select(Clone));
			return normalized;
		}

		public static string GetContextDisplayName(string contextId)
			=> contextId switch
			{
				AlwaysVisibleContextId => Strings.AlwaysVisible.GetLocalizedResource(),
				ArchiveFilesContextId => Strings.ArchiveFiles.GetLocalizedResource(),
				ScriptFilesContextId => Strings.ScriptFiles.GetLocalizedResource(),
				ImageFilesContextId => Strings.ImageFiles.GetLocalizedResource(),
				MediaFilesContextId => Strings.MediaFiles.GetLocalizedResource(),
				FontFilesContextId => Strings.FontFiles.GetLocalizedResource(),
				DriverFilesContextId => Strings.DriverFiles.GetLocalizedResource(),
				CertificateFilesContextId => Strings.CertificateFiles.GetLocalizedResource(),
				RecycleBinContextId => Strings.RecycleBin.GetLocalizedResource(),
				_ => Strings.OtherContexts.GetLocalizedResource(),
			};

		// Returns which toolbar section a command code string belongs to.
		public static string ResolveToolbarSectionId(string commandCode, ICommandManager commandManager)
		{
			if (IsGroupCommandCode(commandCode))
				return commandManager.Groups.All.FirstOrDefault(c => c.Name == GetGroupName(commandCode)) is { } group
					? GetToolbarSectionId(group) : OtherContextsContextId;

			return Enum.TryParse<CommandCodes>(commandCode, out var code) && code != CommandCodes.None
				? GetToolbarSectionId(commandManager[code]) : OtherContextsContextId;
		}

		public ToolbarItemSettingsEntry ToSettingsEntry()
			=> IsGroup
				? new(commandGroup: GetGroupName(CommandCode), showIcon: HasIcon && ShowIcon, showLabel: ShowLabel)
				: new(commandCode: IsSeparator ? SeparatorCommandCode : CommandCode, showIcon: HasIcon && ShowIcon, showLabel: ShowLabel);

		public static bool IsGroupCommandCode(string commandCode) => commandCode.StartsWith(GroupPrefix, StringComparison.Ordinal);
		public static string CreateGroupIdentifier(string groupName) => GroupPrefix + groupName;
		public static bool IsSeparatorCommandCode(string commandCode) => string.Equals(commandCode, SeparatorCommandCode, StringComparison.Ordinal);
		public static string GetGroupName(string commandCode) => commandCode[GroupPrefix.Length..];

		/// <summary>
		/// Returns which toolbar section this group belongs to.
		/// </summary>
		private static string GetToolbarSectionId(CommandGroup group)
			=> group.Name switch
			{
				nameof(CommandGroups.Extract) => ArchiveFilesContextId,
				nameof(CommandGroups.SetAs) => ImageFilesContextId,
				_ => AlwaysVisibleContextId,
			};

		private static string GetCategoryPath(IRichCommand command)
			=> command is ActionCommand { Action: { Category: not ActionCategory.Unspecified } action }
				? ActionCategoryConverter.ToLocalizedCategoryPath(action.Category)
				: Strings.General.GetLocalizedResource();

		private static string GetCategoryPath(CommandGroup group)
			=> group.Name switch
			{
				nameof(CommandGroups.SetAs) => Strings.PropertySectionImage.GetLocalizedResource(),
				nameof(CommandGroups.Extract) => Strings.Archive.GetLocalizedResource(),
				nameof(CommandGroups.NewItem) => Strings.Create.GetLocalizedResource(),
				_ => Strings.Groups.GetLocalizedResource(),
			};

		/// <summary>
		/// Returns which toolbar section this command belongs to.
		/// A section becomes active when at least one of its commands is executable.
		/// </summary>
		private static string GetToolbarSectionId(IRichCommand command)
			=> command.Code switch
			{
				CommandCodes.DecompressArchiveToChildFolder => ArchiveFilesContextId,
				CommandCodes.RunWithPowershell or CommandCodes.EditInNotepad => ScriptFilesContextId,
				CommandCodes.SetAsWallpaperBackground or CommandCodes.SetAsLockscreenBackground or CommandCodes.SetAsAppBackground
					or CommandCodes.SetAsSlideshowBackground or CommandCodes.RotateLeft or CommandCodes.RotateRight => ImageFilesContextId,
				CommandCodes.PlayAll => MediaFilesContextId,
				CommandCodes.InstallFont => FontFilesContextId,
				CommandCodes.InstallInfDriver => DriverFilesContextId,
				CommandCodes.InstallCertificate => CertificateFilesContextId,
				CommandCodes.EmptyRecycleBin or CommandCodes.RestoreAllRecycleBin or CommandCodes.RestoreRecycleBin => RecycleBinContextId,
				_ => OtherContextsContextId,
			};

	}

	/// <summary>
	/// Represents a node in the available-items tree shown in the customization picker.
	/// Leaf nodes reference a <see cref="ToolbarItemDescriptor"/>; branch nodes are category headers.
	/// </summary>
	public sealed class ToolbarAvailableTreeItem
	{
		public string DisplayName { get; }
		public ObservableCollection<ToolbarAvailableTreeItem> Children { get; } = [];
		public ToolbarItemDescriptor? ToolbarItem { get; }

		public ToolbarAvailableTreeItem(string displayName, ToolbarItemDescriptor? toolbarItem = null)
		{
			DisplayName = displayName;
			ToolbarItem = toolbarItem;
		}

		public override string ToString()
			=> DisplayName;
	}

}
