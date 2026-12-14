using System;
using System.Collections.Generic;
using System.Collections.Specialized;

using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Components;
using BeatSaberMarkupLanguage.ViewControllers;

using CustomFloorPlugin.Configuration;
using CustomFloorPlugin.Models;
using CustomFloorPlugin.PlatformManagement;
using HMUI;
using Zenject;

namespace CustomFloorPlugin.UI;

[HotReload(RelativePathToLayout = "./PlatformLists.bsml")]
[ViewDefinition("CustomFloorPlugin.UI.PlatformLists.bsml")]
internal class PlatformListsViewController : BSMLAutomaticViewController
{
    [Inject] private readonly PluginConfig _config = null!;
    [Inject] private readonly AssetLoader _assetLoader = null!;
    [Inject] private readonly PlatformManager _platformManager = null!;
    [Inject] private readonly IPlatformSpawner _platformSpawner = null!;

    [UIComponent("singleplayer-platforms-list")] private readonly CustomListTableData _singleplayerList = null!;
    [UIComponent("multiplayer-platforms-list")] private readonly CustomListTableData _multiplayerList = null!;
    [UIComponent("a360-platforms-list")] private readonly CustomListTableData _circleList = null!;
    [UIComponent("menu-platforms-list")] private readonly CustomListTableData _menuList = null!;

    private CustomListTableData[] _listTables = null!;
    private int _tabIndex;

    // The platforms shown in the lists, in list order; a subset of AllPlatforms while searching
    private readonly List<CustomPlatform> _visiblePlatforms = [];
    private string _searchText = string.Empty;

    [UIAction("#post-parse")]
    public void PostParse()
    {
        _listTables = [_singleplayerList, _multiplayerList, _circleList, _menuList];
        RebuildLists();
    }

    public bool Enabled
    {
        get => _config.Enabled;
        set
        {
            _config.Enabled = value;
            SelectPlatform(GetPlatformForTabIndex(_tabIndex));
        }
    }

    public bool CustomSongPlatforms
    {
        get => _config.CustomSongPlatforms;
        set => _config.CustomSongPlatforms = value;
    }

    public bool OverrideIncompatibleRequirements
    {
        get => _config.OverrideIncompatibleRequirements;
        set => _config.OverrideIncompatibleRequirements = value;
    }

