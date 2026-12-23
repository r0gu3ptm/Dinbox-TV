using System.Windows.Controls;

namespace SignalTV;

public partial class MainWindow
{
    private CategoryCoverage? menuCache;
    private long refreshMenuAt;
    private bool readingMenu;
    private HashSet<string>? categoryMembers;
    private string? categoryMessage;
    private bool syncingCategories, loadingCategories;
    private int categoryVersion;

    private string CategoryLabel(Channel channel) =>
        categoryMembers?.Contains(channel.Key) == true && GuideCategory.SelectedItem is TvCategory group
            ? group.Name : channel.Category;

    private void SetCategories(TvCategory[] groups, TvCategory? previous)
    {
        syncingCategories = true;
        try
        {
            TvCategory[] choices = [TvCategory.All, ..groups];
            GuideCategory.ItemsSource = DrawerCategory.ItemsSource = choices;
            GuideCategory.SelectedItem = DrawerCategory.SelectedItem =
                groups.FirstOrDefault(g => g.Id == previous?.Id) ?? TvCategory.All;
        }
        finally { syncingCategories = false; }
    }

    private void ClearCategories()
    {
        categoryVersion++;
        menuCache = null;
        readingMenu = false;
        refreshMenuAt = 0;
        categoryMembers = null;
        categoryMessage = null;
        loadingCategories = false;
        SetCategories([], null);
    }

    private async Task LoadCategoriesAsync()
    {
        if (dinbox is not { } portal || channels.Length == 0) return;
        var previous = GuideCategory.SelectedItem as TvCategory;
        ClearCategories();
        int version = categoryVersion;
        loadingCategories = true;
        var groups = await portal.CategoriesAsync();
        if (version != categoryVersion || dinbox != portal) return;
        loadingCategories = false;
        if (groups.Length == 0)
        {
            GuideCategory.ToolTip = DrawerCategory.ToolTip = "Categories unavailable. Open again to retry.";
            return;
        }
        SetCategories(groups, previous);
        GuideCategory.ToolTip = DrawerCategory.ToolTip = "Filter by Dinbox TV category";
        if (GuideCategory.SelectedIndex > 0) SelectCategory((TvCategory)GuideCategory.SelectedItem);
        else if (ChannelPanel.IsOpen) PopulateDrawer(false);
    }

    private async void OpenCategories(object sender, EventArgs e)
    {
        if (!loadingCategories && GuideCategory.Items.Count <= 1) await LoadCategoriesAsync();
        if (GuideCategory.Items.Count > 1) await RefreshMenuAsync();
    }

    private void ChangeCategory(object sender, SelectionChangedEventArgs e)
    {
        if (!syncingCategories && sender is ComboBox { SelectedItem: TvCategory group })
            SelectCategory(group);
    }

    private void SelectCategory(TvCategory group)
    {
        if (dinbox == null) return;
        syncingCategories = true;
        try { GuideCategory.SelectedItem = DrawerCategory.SelectedItem = group; }
        finally { syncingCategories = false; }
        if (group != TvCategory.All)
        {
            if (menuCache?.Members.ContainsKey(group.Id) != true) refreshMenuAt = 0;
            _ = RefreshMenuAsync();
        }
        DisplayCategory(group, true);
    }

    private void RefreshVisibleCategory()
    {
        if ((view == View.Guide || ChannelPanel.IsOpen) && GuideCategory.SelectedIndex > 0)
            _ = RefreshMenuAsync();
    }

    private async Task RefreshMenuAsync()
    {
        if (readingMenu || loadingCategories || Environment.TickCount64 < refreshMenuAt ||
            dinbox is not { } portal || portal.RefreshingWithVideo) return;
        int version = categoryVersion;
        readingMenu = true;
        var latest = await portal.ReadCategoryCoverageAsync();
        if (version != categoryVersion || dinbox != portal) return;
        readingMenu = false;
        menuCache = latest;
        refreshMenuAt = Environment.TickCount64 + (latest?.Complete == true ? 300000 : 30000);
        // A selection may have changed or been cleared while the groups loaded.
        if (GuideCategory.SelectedItem is not TvCategory selected) return;
        if (latest != null && !latest.Groups.SequenceEqual(GuideCategory.Items.OfType<TvCategory>().Skip(1)))
        {
            SetCategories(latest.Groups, selected);
            selected = (TvCategory)GuideCategory.SelectedItem;
        }
        DisplayCategory(selected, false);
    }

    private void DisplayCategory(TvCategory group, bool reset)
    {
        var previous = categoryMembers;
        var message = categoryMessage;
        categoryMessage = null;
        if (group == TvCategory.All) categoryMembers = null;
        else if (menuCache != null && menuCache.Members.TryGetValue(group.Id, out var ids))
        {
            categoryMembers = ids;
            if (ids.Count == 0) categoryMessage = "No subscribed channels in this category.";
        }
        else
        {
            categoryMembers = [];
            categoryMessage = readingMenu ? $"Loading {group.Name}…" :
                "Couldn’t load this category. Select All categories and try again.";
        }
        if (!reset && message == categoryMessage &&
            (previous == categoryMembers || previous != null && categoryMembers != null && previous.SetEquals(categoryMembers))) return;
        if (view == View.Guide)
        {
            if (reset) ResetGuideResults();
            else RenderGuide();
        }
        if (ChannelPanel.IsOpen) PopulateDrawer(reset);
    }
}
