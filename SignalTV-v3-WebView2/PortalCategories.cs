namespace SignalTV;

internal sealed partial class DinboxPortal
{
    // The TV menu uses programme categories. The independent category_id on a
    // catalogue row belongs to a different list and can't express overlapping groups.
    internal async Task<TvCategory[]> CategoriesAsync()
    {
        var page = generation;
        var catalogue = channels;
        bool Current() => !closed && page == generation && catalogue == channels;
        for (int attempt = 0; attempt < 10 && Current(); attempt++)
        {
            var menu = TvCategory.Parse(await PlayerResultAsync("""
                return app.data?.getProgramCategoryList?.()?.map(c => ({Id:Number(c.id), Name:String(c.name || '')}));
                """));
            if (!Current()) return [];
            if (menu.Length > 0) return menu;
            await Task.Delay(300);
        }
        return [];
    }

    // Read sequentially because the portal owns a single request slot. Discard
    // a batch if the signed-in document, catalogue or category list changes.
    internal async Task<CategoryCoverage?> ReadCategoryCoverageAsync()
    {
        var page = generation;
        var catalogue = channels;
        bool Current() => !closed && page == generation && catalogue == channels && !RefreshingWithVideo;
        if (!Current()) return null;
        var groups = await CategoriesAsync();
        if (groups.Length == 0) return null;
        var raw = new Dictionary<int, HashSet<string>>();
        foreach (var group in groups)
        {
            if (!Current()) return null;
            var ids = await CategoryMembersAsync(group.Id);
            if (ids != null) raw.Add(group.Id, ids);
        }
        if (!Current()) return null;
        var after = await CategoriesAsync();
        return Current() && groups.SequenceEqual(after) ? CategoryCoverage.Build(catalogue, groups, raw) : null;
    }

    private int categoryRequest;

    internal async Task<HashSet<string>?> CategoryMembersAsync(int id)
    {
        if (id <= 0 || closed || RefreshingWithVideo) return null;
        var page = generation;
        int request = ++categoryRequest;
        var catalogue = channels;
        bool Current() => !closed && page == generation && request == categoryRequest && catalogue == channels;
        bool started = await RunPlayerAsync($$"""
            const data = app.data, id = {{id}};
            if (activePopup() || !data?.getProgramCategoryList?.()?.some(g => Number(g.id) === id) ||
                !data.requestProgramCategoryChannelList || !data.getProgramCategoryChannelList) return false;
            const key = Symbol.for('DinboxTV.category');
            const batch = window[key] = {request:{{request}}, ids:null};
            data.requestProgramCategoryChannelList({category_id:id}, error => {
                if (window[key] !== batch) return;
                batch.ids = false;
                if (String(error) !== '0') return;
                const rows = data.getProgramCategoryChannelList(id);
                if (Array.isArray(rows)) batch.ids = rows.map(c => String(c.id));
            });
            return true;
            """);
        if (!started) return null;
        for (int i = 0; i < 50 && Current(); i++)
        {
            await Task.Delay(150);
            if (!Current()) break;
            var json = await PlayerResultAsync($$"""
                const batch = window[Symbol.for('DinboxTV.category')];
                return batch?.request === {{request}} ? batch.ids : false;
                """);
            if (!Current()) break;
            if (json == "null") continue;
            return TvCategory.Members(json, catalogue);
        }
        return null;
    }
}