    /// <summary>
    /// Filters the lists by platform name or author. The default and random platforms are always shown.
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            _searchText = value?.Trim() ?? string.Empty;
            RebuildLists();
        }
    }

    [UIAction("clear-search")]
    public void ClearSearch()
    {
        SearchText = string.Empty;
        NotifyPropertyChanged(nameof(SearchText));
    }

    [UIAction("select-tab")]
    public void OnDidSelectTab(SegmentedControl segmentedControl, int _)
    {
        _tabIndex = segmentedControl.selectedCellNumber;
        SelectCurrentPlatformInList(_tabIndex, animated: true);
    }

    [UIAction("select-platform")]
    public void OnDidSelectPlatform(TableView _, int index)
    {
        if (index >= 0 && index < _visiblePlatforms.Count)
            SelectPlatform(_visiblePlatforms[index]);
    }

    private async void SelectPlatform(CustomPlatform platform)
    {
        // Platforms not loaded yet are replaced in AllPlatforms by the loaded one while spawning, so read it back after
        int index = _platformManager.AllPlatforms.IndexOf(platform);
        await _platformSpawner.SpawnPlatform(platform);
        if (index >= 0 && index < _platformManager.AllPlatforms.Count)
            platform = _platformManager.AllPlatforms[index];
        SetPlatformForTabIndex(_tabIndex, platform);
        // The one that was selected before
        _platformManager.UnloadUnusedPlatforms();
    }

    protected override async void DidActivate(bool firstActivation, bool addedToHierarchy, bool screenSystemEnabling)
    {
        base.DidActivate(firstActivation, addedToHierarchy, screenSystemEnabling);
        if (addedToHierarchy)
        {
            // Platforms can be loaded, unloaded, added or removed while the menu is closed
            if (!firstActivation) RebuildLists();
            _platformManager.AllPlatforms.CollectionChanged += OnCollectionDidChange;
        }
        RefreshListViews();
        await _platformSpawner.SpawnPlatform(GetPlatformForTabIndex(_tabIndex));
    }

    protected override async void DidDeactivate(bool removedFromHierarchy, bool screenSystemDisabling)
    {
        base.DidDeactivate(removedFromHierarchy, screenSystemDisabling);
        if (removedFromHierarchy)
            _platformManager.AllPlatforms.CollectionChanged -= OnCollectionDidChange;
        SelectCurrentPlatformInList(_tabIndex, animated: false);
        await _platformSpawner.SpawnPlatform(_platformManager.MenuPlatform);
    }

    private void OnCollectionDidChange(object sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Replace)
        {
            // A platform was loaded and took its descriptor's place, or the other way around when unloaded; same name, author and icon, so keep the cells
            for (int i = 0; i < e.OldItems.Count && i < e.NewItems.Count; i++)
            {
                int index = _visiblePlatforms.IndexOf((CustomPlatform)e.OldItems[i]);
                if (index >= 0)
                    _visiblePlatforms[index] = (CustomPlatform)e.NewItems[i];
            }
            return;
        }
        RebuildLists();
    }

    private void RefreshListViews()
    {
        foreach (CustomListTableData t in _listTables)
            t.TableView.ReloadDataKeepingPosition();
    }

    /// <summary>
    /// Rebuilds every list from the platforms matching the search, then selects each tab's platform if it's shown.
    /// </summary>
    private void RebuildLists()
    {
        if (_listTables == null) return;

        _visiblePlatforms.Clear();
        for (int i = 0; i < _platformManager.AllPlatforms.Count; i++)
        {
            CustomPlatform platform = _platformManager.AllPlatforms[i];
            if (i < PlatformManager.BuildInPlatformsCount || MatchesSearch(platform))
                _visiblePlatforms.Add(platform);
        }

        for (int i = 0; i < _listTables.Length; i++)
        {
            CustomListTableData listTable = _listTables[i];
            listTable.Data.Clear();
            foreach (CustomPlatform platform in _visiblePlatforms)
                listTable.Data.Add(new CustomListTableData.CustomCellInfo(platform.platName, platform.platAuthor,
                    platform.icon ? platform.icon : _assetLoader.FallbackCover));
            listTable.TableView.ReloadData();
            SelectCurrentPlatformInList(i, animated: false);
        }
    }

    private bool MatchesSearch(CustomPlatform platform) =>
        _searchText.Length == 0
        || platform.platName?.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) >= 0
        || platform.platAuthor?.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>
    /// Highlights the platform chosen for <paramref name="tabIndex"/>, or nothing if the search hides it.
    /// Selecting a cell this way doesn't spawn the platform.
    /// </summary>
    private void SelectCurrentPlatformInList(int tabIndex, bool animated)
    {
        TableView tableView = _listTables[tabIndex].TableView;
        int index = _visiblePlatforms.IndexOf(GetPlatformForTabIndex(tabIndex));
        if (index < 0)
        {
            tableView.ClearSelection();
            tableView.ScrollToCellWithIdx(0, TableView.ScrollPositionType.Beginning, false);
            return;
        }
        tableView.ScrollToCellWithIdx(index, TableView.ScrollPositionType.Beginning, animated);
        tableView.SelectCellWithIdx(index);
    }

    private CustomPlatform GetPlatformForTabIndex(int tabIndex) => tabIndex switch
    {
        0 => _platformManager.SingleplayerPlatform,
        1 => _platformManager.MultiplayerPlatform,
        2 => _platformManager.A360Platform,
        3 => _platformManager.MenuPlatform,
        _ => _platformManager.DefaultPlatform
    };

    private void SetPlatformForTabIndex(int tabIndex, CustomPlatform platform)
    {
        switch (tabIndex)
        {
            case 0:
                _platformManager.SingleplayerPlatform = platform;
                _config.SingleplayerPlatformHash = platform.platHash;
                break;
            case 1:
                _platformManager.MultiplayerPlatform = platform;
                _config.MultiplayerPlatformHash = platform.platHash;
                break;
            case 2:
                _platformManager.A360Platform = platform;
                _config.A360PlatformHash = platform.platHash;
                break;
            case 3:
                _platformManager.MenuPlatform = platform;
                _config.MenuPlatformHash = platform.platHash;
                break;
        }
    }
}