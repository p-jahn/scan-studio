using System.Collections.ObjectModel;
using System.ComponentModel;

namespace ScanStudio;

// The active PDF order and the session-only recycle bin share the original page objects.
public sealed class ScanDocument
{
    private readonly List<ScanPage> allPages = [];
    private bool ocrEnabled = true;
    public string Id { get; private set; } = Guid.NewGuid().ToString("N");
    public long Revision { get; private set; }
    public bool Dirty { get; private set; }
    public ObservableCollection<ScanPage> Pages { get; } = [];
    public ObservableCollection<ScanPage> RemovedPages { get; } = [];
    public bool HasContent => allPages.Count > 0;
    public event EventHandler? Changed;
    public bool OcrEnabled
    {
        get => ocrEnabled;
        set { if (ocrEnabled == value) return; ocrEnabled = value; Touch(); }
    }

    public void Add(ScanPage page)
    {
        if (allPages.Contains(page)) throw new ArgumentException("Page already belongs to this document.");
        allPages.Add(page);
        page.PropertyChanged += PageChanged;
        Pages.Add(page);
        Renumber();
        Touch();
    }

    public ScanPage GetPage(string id, bool includeRemoved = false) =>
        (includeRemoved ? allPages : Pages.AsEnumerable()).FirstOrDefault(p => p.Id == id)
        ?? throw new InvalidOperationException("page_not_found: The page is not in this document.");

    public void Remove(IReadOnlyList<string> ids)
    {
        var selected = ids.Distinct().Select(id => GetPage(id)).ToArray();
        foreach (var page in selected) { Pages.Remove(page); RemovedPages.Add(page); }
        Renumber();
        Touch();
    }

    public void Restore(IReadOnlyList<string> ids)
    {
        var selected = ids.Distinct().Select(id => RemovedPages.FirstOrDefault(p => p.Id == id)
            ?? throw new InvalidOperationException("page_not_removed: The page is not in the recycle bin.")).ToArray();
        foreach (var page in selected)
        {
            var index = allPages.TakeWhile(p => p != page).Count(Pages.Contains);
            RemovedPages.Remove(page);
            Pages.Insert(index, page);
        }
        Renumber();
        Touch();
    }

    public void Reorder(IReadOnlyList<string> ids)
    {
        if (ids.Count != Pages.Count || ids.Distinct().Count() != ids.Count || ids.Any(id => !Pages.Any(p => p.Id == id)))
            throw new ArgumentException("invalid_order: Supply every active page ID exactly once.");
        var ordered = ids.Select(id => GetPage(id)).ToArray();
        var active = Pages.ToHashSet();
        var next = 0;
        for (var i = 0; i < allPages.Count; i++) if (active.Contains(allPages[i])) allPages[i] = ordered[next++];
        for (var i = 0; i < ordered.Length; i++) Pages.Move(Pages.IndexOf(ordered[i]), i);
        Renumber();
        Touch();
    }

    public void Saved()
    {
        foreach (var page in RemovedPages) page.PropertyChanged -= PageChanged;
        allPages.RemoveAll(p => RemovedPages.Contains(p));
        if (RemovedPages.Count > 0) Revision++;
        RemovedPages.Clear();
        Dirty = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void New()
    {
        foreach (var page in allPages) page.PropertyChanged -= PageChanged;
        allPages.Clear(); Pages.Clear(); RemovedPages.Clear();
        Id = Guid.NewGuid().ToString("N"); Revision = 0; Dirty = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void PageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ScanPage.Adjustments) or nameof(ScanPage.Rotation) or nameof(ScanPage.OcrBackend) or nameof(ScanPage.OcrLanguage)) Touch();
    }
    private void Renumber() { for (var i = 0; i < Pages.Count; i++) Pages[i].Number = i + 1; }
    private void Touch() { Revision++; Dirty = true; Changed?.Invoke(this, EventArgs.Empty); }
}
